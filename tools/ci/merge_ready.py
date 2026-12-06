#!/usr/bin/env python3
"""The merge-ready label's decisions (issue #969; owner, 2026-12-01: "merge queue, label-driven, guard rails").

.github/workflows/merge-ready.yml runs this on pull_request_target with main's checkout: it reads only the pull
request's metadata, labels, events and file list through the API and never checks out or runs the pull request's code.

- `merge-ready` on an open, non-draft pull request into main, with no refusal below: auto-merge is enabled, so the merge
  queue takes the pull request once its checks pass (and tests it merged onto main and the pull requests ahead of it).
- Refused (the label is removed and a comment says why): `needs-owner` or `blocked` on the pull request; a path on
  .github/merge-ready-guard.json (read from main, never from the pull request); a draft, a base other than main, a closed
  pull request; a file list GitHub didn't send whole.
- `owner-approved-merge`, added by hand by one of the guard file's owners, overrides the path guard and nothing else.
  It is read from the issue events, never the webhook sender: agent sessions authenticate as the owner's login too, but
  their events carry `performed_via_github_app`, and such an addition doesn't count. Anyone else's is removed.
- `merge-ready` removed, a draft, or a new commit: auto-merge is turned off and the pull request leaves the line. A new
  commit also removes both labels: it needs a fresh review.
- Enabling names the head the event saw (`expectedHeadOid`), and the enable comment records it; every later run checks the
  live head against it, so a lost synchronize run can't leave an unreviewed commit in line. A failed disable fails
  the job.

    python3 tools/ci/merge_ready.py              # in the workflow (GITHUB_EVENT_PATH, GH_TOKEN, gh on the PATH)
    python3 tools/ci/merge_ready.py --dry-run    # print the plan, change nothing
    python3 tools/ci/merge_ready.py --check-guard  # the guard file parses (tests also run this)

The decisions are pure functions (decide, guard_hits), unit tested in source/tools/tests/test_merge_ready.py.
"""
from __future__ import annotations

import argparse
import json
import os
import re
import subprocess
import sys
import time
from dataclasses import dataclass, field
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
GUARD_FILE = REPO / ".github" / "merge-ready-guard.json"
LABEL = "merge-ready"
OVERRIDE = "owner-approved-merge"
HARD_STOPS = ("needs-owner", "blocked")
BASE = "main"
MARKER = "<!-- merge-ready (#969) -->"


# --------------------------------------------------------------------------------------------------------------------
# The guard list
# --------------------------------------------------------------------------------------------------------------------

def glob_regex(glob: str) -> re.Pattern:
    """`**` any folders (or none), `*` any part of one name, `?` one character; the whole path must match."""
    out, i = "", 0
    while i < len(glob):
        if glob.startswith("**/", i):
            out += "(?:.*/)?"
            i += 3
        elif glob.startswith("**", i):
            out += ".*"
            i += 2
        elif glob[i] == "*":
            out += "[^/]*"
            i += 1
        elif glob[i] == "?":
            out += "[^/]"
            i += 1
        else:
            out += re.escape(glob[i])
            i += 1
    return re.compile(out + r"\Z")


@dataclass
class Rule:
    glob: str
    why: str
    group: str
    path_re: re.Pattern
    lines: str | None = None          # None: the whole file; else "added", "removed" or "changed"
    line_re: re.Pattern | None = None


@dataclass
class Guard:
    owners: list[str]
    paths: list[Rule]
    content: list[Rule]


def load_guard(path: Path = GUARD_FILE) -> Guard:
    data = json.loads(path.read_text(encoding="utf-8"))
    owners = data.get("owners")
    if not isinstance(owners, list) or not owners or not all(isinstance(o, str) and o for o in owners):
        raise ValueError(f"{path}: 'owners' must be a non-empty list of logins")
    paths, content = [], []
    for entry in data.get("paths", []):
        for key in ("glob", "why", "group"):
            if not isinstance(entry.get(key), str) or not entry[key]:
                raise ValueError(f"{path}: a 'paths' entry needs '{key}': {entry}")
        paths.append(Rule(entry["glob"], entry["why"], entry["group"], glob_regex(entry["glob"])))
    for entry in data.get("content", []):
        for key in ("glob", "why", "group", "regex", "lines"):
            if not isinstance(entry.get(key), str) or not entry[key]:
                raise ValueError(f"{path}: a 'content' entry needs '{key}': {entry}")
        if entry["lines"] not in ("added", "removed", "changed"):
            raise ValueError(f"{path}: 'lines' must be added, removed or changed: {entry}")
        content.append(Rule(entry["glob"], entry["why"], entry["group"], glob_regex(entry["glob"]), entry["lines"],
                            re.compile(entry["regex"])))
    if not paths:
        raise ValueError(f"{path}: no 'paths'")
    return Guard(owners, paths, content)


@dataclass
class Hit:
    path: str
    group: str
    why: str
    line: str | None = None

    def text(self) -> str:
        line = f": `{self.line.strip()[:120]}`" if self.line else ""
        return f"`{self.path}` ({self.group}: {self.why}){line}"


def changed_lines(patch: str, which: str) -> list[str]:
    out = []
    for raw in patch.splitlines():
        if raw.startswith(("+++", "---", "@@")):
            continue
        if raw.startswith("+") and which in ("added", "changed"):
            out.append(raw[1:])
        elif raw.startswith("-") and which in ("removed", "changed"):
            out.append(raw[1:])
    return out


def guard_hits(guard: Guard, files: list[dict]) -> list[Hit]:
    """Each guarded change in the pull request's file list (GitHub's pulls/{n}/files entries)."""
    hits: list[Hit] = []
    for f in files:
        names = [n for n in (f.get("filename"), f.get("previous_filename")) if n]
        whole = next(((n, r) for n in names for r in guard.paths if r.path_re.match(n)), None)
        if whole:
            hits.append(Hit(whole[0], whole[1].group, whole[1].why))
            continue
        for rule in guard.content:
            name = next((n for n in names if rule.path_re.match(n)), None)
            if not name:
                continue
            patch = f.get("patch")
            if patch is None:
                # GitHub leaves the patch out of a large or binary diff: guarded whole, fail closed.
                hits.append(Hit(name, rule.group, rule.why + "; GitHub sent no diff to check, so the whole file counts"))
                break
            line = next((ln for ln in changed_lines(patch, rule.lines) if rule.line_re.search(ln)), None)
            if line is not None:
                hits.append(Hit(name, rule.group, rule.why, line))
                break
    return hits


# --------------------------------------------------------------------------------------------------------------------
# Decisions
# --------------------------------------------------------------------------------------------------------------------

@dataclass
class Plan:
    enable: bool = False
    disable: bool = False
    remove_labels: list[str] = field(default_factory=list)
    comment: str | None = None
    summary: str = ""


def refusals(pr: dict, labels: set[str], hits: list[Hit], override_ok: bool, files_complete: bool) -> list[str]:
    out = []
    if pr.get("state") != "open":
        out.append("the pull request is not open")
    if pr.get("draft"):
        out.append("it is a draft; mark it ready for review first")
    base = (pr.get("base") or {}).get("ref")
    if base != BASE:
        out.append(f"it targets `{base}`, not `{BASE}`")
    for stop in HARD_STOPS:
        if stop in labels:
            out.append(f"it carries `{stop}`" + (": the owner decides first (AGENTS.md, \"Owner decisions come before the "
                                                  "code\")" if stop == "needs-owner" else ": say what it waits on, and remove "
                                                  "the label when it is clear"))
    if not files_complete:
        out.append("GitHub didn't send the whole file list (over 3000 files?), so the guard can't clear it")
    if hits and not override_ok:
        listed = "\n".join(f"  - {h.text()}" for h in hits[:30])
        more = f"\n  - and {len(hits) - 30} more" if len(hits) > 30 else ""
        out.append("it touches the guard list (`.github/merge-ready-guard.json`), so the owner merges it, or adds "
                   f"`{OVERRIDE}` to let the line take it:\n{listed}{more}")
    return out


def decide(action: str, pr: dict, label: str | None, guard: Guard, files: list[dict] | None,
           override_by_owner: bool, head_moved: str | None = None) -> Plan:
    """What to do for one pull_request_target event.

    action: the event's action; label: the label added or removed (labeled/unlabeled); files: the pull request's file
    list (None if it couldn't be read whole); override_by_owner: the latest addition of owner-approved-merge was by one
    of the guard's owners by hand (override_added_by_owner, from the issue events, never the webhook sender);
    head_moved: why the reviewed head is no longer the pull request's head (None when it still is)."""
    labels = {lb["name"] for lb in pr.get("labels", [])}
    has_auto = pr.get("auto_merge") is not None
    plan = Plan()

    if action == "synchronize":
        # Always disable: the payload's auto_merge can be stale, and disable() only acts on what is really on.
        plan.disable = True
        present = [lb for lb in (LABEL, OVERRIDE) if lb in labels]
        plan.remove_labels = present
        if present or has_auto:
            sha = ((pr.get("head") or {}).get("sha") or "")[:12]
            plan.comment = (f"New commit `{sha}` after review: auto-merge is off and the pull request left the merge "
                            f"queue. Removed: {', '.join(f'`{p}`' for p in present) or 'nothing'}. A reviewer adds "
                            f"`{LABEL}` again after reviewing the new commit" +
                            (f"; the owner adds `{OVERRIDE}` again if it is still needed." if OVERRIDE in present else "."))
        plan.summary = "new commit: disabled" + (", labels removed" if present else "")
        return plan

    if action == "unlabeled" and label == LABEL:
        plan.disable = True
        plan.summary = f"{LABEL} removed: auto-merge off, out of the line"
        return plan

    if action == "converted_to_draft":
        plan.disable = True
        plan.remove_labels = [LABEL] if LABEL in labels else []
        if plan.remove_labels or has_auto:
            plan.comment = f"Converted to a draft: auto-merge is off and `{LABEL}` is removed."
        plan.summary = "draft: disabled"
        return plan

    override_ok = OVERRIDE in labels and override_by_owner
    notes = []
    if OVERRIDE in labels and not override_by_owner:
        plan.remove_labels.append(OVERRIDE)
        notes.append(f"`{OVERRIDE}` is the owner's own label: it counts only when {', '.join(guard.owners)} adds it by "
                     "hand, not through an app or an agent session. It is removed.")

    if LABEL not in labels:
        if notes:
            plan.comment = "\n\n".join(notes)
        plan.summary = f"no {LABEL} label: nothing to enable"
        return plan

    if head_moved:
        plan.disable = True
        plan.remove_labels = [lb for lb in (LABEL, OVERRIDE) if lb in labels]
        notes = [f"{head_moved}. Auto-merge is off, the pull request left the merge queue, and "
                 f"{', '.join(f'`{p}`' for p in plan.remove_labels)} removed: a reviewer adds `{LABEL}` again after "
                 "reviewing the current head."]
        plan.comment = "\n\n".join(notes)
        plan.summary = "head moved since review: disabled, labels removed"
        return plan

    hits = guard_hits(guard, files or [])
    why = refusals(pr, labels, hits, override_ok, files is not None)
    if why:
        plan.disable = True  # also leaves the queue if it was already in it
        plan.remove_labels.append(LABEL)
        reasons = "\n".join(f"- {w}" for w in why)
        notes.append(f"`{LABEL}` removed: the merge queue won't take this pull request because\n{reasons}")
        plan.comment = "\n\n".join(notes)
        plan.summary = "refused: " + "; ".join(w.split("\n")[0] for w in why)
        return plan

    plan.enable = True
    if hits:
        notes.append(f"Guarded paths, cleared by the owner's `{OVERRIDE}`:\n" + "\n".join(f"- {h.text()}" for h in hits[:30]))
    if notes:
        plan.comment = "\n\n".join(notes)
    plan.summary = "enable auto-merge" + (" (owner override)" if hits else "")
    return plan


CLEARED_MARKER = "<!-- merge-ready (#969) override-cleared -->"


def current_override_event(events: list[dict], cleared_at: str | None = None) -> dict | None:
    """The `labeled` event that put the current owner-approved-merge on (issue events, oldest first): the latest one
    after the last `unlabeled` event for it, and after `cleared_at` (the newest comment that records the workflow
    clearing it). None when no such event is listed (the events API can lag behind the label)."""
    current = None
    for e in events:
        if (e.get("label") or {}).get("name") != OVERRIDE:
            continue
        if e.get("event") == "unlabeled":
            current = None
        elif e.get("event") == "labeled":
            current = e
    if current is not None and cleared_at and (current.get("created_at") or "") <= cleared_at:
        return None
    return current


def override_added_by_owner(events: list[dict], owners: list[str], cleared_at: str | None = None) -> bool | None:
    """Whether the owner-approved-merge on the pull request now was added by an owner, by hand: True, False, or None
    when the event that added it isn't listed yet (read again; owner_override fails closed after that).

    Every agent session authenticates as the owner's login too, but its events carry performed_via_github_app (the
    review of #971: slug "claude"); only an event with no app counts. An older owner event before the label was last
    removed never counts (the re-review of #971: a lagging events list must not let it stand in for an agent's)."""
    e = current_override_event(events, cleared_at)
    if e is None:
        return None
    return (e.get("actor") or {}).get("login") in owners and e.get("performed_via_github_app") is None


def last_cleared(comments: list[dict]) -> str | None:
    """When the workflow last recorded clearing owner-approved-merge (the newest comment with CLEARED_MARKER). Anyone's
    marker counts: it can only take an override away, never grant one."""
    found = None
    for c in comments:
        if CLEARED_MARKER in (c.get("body") or ""):
            at = c.get("created_at") or ""
            found = at if found is None or at > found else found
    return found


ENABLED_RE = re.compile(r"<!-- merge-ready \(#969\) enabled-head=([0-9a-f]{40}) -->")
BOT_LOGIN = "github-actions[bot]"


def enabled_heads(comments: list[dict], owners: list[str]) -> list[str]:
    """The head commits the trusted enable comments name, oldest first (issue comments, oldest first).

    Trusted: written by the workflow's own token (github-actions[bot]), or by an owner login with no app (the optional
    MERGE_READY_TOKEN); never an agent session's comment."""
    found = []
    for c in comments:
        login = (c.get("user") or {}).get("login")
        if login != BOT_LOGIN and not (login in owners and c.get("performed_via_github_app") is None):
            continue
        m = ENABLED_RE.search(c.get("body") or "")
        if m:
            found.append(m.group(1))
    return found


def enabled_head(comments: list[dict], owners: list[str]) -> str | None:
    """The head commit the latest trusted enable comment names, or None."""
    heads = enabled_heads(comments, owners)
    return heads[-1] if heads else None


def reviewed_before(heads: list[str], head: str) -> str | None:
    """The reviewed head a new `head` is checked against on its synchronize: the latest record, or, when the latest
    record already names `head` itself, the latest record before it (#975, 2026-12-02: merge-next records the head its
    update-branch made before merge-ready's synchronize run for that head reads the comments). None: no record."""
    earlier = [h for h in heads if h != head]
    return earlier[-1] if earlier else None


# The checks main's ruleset ("main: green checks") requires, as GitHub Actions names them (#975).
REQUIRED = ("server", "launcher", "encounter-catalog", "new-client", "versions",
            "update-contract / released launcher takes this build")
FAILED = {"failure", "cancelled", "timed_out", "action_required", "startup_failure", "stale"}
PASSED = {"success", "neutral", "skipped"}
NO_QUEUE_CLEAN = "its checks already passed and main has no merge queue"


def required_state(check_runs: list[dict]) -> tuple[str, list[dict]]:
    """("green" | "pending" | "failed" | "missing", the failed or missing ones) for the required checks on one commit.

    The latest check run of each name counts (a dispatched run after a pull_request run replaces its result)."""
    latest: dict[str, dict] = {}
    for c in check_runs:
        if c.get("name") in REQUIRED and (c.get("app") or {}).get("slug", "github-actions") == "github-actions":
            if c["name"] not in latest or c.get("id", 0) > latest[c["name"]].get("id", 0):
                latest[c["name"]] = c
    # A run marked completed without a completion time is treated as not finished (review of #976).
    finished = lambda c: c.get("status") == "completed" and bool(c.get("completed_at", "set"))  # noqa: E731
    failed = [c for c in latest.values() if finished(c) and c.get("conclusion") in FAILED]
    if failed:
        return "failed", failed
    missing = [{"name": n} for n in REQUIRED if n not in latest]
    if any(not finished(c) for c in latest.values()):
        return "pending", []
    if missing:
        return "missing", missing
    if all(c.get("conclusion") in PASSED for c in latest.values()):
        return "green", []
    return "failed", [c for c in latest.values() if c.get("conclusion") not in PASSED]


class GitHistory:
    """The commits clean_update reads, as git objects in the workflow's checkout of main (#975, review of #976). The pull
    request's commits are fetched by sha; no pull request code is checked out or run, git only reads objects.

    The checkout is a blobless partial clone of the whole history (actions/checkout fetch-depth 0, filter blob:none), so
    merge-tree fetches the blobs it needs. GH_TOKEN, when set, is sent only to github.com as an HTTP header."""

    def __init__(self, cwd: Path = REPO, token: str | None = None, remote: str = "origin"):
        self.cwd, self.remote = cwd, remote
        self.config: list[str] = []
        if token:
            import base64
            basic = base64.b64encode(f"x-access-token:{token}".encode()).decode()
            self.config = ["-c", f"http.https://github.com/.extraheader=AUTHORIZATION: basic {basic}"]

    def git(self, *args: str, ok_codes=(0,)) -> tuple[int, str]:
        run = subprocess.run(["git", *self.config, *args], cwd=self.cwd, capture_output=True, text=True)
        if run.returncode not in ok_codes:
            raise RuntimeError(f"git {args[0]}: {(run.stderr or run.stdout).strip()[:300]}")
        return run.returncode, run.stdout.strip()

    def fetch(self, *shas: str):
        missing = [s for s in shas if s and self.git("cat-file", "-e", f"{s}^{{commit}}", ok_codes=(0, 1, 128))[0] != 0]
        if missing:
            self.git("fetch", "--quiet", "--no-tags", "--filter=blob:none", self.remote, *missing)

    def parents(self, sha: str) -> list[str]:
        return self.git("rev-list", "--parents", "-n", "1", sha)[1].split()[1:]

    def is_ancestor(self, ancestor: str, sha: str) -> bool:
        return self.git("merge-base", "--is-ancestor", ancestor, sha, ok_codes=(0, 1))[0] == 0

    def tree(self, sha: str) -> str:
        return self.git("rev-parse", f"{sha}^{{tree}}")[1]

    def merged_tree(self, p1: str, p2: str) -> str | None:
        """git's own merge of p1 and p2 (merge-ort, as GitHub's update-branch), or None on a conflict."""
        code, out = self.git("merge-tree", "--write-tree", "--no-messages", p1, p2, ok_codes=(0, 1))
        return out.splitlines()[0] if code == 0 and out else None


def clean_update(history, base: str, head: str, main_sha: str) -> str | None:
    """None when `head` is a clean update of the reviewed `base` with main (#975), else why not.

    Clean means exactly git's own merge: a two-parent merge whose first parent is `base`, whose second parent is on main
    (main's tip or an ancestor), and whose tree is the tree `git merge-tree` writes for those two parents. Anything else
    (a "-s ours" merge, a file kept from the old branch, a hand-resolved conflict, an edit slipped in, an octopus) is not
    the reviewed change plus main, and the review doesn't stand. history: GitHistory (fetch, parents, is_ancestor, tree,
    merged_tree). A git error counts as not clean (fail closed)."""
    if not base or not head:
        return "no reviewed head to compare with"
    try:
        history.fetch(head, base, main_sha)
        parents = history.parents(head)
        if len(parents) != 2:
            return f"`{head[:12]}` is not a two-parent merge ({len(parents)} parents)"
        p1, p2 = parents
        if p1 != base:
            return f"its first parent `{p1[:12]}` is not the reviewed head `{base[:12]}`"
        if not history.is_ancestor(p2, main_sha):
            return f"its second parent `{p2[:12]}` is not on main"
        merged = history.merged_tree(p1, p2)
        if merged is None:
            return "merging main into the reviewed head conflicts, so no merge of it is git's own"
        if merged != history.tree(head):
            return "its content is not git's own merge of the reviewed head and main (something was changed in the merge)"
    except RuntimeError as e:
        return f"couldn't check it with git ({e})"
    return None


def head_moved(payload_head: str, state: dict, recorded: str | None, accept=None) -> str | None:
    """Why the reviewed head is no longer the head, or None.

    payload_head: the head in this event's payload; state: the live pull request (headRefOid, autoMergeRequest,
    isInMergeQueue); recorded: the head the last enable comment names; accept(recorded, current): None when the current
    head is a clean update of the recorded one (clean_update; merge-next's update-branch, #975), else why not. Catches a
    synchronize run that was lost (cancelled, failed) after auto-merge was turned on."""
    current = state.get("headRefOid") or ""
    if state.get("autoMergeRequest") or state.get("isInMergeQueue"):
        if recorded is None:
            return (f"Auto-merge is on for `{current[:12]}` but no merge-ready enable comment names the head it was "
                    "turned on for")
        if recorded != current:
            why = accept(recorded, current) if accept else "no update check"
            if why is None:
                return None
            return f"Auto-merge was turned on for `{recorded[:12]}`, but the head is now `{current[:12]}` ({why})"
        return None
    if current and payload_head and current != payload_head:
        return f"The head is now `{current[:12]}`, newer than this event's `{payload_head[:12]}`"
    return None


# --------------------------------------------------------------------------------------------------------------------
# GitHub (gh api; only in the workflow)
# --------------------------------------------------------------------------------------------------------------------

class GitHub:
    def __init__(self, repo: str, dry_run: bool = False):
        self.repo, self.dry_run = repo, dry_run

    def _gh(self, *args: str, body: dict | None = None) -> str:
        run = subprocess.run(["gh", "api", *args] + (["--input", "-"] if body is not None else []),
                             input=json.dumps(body) if body is not None else None, capture_output=True, text=True)
        if run.returncode != 0:
            raise RuntimeError(f"gh api {' '.join(args[:3])}: {run.stderr.strip() or run.stdout.strip()}")
        return run.stdout

    def paged(self, path: str) -> list:
        out = self._gh("--paginate", "--slurp", path)
        return [item for page in json.loads(out) for item in page]

    def files(self, number: int, expected: int) -> list[dict] | None:
        """The pull request's whole file list, or None when GitHub sent fewer files than the pull request has (the files
        API stops at 3000) or the count is unknown."""
        files = self.paged(f"repos/{self.repo}/pulls/{number}/files?per_page=100")
        if expected <= 0 or len(files) < expected:
            return None
        return files

    def events(self, number: int) -> list[dict]:
        return self.paged(f"repos/{self.repo}/issues/{number}/events?per_page=100")

    def comments(self, number: int) -> list[dict]:
        return self.paged(f"repos/{self.repo}/issues/{number}/comments?per_page=100")

    def get(self, path: str):
        return json.loads(self._gh(path))

    def compare(self, base: str, head: str) -> dict:
        return self.get(f"repos/{self.repo}/compare/{base}...{head}")

    @property
    def history(self) -> "GitHistory":
        if getattr(self, "_history", None) is None:
            self._history = GitHistory(token=os.environ.get("GH_TOKEN"))
        return self._history

    def main_sha(self) -> str:
        return self.get(f"repos/{self.repo}/branches/{BASE}")["commit"]["sha"]

    def graphql(self, query: str, **variables: str) -> dict:
        body = {"query": query, "variables": variables}
        data = json.loads(self._gh("graphql", body=body))
        if data.get("errors"):
            raise RuntimeError("; ".join(e.get("message", str(e)) for e in data["errors"]))
        return data["data"]

    def write(self, what: str, fn):
        print(("DRY RUN, would " if self.dry_run else "") + what)
        if not self.dry_run:
            return fn()

    def remove_label(self, number: int, name: str):
        def go():
            try:
                self._gh("-X", "DELETE", f"repos/{self.repo}/issues/{number}/labels/{name}")
            except RuntimeError as e:
                if "Label does not exist" not in str(e) and "404" not in str(e):
                    raise
        self.write(f"remove label {name}", go)

    def comment(self, number: int, text: str, enabled_for: str | None = None, cleared: bool = False):
        marker = f"<!-- merge-ready (#969) enabled-head={enabled_for} -->" if enabled_for else MARKER
        if cleared:
            marker += "\n" + CLEARED_MARKER
        self.write("comment:\n" + text, lambda: self._gh("-X", "POST", f"repos/{self.repo}/issues/{number}/comments",
                                                          body={"body": f"{marker}\n{text}"}))

    STATE = """query($id: ID!) { node(id: $id) { ... on PullRequest {
      headRefOid isMergeQueueEnabled isInMergeQueue autoMergeRequest { enabledAt } mergeQueueEntry { id } } } }"""

    def state(self, node_id: str) -> dict:
        return self.graphql(self.STATE, id=node_id)["node"]

    def enable(self, node_id: str, head: str) -> str:
        """Auto-merge on (or into the queue) for exactly `head`, the commit the event's payload names: GitHub refuses
        (expectedHeadOid) if the pull request's head has moved since, so a push racing the label is never merged."""
        st = self.state(node_id)
        if st.get("headRefOid") and st["headRefOid"] != head:
            raise RuntimeError(f"the head moved to {st['headRefOid'][:12]} after this event ({head[:12]}); not enabling")
        if st.get("isInMergeQueue"):
            return "already in the merge queue"
        if st.get("autoMergeRequest"):
            return "auto-merge already on"
        queue = bool(st.get("isMergeQueueEnabled"))
        # With a merge queue the queue's own method (Merge commit, set in the ruleset) applies: AutoMergeRequest.mergeMethod
        # "will be set by the merge queue when merging". Without one, a merge commit, as the merge train did by hand.
        method = "" if queue else ", mergeMethod: MERGE"
        q = ("mutation($id: ID!, $head: GitObjectID!) { enablePullRequestAutoMerge(input: {pullRequestId: $id, "
             f"expectedHeadOid: $head{method}}}) {{ clientMutationId }} }}")
        try:
            self.write("enable auto-merge" + (" (merge queue)" if queue else " (MERGE)") + f" for {head[:12]}",
                       lambda: self.graphql(q, id=node_id, head=head))
            return "auto-merge on" + (": the merge queue takes it once its checks pass" if queue else "")
        except RuntimeError as e:
            # Every required check already passed ("clean status"): auto-merge has nothing to wait for. With a queue,
            # add it straight to the queue; without one, leave the merge to a person.
            if "clean status" in str(e).lower() or "unstable status" in str(e).lower():
                if queue:
                    self.write("enqueue", lambda: self.graphql(
                        "mutation($id: ID!, $head: GitObjectID!) { enqueuePullRequest(input: {pullRequestId: $id, "
                        "expectedHeadOid: $head}) { clientMutationId } }", id=node_id, head=head))
                    return "its checks had already passed: added to the merge queue"
                return NO_QUEUE_CLEAN
            raise

    def check_runs(self, sha: str) -> list[dict]:
        out = self._gh("--paginate", "--slurp", f"repos/{self.repo}/commits/{sha}/check-runs?per_page=100")
        return [c for page in json.loads(out) for c in page.get("check_runs", [])]

    def merge_now(self, node_id: str, head: str, number: int, guard: "Guard", sleep=time.sleep) -> str:
        """Merge now, for exactly `head` (#975, review of #976): without a merge queue GitHub won't turn auto-merge on for a
        pull request whose checks already passed ("clean status"). Only after a fresh look: `head` is still the head and
        every required check is green on it. The ruleset's own rules (up to date, the checks) still apply to the merge;
        if it refuses (main moved on), merge-next updates the branch and turns auto-merge on."""
        st = self.state(node_id)
        if st.get("headRefOid") != head:
            raise RuntimeError(f"the head moved to {(st.get('headRefOid') or '')[:12]}; not merging {head[:12]}")
        # The refusals again, read fresh (review of #976): a needs-owner or blocked label, a guarded path or anything else
        # that arrived since the event or the line was read wins over the merge.
        pr = self.get(f"repos/{self.repo}/pulls/{number}")
        labels = {lb["name"] for lb in pr.get("labels", [])}
        if LABEL not in labels:
            raise RuntimeError(f"`{LABEL}` is no longer on it")
        files = self.files(number, int(pr.get("changed_files") or 0))
        override_ok = OVERRIDE in labels and owner_override(self, number, guard.owners, sleep)
        refused = refusals(pr, labels, guard_hits(guard, files or []), override_ok, files is not None)
        if refused:
            raise RuntimeError("refused now: " + "; ".join(r.split("\n")[0] for r in refused))
        state, which = required_state(self.check_runs(head))
        if state != "green":
            names = ", ".join(f"`{c['name']}`" for c in which)
            raise RuntimeError(f"the required checks on {head[:12]} are {state}" + (f" ({names})" if names else ""))
        self.write(f"merge {head[:12]} (merge commit)", lambda: self.graphql(
            "mutation($id: ID!, $head: GitObjectID!) { mergePullRequest(input: {pullRequestId: $id, expectedHeadOid: $head, "
            "mergeMethod: MERGE}) { clientMutationId } }", id=node_id, head=head))
        return f"merged (its checks had already passed on `{head[:12]}`)"

    def disable(self, node_id: str) -> str:
        st = self.state(node_id)
        done = []
        if st.get("mergeQueueEntry"):
            self.write("leave the merge queue", lambda: self.graphql(
                "mutation($id: ID!) { dequeuePullRequest(input: {id: $id}) { clientMutationId } }", id=node_id))
            done.append("left the merge queue")
        if st.get("autoMergeRequest"):
            self.write("disable auto-merge", lambda: self.graphql(
                "mutation($id: ID!) { disablePullRequestAutoMerge(input: {pullRequestId: $id}) { clientMutationId } }",
                id=node_id))
            done.append("auto-merge off")
        return ", ".join(done) or "nothing was on"


def owner_override(gh: GitHub, number: int, owners: list[str], sleep=time.sleep, tries: int = 6) -> bool:
    """Whether the owner-approved-merge on the pull request counts, on every run that sees it. The events API can lag
    behind the label: while the event that put it on isn't listed, read again (bounded), then fail closed."""
    cleared_at = last_cleared(gh.comments(number))
    for attempt in range(tries):
        verdict = override_added_by_owner(gh.events(number), owners, cleared_at)
        if verdict is not None:
            return verdict
        if attempt < tries - 1:
            sleep(5)
    print(f"::warning::no labeled event for {OVERRIDE} after its last removal is listed yet: not counted (fail closed)")
    return False


def run_event(event: dict, gh: GitHub, guard: Guard, sleep=time.sleep) -> int:
    pr = event["pull_request"]
    number = pr["number"]
    action = event.get("action", "")
    label = (event.get("label") or {}).get("name")
    sender = (event.get("sender") or {}).get("login", "")
    labels = {lb["name"] for lb in pr.get("labels", [])}
    head = (pr.get("head") or {}).get("sha") or ""
    turning_off = action in ("synchronize", "converted_to_draft") or (action == "unlabeled" and label == LABEL)

    accept = lambda base, cur: clean_update(gh.history, base, cur, gh.main_sha())  # noqa: E731

    if action == "synchronize" and LABEL in labels:
        # An update of the reviewed head with main (merge-next's update-branch, or the Update branch button, #975) keeps
        # the review: record the new head and keep auto-merge on for it. Any other new commit disables below.
        # The head to compare with is the reviewed one before this head: merge-next may have recorded this head already
        # (its update-branch comment can land before this run reads the comments; #951 on 2026-12-02), and a head is not
        # a merge of itself. The new head must still be git's own merge of that reviewed head and main.
        recorded = reviewed_before(enabled_heads(gh.comments(number), guard.owners), head)
        why = accept(recorded, head) if recorded else "no recorded reviewed head"
        if why is None:
            # The update may bring files onto the guard list or a hard stop may have arrived meanwhile: the refusals
            # apply to the new file list as to a fresh label (review of #976).
            new_files = gh.files(number, int(pr.get("changed_files") or 0))
            override_ok = OVERRIDE in labels and owner_override(gh, number, guard.owners, sleep)
            refused = refusals(pr, labels, guard_hits(guard, new_files or []), override_ok, new_files is not None)
            if refused:
                why = "the updated pull request is refused: " + "; ".join(r.split("\n")[0] for r in refused)
        if why is None:
            print(f"PR #{number} synchronize: `{head[:12]}` is a clean update of the reviewed `{recorded[:12]}`: kept")
            try:
                outcome = gh.enable(pr["node_id"], head)
            except RuntimeError as e:
                print(f"::error::keeping auto-merge on for the update failed: {e}")
                return 1
            gh.comment(number, f"`{head[:12]}` updates the reviewed `{recorded[:12]}` with main and changes nothing else: "
                               f"the review stands. `{LABEL}`: {outcome}.", enabled_for=head)
            return 0
        print(f"PR #{number} synchronize: not a clean update ({why})")

    files = None
    override_by_owner = False
    moved = None
    if LABEL in labels and not turning_off:
        files = gh.files(number, int(pr.get("changed_files") or 0))
        moved = head_moved(head, gh.state(pr["node_id"]), enabled_head(gh.comments(number), guard.owners), accept)
    if OVERRIDE in labels:
        override_by_owner = owner_override(gh, number, guard.owners, sleep)
    plan = decide(action, pr, label, guard, files, override_by_owner, moved)
    print(f"PR #{number} {action}{' ' + label if label else ''} by {sender}, head {head[:12]}: {plan.summary}")

    outcome = ""
    if plan.disable:
        # Fail loudly: a disable that didn't happen may let auto-merge merge an unreviewed commit.
        try:
            outcome = gh.disable(pr["node_id"])
        except RuntimeError as e:
            print(f"::error::turning auto-merge off failed: {e}")
            try:
                gh.comment(number, f"Turning auto-merge off failed ({e}). Until it is off, auto-merge may still merge "
                                   f"this pull request: turn auto-merge off by hand and remove `{LABEL}`.")
            except RuntimeError as e2:
                print(f"::error::the comment failed too: {e2}")
            return 1
    for name in plan.remove_labels:
        try:
            gh.remove_label(number, name)
        except RuntimeError as e:
            print(f"::error::removing {name} failed: {e}")
            return 1
    if plan.enable:
        try:
            outcome = gh.enable(pr["node_id"], head)
            if outcome == NO_QUEUE_CLEAN:
                # Green and up to date already: auto-merge can't be turned on, so merge now (the refusals above passed).
                try:
                    outcome = gh.merge_now(pr["node_id"], head, number, guard, sleep)
                except RuntimeError as e:
                    outcome = (f"its checks had passed, but merging now didn't work ({e}); merge-next takes it from "
                               "here (an update with main, then auto-merge)")
        except RuntimeError as e:
            gh.comment(number, f"`{LABEL}` is on, but auto-merge could not be enabled for `{head[:12]}`: {e}\n\nIf it says "
                               "auto-merge is not allowed, the owner turns on Settings, General, Pull Requests, \"Allow "
                               "auto-merge\" (docs/CI.md, \"Merging: next in line\"). If the head moved, review the new commit and "
                               "add the label again. Otherwise remove and add the label to try again.")
            print(f"::error::enabling auto-merge failed: {e}")
            return 1
    print(f"result: {outcome or 'no change'}")
    text = plan.comment
    if plan.enable and outcome:
        text = (text + "\n\n" if text else "") + f"`{LABEL}`: {outcome} (head `{head[:12]}`)."
    cleared = OVERRIDE in plan.remove_labels
    if cleared and not text:
        text = f"`{OVERRIDE}` removed."
    if text:
        # A removed override is recorded (CLEARED_MARKER), so an older owner event can't count for a later label even
        # while the events API lags.
        gh.comment(number, text, enabled_for=head if plan.enable else None, cleared=cleared)
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as fh:
            fh.write(f"## merge-ready: PR #{number}\n- event: {action} {label or ''} by {sender}\n- plan: {plan.summary}\n"
                     f"- result: {outcome or 'no change'}\n")
    return 0


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--event", type=Path, default=os.environ.get("GITHUB_EVENT_PATH"))
    ap.add_argument("--guard", type=Path, default=GUARD_FILE)
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--check-guard", action="store_true", help="only check that the guard file parses")
    args = ap.parse_args(argv)
    guard = load_guard(args.guard)
    if args.check_guard:
        print(f"{args.guard}: {len(guard.paths)} paths, {len(guard.content)} content rules, owners {guard.owners}")
        return 0
    if not args.event:
        ap.error("no event: set GITHUB_EVENT_PATH or pass --event")
    event = json.loads(args.event.read_text(encoding="utf-8"))
    repo = os.environ.get("GITHUB_REPOSITORY") or event["repository"]["full_name"]
    return run_event(event, GitHub(repo, dry_run=args.dry_run), guard)


if __name__ == "__main__":
    sys.exit(main())
