"""Issue #964: delete the throwaway tmp/* branches that mutation and review checks leave behind.

docs/CI.md ("Targeted test runs") puts every deliberate break on a branch named tmp/<pr>-<what>. The workspaces that push
them can't delete branches, so this runs daily from .github/workflows/tmp-branch-cleanup.yml with the repo's own token.

Rules:
- Only branches whose name starts with "tmp/". Every other branch is left to branch-cleanup (#645).
- A tmp/ branch is deleted once its newest commit is more than --min-age-hours old (default 24).
- A tmp/ branch is kept while an open pull request uses it as its head or base, while a workflow run on it is queued
  or running (a targeted-tests mutation check still waiting), or while it is protected.
- Nothing is tagged or archived: a tmp/ branch holds a deliberate break, never work to keep.
- The default is a dry run; --apply deletes.
"""
from __future__ import annotations

import argparse
import json
import os
import re
import subprocess
import sys
import urllib.parse
import urllib.request
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone

PREFIX = "tmp/"


@dataclass
class TmpBranch:
    name: str
    sha: str
    committed: datetime
    protected: bool = False


@dataclass
class Verdict:
    name: str
    sha: str
    committed: str
    delete: bool
    why: str
    result: str = ""


def decide(branches: list[TmpBranch], open_pr_heads: set[str], now: datetime, min_age: timedelta) -> list[Verdict]:
    out = []
    for b in sorted(branches, key=lambda b: b.name):
        if not b.name.startswith(PREFIX):
            continue  # never ours, even if a caller passes it
        age = now - b.committed
        if b.protected:
            keep, why = True, "protected"
        elif b.name in open_pr_heads:
            keep, why = True, "an open pull request uses it (as head or base)"
        elif age <= min_age:
            keep, why = True, f"newest commit {age.total_seconds() / 3600:.1f} h old"
        else:
            keep, why = False, f"newest commit {age.total_seconds() / 3600:.1f} h old"
        out.append(Verdict(b.name, b.sha, b.committed.isoformat(), not keep, why))
    return out


# ---- collecting (git and the GitHub REST API) -------------------------------------------------------------------

def git(*args: str) -> str:
    return subprocess.run(["git", *args], check=True, capture_output=True, text=True).stdout


def api_pages(path: str, token: str):
    url = f"https://api.github.com/{path}"
    while url:
        req = urllib.request.Request(url, headers={"Accept": "application/vnd.github+json",
                                                   "Authorization": f"Bearer {token}",
                                                   "X-GitHub-Api-Version": "2022-11-28"})
        with urllib.request.urlopen(req, timeout=60) as r:
            yield from json.loads(r.read().decode("utf-8"))
            m = re.search(r'<([^>]+)>;\s*rel="next"', r.headers.get("Link", ""))
            url = m.group(1) if m else ""


def collect(remote: str, repo: str, token: str):
    git("fetch", "--quiet", "--prune", "--depth=1", remote, f"+refs/heads/{PREFIX}*:refs/remotes/{remote}/{PREFIX}*")
    protected = {b["name"] for b in api_pages(f"repos/{repo}/branches?per_page=100&protected=true", token)}
    open_heads: set[str] = set()
    for p in api_pages(f"repos/{repo}/pulls?state=open&per_page=100", token):
        if (p.get("head") or {}).get("repo") and p["head"]["repo"]["full_name"].lower() == repo.lower():
            open_heads.add(p["head"]["ref"])
        open_heads.add((p.get("base") or {}).get("ref", ""))  # a tmp/ branch some PR targets is kept too
    branches = []
    fmt = "%(refname:strip=3)\t%(objectname)\t%(committerdate:iso-strict)"
    for line in git("for-each-ref", f"--format={fmt}", f"refs/remotes/{remote}/{PREFIX}").splitlines():
        name, sha, date = line.split("\t")
        branches.append(TmpBranch(name, sha, datetime.fromisoformat(date), name in protected))
    return branches, open_heads


ACTIVE_STATUSES = ("queued", "in_progress", "waiting", "pending", "requested")


def has_active_run(repo: str, token: str, branch: str, get=None) -> bool:
    """True when a workflow run on this branch is queued or running (a mutation check still waiting keeps its branch).
    Asked per branch, so a busy repo can't push it past a page; any API error or odd answer raises (fail closed)."""
    get = get or _get_json
    for status in ACTIVE_STATUSES:
        data = get(f"repos/{repo}/actions/runs?branch={urllib.parse.quote(branch, safe='')}&status={status}&per_page=1",
                   token)
        if data["total_count"] > 0:  # KeyError on an unexpected answer: fail closed
            return True
    return False


def _get_json(path: str, token: str):
    req = urllib.request.Request(f"https://api.github.com/{path}",
                                 headers={"Accept": "application/vnd.github+json", "Authorization": f"Bearer {token}",
                                          "X-GitHub-Api-Version": "2022-11-28"})
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.loads(r.read().decode("utf-8"))


def active_targeted_refs(repo: str, token: str, get=None) -> set[str]:
    """The refs of queued or running targeted-tests runs. targeted_tests.py dispatches them on main and passes the tmp/
    branch only as an input, so their run name ("targeted-tests [<label>] <ref> :: <filter>") is the only place the
    branch shows. Pages through every run; if GitHub reports more runs than were read, it raises (fail closed)."""
    get = get or _get_json
    refs: set[str] = set()
    for status in ACTIVE_STATUSES:
        page, seen, total = 1, 0, None
        while True:
            data = get(f"repos/{repo}/actions/workflows/targeted-tests.yml/runs?status={status}&per_page=100&page={page}",
                       token)
            total = data["total_count"]
            runs = data["workflow_runs"]
            for run in runs:
                m = re.search(r"\] (\S+) :: ", run.get("display_title") or run.get("name") or "")
                if m:
                    refs.add(m.group(1))
            seen += len(runs)
            if seen >= total or not runs:
                break
            page += 1
        if seen < total:
            raise RuntimeError(f"read {seen} of {total} {status} targeted-tests runs; keeping every branch")
    return refs


def keep_running(verdicts: list[Verdict], repo: str, token: str, get=None) -> None:
    """Turns a delete verdict into a keep while a workflow run on its branch is queued or running, or a targeted-tests
    run (dispatched on main) is testing it."""
    if not any(v.delete for v in verdicts):
        return
    targeted = active_targeted_refs(repo, token, get)
    for v in verdicts:
        if not v.delete:
            continue
        if v.name in targeted:
            v.delete, v.why = False, "a targeted-tests run is testing it"
        elif has_active_run(repo, token, v.name, get):
            v.delete, v.why = False, "a workflow run on it is queued or running"


def apply(verdicts: list[Verdict], remote: str, run=subprocess.run) -> int:
    failures = 0
    for v in verdicts:
        if not v.delete:
            continue
        # --force-with-lease pins the sha we judged: a branch pushed again since is left alone.
        r = run(["git", "push", remote, f"--force-with-lease=refs/heads/{v.name}:{v.sha}", f":refs/heads/{v.name}"],
                capture_output=True, text=True)
        if r.returncode == 0:
            v.result = "deleted"
        else:
            err = (r.stderr or "").strip().splitlines()
            v.result = "failed: " + err[-1] if err else "failed"
            failures += 1
    return failures


def summary(verdicts: list[Verdict], applying: bool) -> str:
    n_del = sum(v.delete for v in verdicts)
    lines = [f"## tmp/ branch cleanup ({'applied' if applying else 'dry run: nothing was changed'})", "",
             f"{len(verdicts)} tmp/ branches; {n_del} {'to delete' if not applying else 'judged old enough'}, "
             f"{len(verdicts) - n_del} kept.", ""]
    if verdicts:
        lines += ["| Branch | Tip | Newest commit | Verdict | Why |" + (" Result |" if applying else ""),
                  "|---|---|---|---|---|" + ("---|" if applying else "")]
        for v in verdicts:
            lines.append(f"| `{v.name}` | `{v.sha[:12]}` | {v.committed} | {'delete' if v.delete else 'keep'} | {v.why} |"
                         + (f" {v.result or 'kept'} |" if applying else ""))
    return "\n".join(lines) + "\n"


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--apply", action="store_true", help="delete; without it this is a dry run")
    ap.add_argument("--min-age-hours", type=float, default=24.0)
    ap.add_argument("--remote", default="origin")
    ap.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""), help="owner/name")
    ap.add_argument("--summary", help="also append the Markdown summary here (the workflow's step summary)")
    a = ap.parse_args(argv)
    if a.min_age_hours < 1:
        print("--min-age-hours must be at least 1, so a check still running keeps its branch", file=sys.stderr)
        return 2
    token = os.environ.get("GITHUB_TOKEN") or os.environ.get("GH_TOKEN", "")
    if not a.repo or not token:
        print("needs --repo (or GITHUB_REPOSITORY) and GITHUB_TOKEN", file=sys.stderr)
        return 2
    branches, open_heads = collect(a.remote, a.repo, token)
    verdicts = decide(branches, open_heads, datetime.now(timezone.utc), timedelta(hours=a.min_age_hours))
    keep_running(verdicts, a.repo, token)
    failures = apply(verdicts, a.remote) if a.apply else 0
    text = summary(verdicts, a.apply)
    print(text)
    if a.summary:
        with open(a.summary, "a", encoding="utf-8") as f:
            f.write(text)
    if failures:
        print(f"{failures} branch(es) could not be deleted; see the Result column.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
