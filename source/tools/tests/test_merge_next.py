"""Tests for tools/ci/merge_next.py, merging next in line (issue #975).

    python3 -m unittest discover -s source/tools/tests -p test_merge_next.py -v

A fake GitHub: the line's order and who is in it, the update when behind, the dispatch when checks are missing, waiting
while they run, taking a failing pull request out and moving to the next, the reviewed-head backstop, and main's tip.
"""
import datetime as dt
import re
import sys
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(REPO / "tools" / "ci"))

import merge_next as mn  # noqa: E402
import merge_ready as mr  # noqa: E402

sys.path.insert(0, str(Path(__file__).resolve().parent))
import gitmerge_fixture as gf  # noqa: E402

GUARD = mr.load_guard()
NOW = dt.datetime(2026, 12, 2, 12, 0, tzinfo=dt.timezone.utc)
OLD = "2026-12-02T11:00:00Z"
MAIN = "5" * 40
MAIN_OLD = "6" * 40


def sha(c):
    return c * 40


def green(head):
    return [{"id": i + 1, "name": n, "status": "completed", "conclusion": "success", "app": {"slug": "github-actions"}}
            for i, n in enumerate(mn.REQUIRED)]


def record(head):
    return {"user": {"login": mr.BOT_LOGIN}, "performed_via_github_app": None,
            "body": f"<!-- merge-ready (#969) enabled-head={head} -->\nok"}


class Fake(mn.Api):
    def __init__(self, prs, tip_runs=True):
        super().__init__("o/r")
        self.prs = {p["number"]: p for p in prs}
        self.calls = []
        self.checks = {}           # sha -> check runs
        self.runs = {}             # (workflow, sha) -> runs
        self.behind = {}           # head sha -> commits behind main
        self.comments_ = {p["number"]: [record(p["head"]["sha"])] for p in prs}
        self.label_at = {}
        self.after_update = {}     # number -> new head sha
        self.parents = {}
        self.bad_trees = set()
        self.tip_runs = tip_runs
        self.state_ = {}

    # merge_ready's calls
    def files(self, number, expected):
        return [{"filename": "docs/CI.md", "patch": "@@ -1 +1 @@\n+x"}]

    def events(self, number):
        return []

    def comments(self, number):
        return self.comments_.get(number, [])

    def remove_label(self, number, name):
        self.calls.append(f"remove {name} #{number}")
        self.prs[number]["labels"] = [lb for lb in self.prs[number]["labels"] if lb["name"] != name]

    def comment(self, number, text, enabled_for=None, cleared=False):
        self.calls.append(f"comment #{number}")
        if enabled_for:
            self.comments_.setdefault(number, []).append(record(enabled_for))

    def disable(self, node_id):
        self.calls.append(f"disable {node_id}")
        return "auto-merge off"

    merge_error = None

    def merge_now(self, node_id, head, number=None, guard=None, sleep=None):
        self.calls.append(f"merge {node_id} {head[:4]}")
        if self.merge_error:
            raise RuntimeError(self.merge_error)
        return f"merged ({head[:12]})"

    def enable(self, node_id, head):
        self.calls.append(f"enable {node_id} {head[:4]}")
        return "auto-merge on"

    @property
    def history(self):
        fake = self

        class History:
            def fetch(self, *shas):
                pass

            def parents(self, s):
                return fake.parents.get(s, [])

            def is_ancestor(self, a, b):
                return a == MAIN_OLD and b == MAIN

            def merged_tree(self, p1, p2):
                return "tree-git"

            def tree(self, s):
                return "tree-other" if s in fake.bad_trees else "tree-git"
        return History()

    def compare(self, base, head):
        return {"ahead_by": self.behind.get(base, 0)} if head == MAIN else {}

    def main_sha(self):
        return MAIN

    # merge_next's calls
    def ready_numbers(self):
        return [n for n, p in self.prs.items() if any(lb["name"] == mr.LABEL for lb in p["labels"])]

    def pull(self, number):
        p = self.prs[number]
        if number in self.after_update and "update" in " ".join(self.calls):
            p["head"]["sha"] = self.after_update[number]
        return p

    def label_time(self, number):
        return self.label_at.get(number, "2026-12-02T10:00:00Z")

    def check_runs(self, s):
        return self.checks.get(s, [])

    def workflow_runs(self, workflow, s):
        if s == MAIN and self.tip_runs:
            return [{"status": "completed", "event": "push"}]
        return self.runs.get((workflow, s), [])

    def commit_time(self, s):
        return OLD

    def dispatch(self, workflow, ref, inputs=None):
        self.calls.append(f"dispatch {workflow} {ref} {inputs or ''}".rstrip())

    def update_branch(self, number, expected):
        self.calls.append(f"update #{number} {expected[:4]}")


def pr(number, head, labels=(mr.LABEL,), auto=True, mergeable=True, draft=False):
    return {"number": number, "node_id": f"PR{number}", "state": "open", "draft": draft, "base": {"ref": "main"},
            "head": {"sha": head, "ref": f"branch-{number}", "repo": {"full_name": "o/r"}},
            "labels": [{"name": n} for n in labels], "auto_merge": {"merge_method": "merge"} if auto else None,
            "changed_files": 1, "mergeable": mergeable}


def run(api, token="github"):
    return mn.run(api, GUARD, token, now=NOW, sleep=lambda s: None)


class RequiredState(unittest.TestCase):
    def test_states(self):
        self.assertEqual(mn.required_state(green("x"))[0], "green")
        runs = green("x")
        runs[0] = dict(runs[0], status="in_progress", conclusion=None)
        self.assertEqual(mn.required_state(runs)[0], "pending")
        runs = green("x")
        runs[2] = dict(runs[2], conclusion="failure")
        state, which = mn.required_state(runs)
        self.assertEqual((state, which[0]["name"]), ("failed", runs[2]["name"]))
        self.assertEqual(mn.required_state(green("x")[:-1])[0], "missing")
        self.assertEqual(mn.required_state([])[0], "missing")

    def test_a_completed_run_without_a_completion_time_is_not_finished(self):
        runs = green("x")
        runs[0] = dict(runs[0], completed_at=None)
        self.assertEqual(mn.required_state(runs)[0], "pending")

    def test_the_latest_run_of_a_name_counts(self):
        runs = green("x") + [{"id": 99, "name": "server", "status": "completed", "conclusion": "failure"}]
        self.assertEqual(mn.required_state(runs)[0], "failed")
        runs = [{"id": 0, "name": "server", "status": "completed", "conclusion": "failure"}] + green("x")
        self.assertEqual(mn.required_state(runs)[0], "green")

    def test_the_required_names_are_build_and_tests_jobs(self):
        text = (REPO / ".github/workflows/build-and-test.yml").read_text(encoding="utf-8")
        for name in mn.REQUIRED:
            job = name.split(" / ")[0]
            self.assertRegex(text, rf"\n  {re.escape(job)}:\n", name)
        self.assertIn("name: released launcher takes this build",
                      (REPO / ".github/workflows/update-contract.yml").read_text(encoding="utf-8"))


class Line(unittest.TestCase):
    def test_oldest_label_first_and_only_the_head_is_worked_on(self):
        a, b = pr(1, sha("a")), pr(2, sha("b"))
        api = Fake([a, b])
        api.label_at = {1: "2026-12-02T10:30:00Z", 2: "2026-12-02T10:00:00Z"}
        api.behind = {sha("a"): 3, sha("b"): 3}
        run(api)
        self.assertIn("update #2 bbbb", api.calls)
        self.assertNotIn("update #1 aaaa", api.calls)

    def test_who_is_not_in_line(self):
        api = Fake([pr(1, sha("a"), auto=False), pr(2, sha("b"), labels=(mr.LABEL, "needs-owner")),
                    pr(3, sha("c"), draft=True)])
        api.comments_[1] = []  # auto-merge off and no enable record: merge-ready refused it or hasn't run
        api.behind = {sha("a"): 1, sha("b"): 1, sha("c"): 1}
        run(api)
        self.assertFalse([c for c in api.calls if c.startswith(("update", "dispatch"))], api.calls)


class HeadOfLine(unittest.TestCase):
    def test_behind_main_it_updates_records_the_new_head_and_keeps_auto_merge(self):
        api = Fake([pr(1, sha("a"))])
        api.behind = {sha("a"): 2}
        api.after_update = {1: sha("e")}
        api.parents = {sha("e"): [sha("a"), MAIN_OLD]}
        self.assertEqual(run(api), 0)
        self.assertIn("update #1 aaaa", api.calls)
        self.assertIn("enable PR1 eeee", api.calls)
        self.assertEqual(mr.enabled_head(api.comments(1), GUARD.owners), sha("e"))

    def test_an_update_that_is_not_clean_takes_it_out(self):
        api = Fake([pr(1, sha("a"))])
        api.behind = {sha("a"): 2}
        api.after_update = {1: sha("e")}
        api.parents = {sha("e"): [sha("f"), MAIN_OLD]}
        run(api)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)

    def test_a_conflict_takes_it_out_and_the_next_one_is_worked_on(self):
        api = Fake([pr(1, sha("a"), mergeable=False), pr(2, sha("b"))])
        api.label_at = {1: "2026-12-02T09:00:00Z"}
        api.behind = {sha("a"): 1, sha("b"): 1}
        run(api)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)
        self.assertIn("update #2 bbbb", api.calls)

    def test_missing_checks_after_an_update_are_dispatched_on_its_branch(self):
        api = Fake([pr(1, sha("a"))])
        run(api)
        self.assertIn("dispatch build-and-test.yml branch-1 {'candidate_install': 'false'}", api.calls)

    def test_with_the_owners_token_a_fresh_commit_waits_for_its_own_run(self):
        api = Fake([pr(1, sha("a"))])
        api.commit_time = lambda s: "2026-12-02T11:58:00Z"
        run(api, token="pat")
        self.assertFalse([c for c in api.calls if c.startswith("dispatch")])

    def test_it_waits_while_checks_or_a_run_are_going(self):
        api = Fake([pr(1, sha("a")), pr(2, sha("b"))])
        api.label_at = {1: "2026-12-02T09:00:00Z"}
        api.runs[("build-and-test.yml", sha("a"))] = [{"status": "in_progress", "event": "workflow_dispatch"}]
        run(api)
        self.assertFalse([c for c in api.calls if c.startswith(("dispatch", "update"))], api.calls)
        pending = green(sha("a"))
        pending[0] = dict(pending[0], status="queued", conclusion=None)
        api.checks[sha("a")] = pending
        run(api)
        self.assertFalse([c for c in api.calls if c.startswith(("dispatch", "update", "remove"))], api.calls)

    def test_failed_checks_take_it_out_with_a_comment_and_the_next_one_moves(self):
        api = Fake([pr(1, sha("a")), pr(2, sha("b"))])
        api.label_at = {1: "2026-12-02T09:00:00Z"}
        failing = green(sha("a"))
        failing[0] = dict(failing[0], conclusion="failure", html_url="https://x/run/1")
        api.checks[sha("a")] = failing
        api.behind = {sha("b"): 1}
        run(api)
        self.assertIn("disable PR1", api.calls)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)
        self.assertIn("comment #1", api.calls)
        self.assertIn("update #2 bbbb", api.calls)

    def test_a_dispatched_run_without_the_checks_takes_it_out(self):
        api = Fake([pr(1, sha("a"))])
        api.runs[("build-and-test.yml", sha("a"))] = [{"status": "completed", "event": "workflow_dispatch"}]
        run(api)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)

    def test_green_and_up_to_date_is_left_to_auto_merge(self):
        api = Fake([pr(1, sha("a")), pr(2, sha("b"))])
        api.label_at = {1: "2026-12-02T09:00:00Z"}
        api.checks[sha("a")] = green(sha("a"))
        api.behind = {sha("b"): 1}
        run(api)
        self.assertEqual([c for c in api.calls if not c.startswith("comment")], [], "one in flight: #2 waits")

    def test_an_unreviewed_head_is_taken_out(self):
        api = Fake([pr(1, sha("a"))])
        api.comments_[1] = [record(sha("9"))]  # reviewed at r, head is a plain new commit
        run(api)
        self.assertIn("disable PR1", api.calls)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)

    def test_a_fork_branch_is_taken_out(self):
        p = pr(1, sha("a"))
        p["head"]["repo"] = {"full_name": "someone/fork"}
        api = Fake([p])
        run(api)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)


class Review976(unittest.TestCase):
    """The review of #976: the line never stalls, refused pull requests are taken out, updates keep their checks."""

    def test_an_update_branch_failure_takes_it_out_and_the_next_one_moves(self):
        class Conflict(Fake):
            def update_branch(self, number, expected):
                self.calls.append(f"update #{number}")
                raise RuntimeError("gh api -X PUT: merge conflict between base and head (HTTP 422)")
        for _ in range(2):  # the reviewer's probe ran it three times and #2 was never reached
            api = Conflict([pr(1, sha("a"), mergeable=True), pr(2, sha("b"))])
            api.label_at = {1: "2026-12-02T09:00:00Z"}
            api.behind = {sha("a"): 1, sha("b"): 1}
            self.assertEqual(run(api), 0)
            self.assertIn(f"remove {mr.LABEL} #1", api.calls)
            self.assertIn("update #2", api.calls)

    def test_an_unknown_mergeable_waits_instead_of_updating(self):
        api = Fake([pr(1, sha("a"), mergeable=None), pr(2, sha("b"))])
        api.label_at = {1: "2026-12-02T09:00:00Z"}
        api.behind = {sha("a"): 1, sha("b"): 1}
        run(api)
        self.assertFalse([c for c in api.calls if c.startswith(("update", "remove"))], api.calls)

    def test_a_refused_pull_request_with_auto_merge_on_is_taken_out(self):
        for labels in ((mr.LABEL, "needs-owner"), (mr.LABEL, "blocked")):
            with self.subTest(labels=labels):
                api = Fake([pr(1, sha("a"), labels=labels)])
                run(api)
                self.assertIn("disable PR1", api.calls)
                self.assertIn(f"remove {mr.LABEL} #1", api.calls)

    def test_green_but_not_merged_for_30_minutes_is_taken_out_and_the_next_moves(self):
        api = Fake([pr(1, sha("a")), pr(2, sha("b"))])
        api.label_at = {1: "2026-12-02T09:00:00Z"}
        api.checks[sha("a")] = [dict(c, completed_at="2026-12-02T11:20:00Z") for c in green(sha("a"))]
        api.behind = {sha("b"): 1}
        run(api)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)
        self.assertIn("update #2 bbbb", api.calls)
        # Within the limit it waits.
        api = Fake([pr(1, sha("a")), pr(2, sha("b"))])
        api.label_at = {1: "2026-12-02T09:00:00Z"}
        api.checks[sha("a")] = [dict(c, completed_at="2026-12-02T11:45:00Z") for c in green(sha("a"))]
        api.behind = {sha("b"): 1}
        run(api)
        self.assertNotIn(f"remove {mr.LABEL} #1", api.calls)
        self.assertNotIn("update #2 bbbb", api.calls)

    def test_an_update_that_is_not_gits_own_merge_is_taken_out(self):
        for parents, bad in (([sha("a"), MAIN_OLD], {sha("e")}), ([sha("a"), MAIN_OLD, sha("b")], set())):
            with self.subTest(parents=len(parents)):
                api = Fake([pr(1, sha("a"))])
                api.behind = {sha("a"): 2}
                api.after_update = {1: sha("e")}
                api.parents = {sha("e"): parents}
                api.bad_trees = bad
                self.assertEqual(run(api), 0)
                self.assertIn(f"remove {mr.LABEL} #1", api.calls)

    def test_update_branch_sends_the_expected_head(self):
        # The real Api.update_branch (a mutation dropping expected_head_sha survived the review).
        sent = []
        api = mn.Api("o/r")
        api._gh = lambda *args, body=None: sent.append((args, body)) or ""
        api.update_branch(7, sha("a"))
        self.assertEqual(sent[0][0][:3], ("-X", "PUT", "repos/o/r/pulls/7/update-branch"))
        self.assertEqual(sent[0][1], {"expected_head_sha": sha("a")})


class CleanStatus(unittest.TestCase):
    """Review of #976, follow-up 1: green and up to date when labeled, so auto-merge couldn't be turned on."""

    def test_it_is_in_line_and_merged_now(self):
        api = Fake([pr(1, sha("a"), auto=False)])  # the enable record is there (merge-ready wrote it)
        api.checks[sha("a")] = green(sha("a"))
        self.assertEqual(run(api), 0)
        self.assertIn("merge PR1 aaaa", api.calls)
        self.assertNotIn(f"remove {mr.LABEL} #1", api.calls)

    def test_behind_it_is_updated_and_auto_merge_turned_on(self):
        api = Fake([pr(1, sha("a"), auto=False)])
        api.behind = {sha("a"): 2}
        api.after_update = {1: sha("e")}
        api.parents = {sha("e"): [sha("a"), MAIN_OLD]}
        run(api)
        self.assertIn("update #1 aaaa", api.calls)
        self.assertIn("enable PR1 eeee", api.calls)
        self.assertFalse([c for c in api.calls if c.startswith("merge ")])

    def test_no_merge_while_checks_are_running(self):
        # Review of #976: a survivor called merge_now on pending checks (and took the pull request out).
        api = Fake([pr(1, sha("a"), auto=False)])
        pending = green(sha("a"))
        pending[0] = dict(pending[0], status="in_progress", conclusion=None)
        api.checks[sha("a")] = pending
        run(api)
        self.assertFalse([c for c in api.calls if c.startswith(("merge ", "remove", "disable"))], api.calls)

    def test_auto_merge_off_without_a_record_is_not_in_line(self):
        # Review of #976: the record gate in line(). merge-ready hasn't processed it (or refused it): leave it alone,
        # don't merge it and don't pull its label.
        api = Fake([pr(1, sha("a"), auto=False)])
        api.comments_[1] = []
        api.checks[sha("a")] = green(sha("a"))
        run(api)
        self.assertEqual([c for c in api.calls if not c.startswith("comment")], [], api.calls)

    def test_a_failed_merge_takes_it_out(self):
        api = Fake([pr(1, sha("a"), auto=False)])
        api.checks[sha("a")] = green(sha("a"))
        api.merge_error = "Base branch was modified"
        run(api)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)


class GitFake(Fake):
    """Fake with a real git repository behind clean_update (gitmerge_fixture)."""

    def __init__(self, prs, repo, main):
        super().__init__(prs)
        self.git_repo, self.main = repo, main

    @property
    def history(self):
        return self.git_repo.history

    def main_sha(self):
        return self.main

    def compare(self, base, head):
        return {"ahead_by": self.behind.get(base, 0)} if head == self.main else {}

    def workflow_runs(self, workflow, s):
        if s == self.main:
            return [{"status": "completed", "event": "push"}]
        return self.runs.get((workflow, s), [])


class LabelSurvivesTheUpdate(unittest.TestCase):
    """#975, 2026-12-02: merge-next updated #951 and recorded the new head; merge-ready's synchronize run for that head
    then compared it with itself and took `merge-ready` off, and the line stalled. Now merge-ready checks the new head
    against the reviewed one before it, and the line keeps the pull request. Real git (gitmerge_fixture)."""

    def setUp(self):
        self.repo = gf.MergeRepo()
        self.addCleanup(self.repo.close)

    def synchronize(self, api, head):
        p = api.prs[1]
        ev = {"action": "synchronize", "label": None, "sender": {"login": "github-actions[bot]"},
              "pull_request": {**p, "head": {**p["head"], "sha": head}}}
        return mr.run_event(ev, api, GUARD, sleep=lambda s: None)

    def labels(self, api):
        return {lb["name"] for lb in api.prs[1]["labels"]}

    def test_an_update_only_merge_keeps_the_label_and_stays_in_line(self):
        r = self.repo
        new = r.merge(gf.honest)
        api = GitFake([pr(1, r.reviewed)], r, r.main)
        api.behind = {r.reviewed: 1}
        api.after_update = {1: new}
        self.assertEqual(run(api), 0)
        self.assertIn(f"enable PR1 {new[:4]}", api.calls)
        # The order seen live: merge-next's record of the new head is already there when merge-ready's run reads it.
        self.assertEqual(mr.enabled_head(api.comments(1), GUARD.owners), new)
        self.assertEqual(self.synchronize(api, new), 0)
        self.assertIn(mr.LABEL, self.labels(api))
        self.assertNotIn("disable PR1", api.calls)
        # The next merge-next run still has it in line, at the new head, and waits for its checks.
        api.calls.clear()
        api.checks = {new: [dict(c, status="in_progress") for c in green(new)]}
        self.assertEqual(run(api), 0)
        self.assertNotIn(f"remove {mr.LABEL} #1", api.calls)
        self.assertNotIn("disable PR1", api.calls)

    def test_an_update_with_an_extra_change_removes_the_label(self):
        r = self.repo
        new = r.merge(gf.extra_edit)
        api = GitFake([pr(1, r.reviewed)], r, r.main)
        api.behind = {r.reviewed: 1}
        api.after_update = {1: new}
        run(api)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)
        self.assertNotIn(mr.LABEL, self.labels(api))
        # And merge-ready's run for that head removes it too (it is not git's own merge).
        api = GitFake([pr(1, r.reviewed)], r, r.main)
        self.synchronize(api, new)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)

    def test_a_hand_resolved_conflict_removes_the_label(self):
        r = self.repo
        reviewed, main, head = r.hand_resolved()
        # The author merged main in by hand: merge-ready's synchronize run removes the label ...
        api = GitFake([pr(1, reviewed)], r, main)
        self.synchronize(api, head)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)
        self.assertIn("disable PR1", api.calls)
        # ... and merge-next, had that run been lost, takes it out as not the reviewed head.
        api = GitFake([pr(1, reviewed)], r, main)
        api.prs[1]["head"]["sha"] = head
        run(api)
        self.assertIn(f"remove {mr.LABEL} #1", api.calls)


class MainTip(unittest.TestCase):
    def test_an_untested_tip_gets_build_and_test_and_the_push_workflows(self):
        api = Fake([], tip_runs=False)
        run(api)
        for wf in mn.MAIN_WORKFLOWS:
            self.assertIn(f"dispatch {wf} main", api.calls)

    def test_a_fresh_tip_waits_for_its_push_runs(self):
        api = Fake([], tip_runs=False)
        api.commit_time = lambda s: "2026-12-02T11:58:00Z"
        run(api)
        self.assertFalse([c for c in api.calls if c.startswith("dispatch")])

    def test_a_tested_tip_is_left_alone(self):
        api = Fake([])
        run(api)
        self.assertEqual(api.calls, [])


class Workflow(unittest.TestCase):
    def setUp(self):
        self.text = (REPO / ".github/workflows/merge-next.yml").read_text(encoding="utf-8")

    def test_triggers_concurrency_and_checkout(self):
        for needle in ("push:\n    branches: [main]", 'cron: "*/15 * * * *"', "workflow_dispatch:",
                       "workflows: [build-and-test, merge-ready]", "group: merge-next", "cancel-in-progress: false",
                       "ref: ${{ github.event.repository.default_branch }}", "persist-credentials: false",
                       "actions: write", "python3 tools/ci/merge_next.py"):
            self.assertIn(needle, self.text)
        for bad in ("github.event.pull_request.head", "github.head_ref", "refs/pull/"):
            self.assertNotIn(bad, self.text)

    def test_the_merger_is_on_the_guard_list(self):
        for path in ("tools/ci/merge_next.py", ".github/workflows/merge-next.yml"):
            self.assertTrue(mr.guard_hits(GUARD, [{"filename": path, "patch": "@@ -1 +1 @@\n+x"}]), path)

    def test_build_and_test_takes_the_dispatch_input(self):
        text = (REPO / ".github/workflows/build-and-test.yml").read_text(encoding="utf-8")
        self.assertIn("candidate_install:", text)
        self.assertIn("inputs.candidate_install != false", text)


if __name__ == "__main__":
    unittest.main()
