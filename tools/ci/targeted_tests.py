#!/usr/bin/env python3
"""Run a filtered server test run on GitHub's runners (the targeted-tests workflow, #961) and wait for its verdict.

Agents and reviewers use this instead of building and testing on the shared workspace:

    python3 tools/ci/targeted_tests.py --ref main-session/664-pets --filter "FullyQualifiedName~UT_CompanionRvrPets664"

It dispatches the workflow, finds its run by a unique label, waits, prints the job summary (counts and failing tests)
and exits 0 on PASS, 1 when a test failed, 2 when there is no test result to judge (it could not start or find the run,
an API error, a build failure, a filter that matched nothing, a cancelled or timed-out run). --no-wait prints the run id
and returns. With --expect fail (a mutation check) it exits 0 only when a test failed, 1 when every test passed (the
break was not caught) and 2 otherwise.

Mutation check (a reviewer proving a test catches a break): commit the one-line break on a throwaway branch named
tmp/<pr>-<what> (never a real branch), push it and run this with --ref tmp/<pr>-<what> --expect fail. Leave the branch:
the daily tmp-branch-cleanup workflow (#964) deletes tmp/ branches a day old. docs/CI.md, "Targeted test runs", has
the whole recipe.

Needs the GitHub CLI (`gh`) signed in with access to the repository. Uses the REST API only.
"""
from __future__ import annotations

import argparse
import json
import secrets
import subprocess
import sys
import time

REPO = "chris4aker/OfflineDAoC-LivingServer"
WORKFLOW = "targeted-tests.yml"


class ApiError(RuntimeError):
    pass


def gh(*args: str, tries: int = 4) -> str:
    """One `gh api` call; a failed read is retried (a 502 mid-wait must not look like a red test)."""
    last = ""
    for attempt in range(tries):
        proc = subprocess.run(["gh", "api", *args], capture_output=True, text=True)
        if proc.returncode == 0:
            return proc.stdout
        last = proc.stderr.strip()
        if args and args[0] == "-X":  # a write (the dispatch) is never repeated
            break
        time.sleep(5 * (attempt + 1))
    raise ApiError(last or "gh api failed")


def dispatch(ref: str, test_filter: str, label: str) -> None:
    gh("-X", "POST", f"repos/{REPO}/actions/workflows/{WORKFLOW}/dispatches",
       "-f", "ref=main", "-f", f"inputs[ref]={ref}", "-f", f"inputs[filter]={test_filter}", "-f", f"inputs[label]={label}")


def find_run(label: str, timeout_s: int = 120) -> dict | None:
    deadline = time.time() + timeout_s
    while time.time() < deadline:
        runs = json.loads(gh(f"repos/{REPO}/actions/workflows/{WORKFLOW}/runs?event=workflow_dispatch&per_page=100"))
        for run in runs.get("workflow_runs", []):
            if f"[{label}]" in (run.get("display_title") or ""):
                return run
        time.sleep(5)
    return None


def summary(run_id: int) -> str:
    jobs = json.loads(gh(f"repos/{REPO}/actions/runs/{run_id}/jobs"))
    lines = []
    for job in jobs.get("jobs", []):
        lines.append(f"job {job['name']}: {job.get('conclusion') or job.get('status')}")
        for step in job.get("steps", []):
            if step.get("conclusion") == "failure":
                lines.append(f"  failed step: {step['name']}")
    return "\n".join(lines)


TEST_FAILED_STEP = "A test failed"


def failed_steps(run_id: int) -> list[str]:
    jobs = json.loads(gh(f"repos/{REPO}/actions/runs/{run_id}/jobs"))
    return [step["name"] for job in jobs.get("jobs", []) for step in job.get("steps", [])
            if step.get("conclusion") == "failure"]


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--ref", required=True, help="branch, tag or sha to build and test")
    ap.add_argument("--filter", required=True, help="dotnet test --filter expression")
    ap.add_argument("--label", default="", help="text for the run name (a random suffix is added)")
    ap.add_argument("--expect", choices=("pass", "fail"), default="pass",
                    help="'fail' for a mutation check: exit 0 when the run fails")
    ap.add_argument("--no-wait", action="store_true")
    ap.add_argument("--timeout", type=int, default=70 * 60, help="seconds to wait for the run (default 70 min)")
    args = ap.parse_args(argv)

    label = f"{args.label or args.ref.replace('/', '-')}-{secrets.token_hex(3)}"
    try:
        dispatch(args.ref, args.filter, label)
    except ApiError as e:
        print(f"could not start the run: {e}", file=sys.stderr)
        return 2
    try:
        return wait_and_judge(label, args)
    except ApiError as e:
        print(f"GitHub API error while waiting (the run may still be going): {e}", file=sys.stderr)
        return 2


def wait_and_judge(label: str, args) -> int:
    run = find_run(label)
    if run is None:
        print(f"started, but no run named [{label}] appeared within 2 minutes", file=sys.stderr)
        return 2
    print(f"run {run['id']} [{label}] {run['html_url']}")
    if args.no_wait:
        return 0
    deadline = time.time() + args.timeout
    while run.get("status") != "completed" and time.time() < deadline:
        time.sleep(30)
        run = json.loads(gh(f"repos/{REPO}/actions/runs/{run['id']}"))
    if run.get("status") != "completed":
        print(f"run {run['id']} still {run.get('status')} after {args.timeout} s", file=sys.stderr)
        return 2
    print(summary(run["id"]))
    conclusion = run.get("conclusion")
    if conclusion == "success":
        print("verdict: PASS (the job summary on the run page has the counts)")
        return 1 if args.expect == "fail" else 0
    failed = failed_steps(run["id"])
    if conclusion == "failure" and failed == [TEST_FAILED_STEP]:
        print("verdict: FAIL, a test failed (the job summary on the run page names it)")
        return 0 if args.expect == "fail" else 1
    print(f"verdict: INCONCLUSIVE ({conclusion}; failed steps: {', '.join(failed) or 'none'}). No test result to judge: "
          "a build failure, a filter that matched nothing, a cancelled or timed-out run", file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main())
