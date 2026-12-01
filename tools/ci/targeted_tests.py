#!/usr/bin/env python3
"""Run a filtered server test run on GitHub's runners (the targeted-tests workflow, #961) and wait for its verdict.

Agents and reviewers use this instead of building and testing on the shared workspace:

    python3 tools/ci/targeted_tests.py --ref main-session/664-pets --filter "FullyQualifiedName~UT_CompanionRvrPets664"

It dispatches the workflow, finds its run by a unique label, waits, prints the job summary (counts and failing tests)
and exits 0 on PASS, 1 on FAIL, 2 when it could not start or find the run. --no-wait prints the run id and returns.

Mutation check (a reviewer proving a test catches a break): commit the one-line break on a throwaway branch named
tmp/<pr>-<what> (never a real branch), push it, run this with --ref tmp/<pr>-<what> --expect fail, then delete the
branch (git push origin --delete tmp/<pr>-<what>). docs/CI.md, "Targeted test runs", has the whole recipe.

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


def gh(*args: str) -> str:
    return subprocess.run(["gh", "api", *args], check=True, capture_output=True, text=True).stdout


def dispatch(ref: str, test_filter: str, label: str) -> None:
    gh("-X", "POST", f"repos/{REPO}/actions/workflows/{WORKFLOW}/dispatches",
       "-f", "ref=main", "-f", f"inputs[ref]={ref}", "-f", f"inputs[filter]={test_filter}", "-f", f"inputs[label]={label}")


def find_run(label: str, timeout_s: int = 120) -> dict | None:
    deadline = time.time() + timeout_s
    while time.time() < deadline:
        runs = json.loads(gh(f"repos/{REPO}/actions/workflows/{WORKFLOW}/runs?event=workflow_dispatch&per_page=30"))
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


def build_failed(run_id: int) -> bool:
    jobs = json.loads(gh(f"repos/{REPO}/actions/runs/{run_id}/jobs"))
    return any(step.get("conclusion") == "failure" and step["name"] in ("Build server", "Run actions/checkout@v4")
               for job in jobs.get("jobs", []) for step in job.get("steps", []))


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--ref", required=True, help="branch, tag or sha to build and test")
    ap.add_argument("--filter", required=True, help="dotnet test --filter expression")
    ap.add_argument("--label", default="", help="text for the run name (a random suffix is added)")
    ap.add_argument("--expect", choices=("pass", "fail"), default="pass",
                    help="'fail' for a mutation check: exit 0 when the run fails")
    ap.add_argument("--no-wait", action="store_true")
    ap.add_argument("--timeout", type=int, default=50 * 60, help="seconds to wait for the run (default 50 min)")
    args = ap.parse_args(argv)

    label = f"{args.label or args.ref.replace('/', '-')}-{secrets.token_hex(3)}"
    try:
        dispatch(args.ref, args.filter, label)
    except subprocess.CalledProcessError as e:
        print(f"could not start the run: {e.stderr.strip()}", file=sys.stderr)
        return 2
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
    passed = run.get("conclusion") == "success"
    if not passed and build_failed(run["id"]):
        print("verdict: BUILD FAILED, so no test ran; a mutation that doesn't compile proves nothing", file=sys.stderr)
        return 2
    print(f"verdict: {'PASS' if passed else 'FAIL'} ({run.get('conclusion')}); the job summary on the run page lists "
          "the counts and each failing test")
    if args.expect == "fail":
        return 0 if not passed else 1
    return 0 if passed else 1


if __name__ == "__main__":
    sys.exit(main())
