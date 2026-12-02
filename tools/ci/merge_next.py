#!/usr/bin/env python3
"""Merging: next in line (issue #975). The serial merger that stands in for GitHub's merge queue, which a repository owned
by a user account doesn't have.

main's ruleset ("main: green checks") requires the six checks and, since 2026-12-01, a branch up to date with main
(strict). Auto-merge (turned on by merge-ready.yml) merges a pull request once both hold. Nothing keeps a waiting pull
request up to date, and a push made with the workflow's own token starts no workflow; this does both, one pull request
at a time. .github/workflows/merge-next.yml runs it (main's checkout only; it reads pull requests through the API):

1. Main's tip is tested: if it has no build-and-test run (a merge made through auto-merge that the workflow token turned
   on starts no push run), build-and-test, generated-files and navmesh are dispatched on main.
2. The line: open pull requests with `merge-ready` and auto-merge on that merge_ready.py would not refuse, oldest label
   first. Only the head of the line is worked on:
   - its head must be the reviewed one (merge-ready's enable record, or a clean update of it); otherwise auto-merge goes
     off and the label comes off (a lost synchronize run must not merge an unreviewed commit);
   - behind main: update-branch (expected_head_sha), record the new head, keep auto-merge on for it;
   - a required check missing on its head and no build-and-test run for it: dispatch build-and-test on its branch;
   - checks running: wait (the next trigger continues);
   - a required check failed: auto-merge off, `merge-ready` off, a comment naming the checks, then the next one;
   - all green and up to date: auto-merge merges it.

    python3 tools/ci/merge_next.py            # in the workflow (GH_TOKEN, gh on the PATH)
    python3 tools/ci/merge_next.py --dry-run  # print what it would do

Tests: source/tools/tests/test_merge_next.py. docs/CI.md, "Merging: next in line".
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import sys
import time
from dataclasses import dataclass, field
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import merge_ready as mr  # noqa: E402

REQUIRED = ("server", "launcher", "encounter-catalog", "new-client", "versions",
            "update-contract / released launcher takes this build")
CI_WORKFLOW = "build-and-test.yml"
MAIN_WORKFLOWS = ("build-and-test.yml", "generated-files.yml", "navmesh.yml")
FAILED = {"failure", "cancelled", "timed_out", "action_required", "startup_failure", "stale"}
PASSED = {"success", "neutral", "skipped"}
GRACE_MINUTES = 5
# Green and up to date but not merged for this long: taken out (review of #976), so the line can't stall.
STALL_MINUTES = 30


@dataclass
class Log:
    lines: list[str] = field(default_factory=list)

    def __call__(self, text: str):
        print(text)
        self.lines.append(text)


def parse_time(text: str) -> dt.datetime:
    return dt.datetime.fromisoformat(text.replace("Z", "+00:00"))


def required_state(check_runs: list[dict]) -> tuple[str, list[dict]]:
    """("green" | "pending" | "failed" | "missing", the failed or missing ones) for the required checks on one commit.

    The latest check run of each name counts (a dispatched run after a pull_request run replaces its result)."""
    latest: dict[str, dict] = {}
    for c in check_runs:
        if c.get("name") in REQUIRED and (c.get("app") or {}).get("slug", "github-actions") == "github-actions":
            if c["name"] not in latest or c.get("id", 0) > latest[c["name"]].get("id", 0):
                latest[c["name"]] = c
    failed = [c for c in latest.values() if c.get("status") == "completed" and c.get("conclusion") in FAILED]
    if failed:
        return "failed", failed
    missing = [{"name": n} for n in REQUIRED if n not in latest]
    if any(c.get("status") != "completed" for c in latest.values()):
        return "pending", []
    if missing:
        return "missing", missing
    if all(c.get("conclusion") in PASSED for c in latest.values()):
        return "green", []
    return "failed", [c for c in latest.values() if c.get("conclusion") not in PASSED]


class Api(mr.GitHub):
    """The REST calls merge-next needs, on top of merge_ready's (gh api)."""

    def ready_numbers(self) -> list[int]:
        items = self.paged(f"repos/{self.repo}/issues?state=open&labels={mr.LABEL}&per_page=100")
        return [i["number"] for i in items if i.get("pull_request")]

    def pull(self, number: int) -> dict:
        return self.get(f"repos/{self.repo}/pulls/{number}")

    def label_time(self, number: int) -> str:
        """When merge-ready was last added (the line's order)."""
        at = ""
        for e in self.events(number):
            if e.get("event") == "labeled" and (e.get("label") or {}).get("name") == mr.LABEL:
                at = e.get("created_at") or at
        return at or "9999"

    def check_runs(self, sha: str) -> list[dict]:
        out = self._gh("--paginate", "--slurp", f"repos/{self.repo}/commits/{sha}/check-runs?per_page=100")
        return [c for page in json.loads(out) for c in page.get("check_runs", [])]

    def workflow_runs(self, workflow: str, sha: str) -> list[dict]:
        return self.get(f"repos/{self.repo}/actions/workflows/{workflow}/runs?head_sha={sha}&per_page=50") \
            .get("workflow_runs", [])

    def commit_time(self, sha: str) -> str:
        return self.get(f"repos/{self.repo}/commits/{sha}")["commit"]["committer"]["date"]

    def dispatch(self, workflow: str, ref: str, inputs: dict | None = None):
        body = {"ref": ref, "inputs": inputs or {}}
        self.write(f"dispatch {workflow} on {ref} {inputs or ''}".rstrip(),
                   lambda: self._gh("-X", "POST", f"repos/{self.repo}/actions/workflows/{workflow}/dispatches", body=body))

    def update_branch(self, number: int, expected: str):
        self.write(f"update-branch #{number} (expected head {expected[:12]})",
                   lambda: self._gh("-X", "PUT", f"repos/{self.repo}/pulls/{number}/update-branch",
                                    body={"expected_head_sha": expected}))


def test_main_tip(api: Api, log: Log, now: dt.datetime) -> None:
    tip = api.main_sha()
    missing = [wf for wf in MAIN_WORKFLOWS if not api.workflow_runs(wf, tip)]
    if not missing:
        log(f"main {tip[:12]}: tested ({', '.join(MAIN_WORKFLOWS)} have runs)")
        return
    age = now - parse_time(api.commit_time(tip))
    if age < dt.timedelta(minutes=GRACE_MINUTES):
        log(f"main {tip[:12]}: no run yet for {', '.join(missing)}, {int(age.total_seconds())} s old; waiting for its "
            "push runs")
        return
    for wf in missing:
        api.dispatch(wf, mr.BASE)
    log(f"main {tip[:12]}: dispatched {', '.join(missing)} (no push run: a merge by the workflow token starts none)")


def take_out(api: Api, pr: dict, why: str, log: Log) -> None:
    """Auto-merge off, merge-ready off, a comment. Raises on failure: a PR left half in the line fails the run."""
    n = pr["number"]
    api.disable(pr["node_id"])
    api.remove_label(n, mr.LABEL)
    api.comment(n, f"Next in line (#975): taken out of the line. {why}\n\nFix it, get it reviewed again, and add "
                   f"`{mr.LABEL}` again.")
    log(f"#{n}: taken out: {why.splitlines()[0]}")


def line(api: Api, guard: mr.Guard, log: Log, sleep=time.sleep) -> list[dict]:
    """The eligible pull requests, oldest merge-ready label first."""
    out = []
    for n in api.ready_numbers():
        pr = api.pull(n)
        labels = {lb["name"] for lb in pr.get("labels", [])}
        if pr.get("auto_merge") is None:
            log(f"#{n}: merge-ready but auto-merge is off (merge-ready refused it, or hasn't run): not in line")
            continue
        files = api.files(n, int(pr.get("changed_files") or 0))
        hits = mr.guard_hits(guard, files or [])
        override = mr.OVERRIDE in labels and mr.owner_override(api, n, guard.owners, sleep=sleep)
        why = mr.refusals(pr, labels, hits, override, files is not None)
        if why:
            # Out, not just skipped (review of #976): with auto-merge on it could still merge once up to date and green,
            # e.g. after a needs-owner label added by a workflow token, which starts no merge-ready run.
            try:
                take_out(api, pr, "merge-ready's rules refuse it now:\n" + "\n".join(f"- {w}" for w in why), log)
            except RuntimeError as e:
                print(f"::error::#{n}: taking it out failed: {e}")
                raise
            continue
        pr["_label_time"] = api.label_time(n)
        out.append(pr)
    out.sort(key=lambda p: (p["_label_time"], p["number"]))
    return out


def work_on(api: Api, pr: dict, main: str, token_kind: str, log: Log, now: dt.datetime, owners: list[str],
            sleep=time.sleep) -> str:
    """One step for the head of the line: "waiting" (it stays at the head) or "out" (look at the next one)."""
    n, head = pr["number"], pr["head"]["sha"]
    if (pr["head"].get("repo") or {}).get("full_name") != api.repo:
        take_out(api, pr, "Its branch is in another repository, where merge-next can't update it or start its checks: "
                          "the owner merges it by hand.", log)
        return "out"

    # The head must be the reviewed one (merge-ready's backstop, so a lost synchronize run can't merge an unreviewed
    # commit through the line).
    recorded = mr.enabled_head(api.comments(n), owners)  # merge-ready's trusted records only
    if recorded != head:
        why = mr.clean_update(api.history, recorded, head, main) if recorded else "no merge-ready record of the reviewed head"
        if why is not None:
            take_out(api, pr, f"Its head `{head[:12]}` is not the reviewed one ({why}).", log)
            return "out"
        api.comment(n, f"`{head[:12]}` updates the reviewed head with main and changes nothing else: the review stands.",
                    enabled_for=head)
        recorded = head

    behind = int(api.compare(head, main).get("ahead_by") or 0)  # commits on main the branch lacks
    if behind:
        if pr.get("mergeable") is None:
            # GitHub hasn't worked it out yet (it starts when the pull request is read): the next run sees it.
            log(f"#{n}: {behind} behind main; GitHub is still working out whether it merges cleanly")
            return "waiting"
        if pr.get("mergeable") is False:
            take_out(api, pr, f"It conflicts with main ({behind} commits behind): merge main in and resolve it.", log)
            return "out"
        try:
            api.update_branch(n, head)
        except RuntimeError as e:
            # A conflict (HTTP 422) or any other refusal: out, so the line doesn't stall on it (review of #976).
            take_out(api, pr, f"Updating its branch with main failed: {e}", log)
            return "out"
        if api.dry_run:
            return "waiting"
        new = head
        for _ in range(12):
            sleep(5)
            new = api.pull(n)["head"]["sha"]
            if new != head:
                break
        if new == head:
            log(f"#{n}: update-branch asked ({behind} behind); its new head isn't there yet")
            return "waiting"
        why = mr.clean_update(api.history, head, new, api.main_sha())
        if why is not None:
            take_out(api, pr, f"The update of its branch didn't come out as a clean merge of main ({why}).", log)
            return "out"
        outcome = api.enable(pr["node_id"], new)
        api.comment(n, f"Next in line (#975): updated with main (`{new[:12]}`, {behind} commits). The review stands; "
                       f"`{mr.LABEL}`: {outcome}. Its checks run next.", enabled_for=new)
        log(f"#{n}: updated {head[:12]} -> {new[:12]} ({behind} behind)")
        return "waiting"

    state, which = required_state(api.check_runs(head))
    if state == "green":
        done = max((c.get("completed_at") or "" for c in api.check_runs(head) if c.get("name") in REQUIRED), default="")
        waited = now - parse_time(done) if done else dt.timedelta(0)
        if waited > dt.timedelta(minutes=STALL_MINUTES):
            take_out(api, pr, f"It has been up to date and green on `{head[:12]}` for {int(waited.total_seconds() // 60)} "
                              "minutes and auto-merge hasn't merged it (auto-merge turned off, or another rule of main's "
                              "ruleset blocks it), so the line moves on.", log)
            return "out"
        log(f"#{n}: up to date and green on {head[:12]}: auto-merge merges it")
        return "waiting"
    if state == "pending":
        log(f"#{n}: checks running on {head[:12]}")
        return "waiting"
    if state == "failed":
        names = "\n".join(f"- `{c['name']}`: {c.get('conclusion')} ({c.get('html_url', '')})" for c in which)
        take_out(api, pr, f"Required checks failed on `{head[:12]}`, up to date with main:\n{names}", log)
        return "out"
    # Missing: start them, unless a run is already on the way.
    runs = api.workflow_runs(CI_WORKFLOW, head)
    if any(r.get("status") != "completed" for r in runs):
        log(f"#{n}: build-and-test running on {head[:12]}")
        return "waiting"
    if any(r.get("event") == "workflow_dispatch" for r in runs):
        names = ", ".join(f"`{c['name']}`" for c in which)
        take_out(api, pr, f"A dispatched build-and-test on `{head[:12]}` finished without the required checks {names}.",
                 log)
        return "out"
    age = now - parse_time(api.commit_time(head))
    if token_kind == "pat" and age < dt.timedelta(minutes=GRACE_MINUTES):
        log(f"#{n}: no checks yet on {head[:12]} ({int(age.total_seconds())} s old); its pull_request run is starting")
        return "waiting"
    api.dispatch(CI_WORKFLOW, pr["head"]["ref"], {"candidate_install": "false"})
    log(f"#{n}: dispatched build-and-test on {pr['head']['ref']} ({head[:12]}): the update was pushed by the workflow "
        "token, which starts no pull_request run")
    return "waiting"


def run(api: Api, guard: mr.Guard, token_kind: str, now: dt.datetime | None = None, sleep=time.sleep) -> int:
    log = Log()
    now = now or dt.datetime.now(dt.timezone.utc)
    rc = 0
    try:
        test_main_tip(api, log, now)
    except RuntimeError as e:
        print(f"::error::testing main's tip: {e}")
        rc = 1
    main = api.main_sha()
    try:
        queue = line(api, guard, log, sleep)
    except RuntimeError as e:
        print(f"::error::reading the line: {e}")
        return 1
    log(f"line: {', '.join('#' + str(p['number']) for p in queue) or 'empty'}")
    for pr in queue:
        try:
            if work_on(api, pr, main, token_kind, log, now, guard.owners, sleep) == "waiting":
                break
        except RuntimeError as e:
            print(f"::error::#{pr['number']}: {e}")
            rc = 1
            break
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as fh:
            fh.write("## merge-next\n" + "".join(f"- {line_}\n" for line_ in log.lines))
    return rc


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--guard", type=Path, default=mr.GUARD_FILE)
    args = ap.parse_args(argv)
    repo = os.environ.get("GITHUB_REPOSITORY")
    if not repo:
        ap.error("GITHUB_REPOSITORY is not set")
    token_kind = os.environ.get("MERGE_NEXT_TOKEN_KIND", "github")
    return run(Api(repo, dry_run=args.dry_run), mr.load_guard(args.guard), token_kind)


if __name__ == "__main__":
    sys.exit(main())
