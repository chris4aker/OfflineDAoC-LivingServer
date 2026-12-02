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
- `merge-ready` removed, a draft, or a new commit: auto-merge is turned off and the pull request leaves the queue. A new
  commit also removes both labels: it needs a fresh review.
- Enabling names the head the event saw (`expectedHeadOid`), and the enable comment records it; every later run checks the
  live head against it, so a lost synchronize run can't leave an unreviewed commit in the queue. A failed disable fails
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
                   f"`{OVERRIDE}` to let the queue take it:\n{listed}{more}")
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
        plan.summary = f"{LABEL} removed: auto-merge off, out of the queue"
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


def override_added_by_owner(events: list[dict], owners: list[str]) -> bool:
    """The latest `labeled` event for owner-approved-merge (issue events, oldest first) was by an owner, by hand.

    Every agent session authenticates as the owner's login too, but its events carry performed_via_github_app (the
    review of #971: slug "claude"); only an event with no app counts."""
    last = None
    for e in events:
        if e.get("event") == "labeled" and (e.get("label") or {}).get("name") == OVERRIDE:
            last = e
    if last is None:
        return False
    return (last.get("actor") or {}).get("login") in owners and last.get("performed_via_github_app") is None


ENABLED_RE = re.compile(r"<!-- merge-ready \(#969\) enabled-head=([0-9a-f]{40}) -->")
BOT_LOGIN = "github-actions[bot]"


def enabled_head(comments: list[dict], owners: list[str]) -> str | None:
    """The head commit the latest trusted enable comment names (issue comments, oldest first), or None.

    Trusted: written by the workflow's own token (github-actions[bot]), or by an owner login with no app (the optional
    MERGE_READY_TOKEN); never an agent session's comment."""
    found = None
    for c in comments:
        login = (c.get("user") or {}).get("login")
        if login != BOT_LOGIN and not (login in owners and c.get("performed_via_github_app") is None):
            continue
        m = ENABLED_RE.search(c.get("body") or "")
        if m:
            found = m.group(1)
    return found


def head_moved(payload_head: str, state: dict, recorded: str | None) -> str | None:
    """Why the reviewed head is no longer the head, or None.

    payload_head: the head in this event's payload; state: the live pull request (headRefOid, autoMergeRequest,
    isInMergeQueue); recorded: the head the last enable comment names. Catches a synchronize run that was lost (cancelled,
    failed) after auto-merge was turned on."""
    current = state.get("headRefOid") or ""
    if current and payload_head and current != payload_head:
        return f"The head is now `{current[:12]}`, newer than this event's `{payload_head[:12]}`"
    if state.get("autoMergeRequest") or state.get("isInMergeQueue"):
        if recorded is None:
            return (f"Auto-merge is on for `{current[:12]}` but no merge-ready enable comment names the head it was "
                    "turned on for")
        if recorded != current:
            return f"Auto-merge was turned on for `{recorded[:12]}`, but the head is now `{current[:12]}`"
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

    def comment(self, number: int, text: str, enabled_for: str | None = None):
        marker = f"<!-- merge-ready (#969) enabled-head={enabled_for} -->" if enabled_for else MARKER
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
                return "its checks already passed and main has no merge queue yet: merge it by hand"
            raise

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


def owner_override(gh: GitHub, number: int, action: str, label: str | None, owners: list[str], sleep=time.sleep) -> bool:
    """override_added_by_owner from the issue events. Right after the label is added the events API can lag: when this
    event added the override and no labeled event for it is listed yet, read again a few times."""
    events = gh.events(number)
    for _ in range(5):
        if not (action == "labeled" and label == OVERRIDE) or any(
                e.get("event") == "labeled" and (e.get("label") or {}).get("name") == OVERRIDE for e in events):
            break
        sleep(3)
        events = gh.events(number)
    return override_added_by_owner(events, owners)


def run_event(event: dict, gh: GitHub, guard: Guard, sleep=time.sleep) -> int:
    pr = event["pull_request"]
    number = pr["number"]
    action = event.get("action", "")
    label = (event.get("label") or {}).get("name")
    sender = (event.get("sender") or {}).get("login", "")
    labels = {lb["name"] for lb in pr.get("labels", [])}
    head = (pr.get("head") or {}).get("sha") or ""
    turning_off = action in ("synchronize", "converted_to_draft") or (action == "unlabeled" and label == LABEL)

    files = None
    override_by_owner = False
    moved = None
    if LABEL in labels and not turning_off:
        files = gh.files(number, int(pr.get("changed_files") or 0))
        moved = head_moved(head, gh.state(pr["node_id"]), enabled_head(gh.comments(number), guard.owners))
    if OVERRIDE in labels:
        override_by_owner = owner_override(gh, number, action, label, guard.owners, sleep)
    plan = decide(action, pr, label, guard, files, override_by_owner, moved)
    print(f"PR #{number} {action}{' ' + label if label else ''} by {sender}, head {head[:12]}: {plan.summary}")

    outcome = ""
    if plan.disable:
        # Fail loudly: a disable that didn't happen may leave an unreviewed commit in the queue.
        try:
            outcome = gh.disable(pr["node_id"])
        except RuntimeError as e:
            print(f"::error::turning auto-merge off failed: {e}")
            try:
                gh.comment(number, f"Turning auto-merge off failed ({e}). Until it is off, the merge queue may still merge "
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
        except RuntimeError as e:
            gh.comment(number, f"`{LABEL}` is on, but auto-merge could not be enabled for `{head[:12]}`: {e}\n\nIf it says "
                               "auto-merge is not allowed, the owner turns on Settings, General, Pull Requests, \"Allow "
                               "auto-merge\" (docs/CI.md, \"Merge queue\"). If the head moved, review the new commit and "
                               "add the label again. Otherwise remove and add the label to try again.")
            print(f"::error::enabling auto-merge failed: {e}")
            return 1
    print(f"result: {outcome or 'no change'}")
    text = plan.comment
    if plan.enable and outcome:
        text = (text + "\n\n" if text else "") + f"`{LABEL}`: {outcome} (head `{head[:12]}`)."
    if text:
        gh.comment(number, text, enabled_for=head if plan.enable else None)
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
