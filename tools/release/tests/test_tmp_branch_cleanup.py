"""Issue #964: the tmp/ branch cleanup deletes only old tmp/ branches, keeps the rest, and the dry run changes nothing."""
import subprocess
import sys
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import tmp_branch_cleanup as tc  # noqa: E402

NOW = datetime(2026, 12, 1, 23, 0, tzinfo=timezone.utc)
DAY = timedelta(hours=24)


def br(name, hours, protected=False):
    return tc.TmpBranch(name, (name.replace("/", "-") + "0" * 40)[:40], NOW - timedelta(hours=hours), protected)


class Decide(unittest.TestCase):
    def verdicts(self, branches, open_heads=()):
        return {v.name: v for v in tc.decide(branches, set(open_heads), NOW, DAY)}

    def test_an_old_tmp_branch_is_deleted(self):
        self.assertTrue(self.verdicts([br("tmp/937-noguard", 30)])["tmp/937-noguard"].delete)

    def test_a_tmp_branch_a_day_old_or_younger_is_kept(self):
        v = self.verdicts([br("tmp/961-accept", 2), br("tmp/edge", 24)])
        self.assertFalse(v["tmp/961-accept"].delete)
        self.assertFalse(v["tmp/edge"].delete)

    def test_only_tmp_branches_are_ever_judged(self):
        v = self.verdicts([br("main", 900), br("ci/848-edition-safeguards", 900), br("feature/tmp/x", 900),
                           br("tmpfoo", 900), br("release/1.2", 900)])
        self.assertEqual(v, {})

    def test_an_open_pull_request_keeps_its_tmp_branch(self):
        v = self.verdicts([br("tmp/in-review", 100)], open_heads=["tmp/in-review"])
        self.assertFalse(v["tmp/in-review"].delete)
        self.assertIn("open pull request", v["tmp/in-review"].why)

    def test_a_protected_tmp_branch_is_kept(self):
        self.assertFalse(self.verdicts([br("tmp/guarded", 100, protected=True)])["tmp/guarded"].delete)


class Apply(unittest.TestCase):
    def test_apply_deletes_only_the_judged_branches_and_pins_their_sha(self):
        verdicts = tc.decide([br("tmp/old", 48), br("tmp/new", 1)], set(), NOW, DAY)
        calls = []

        def run(cmd, **kw):
            calls.append(cmd)
            return subprocess.CompletedProcess(cmd, 0, "", "")

        self.assertEqual(tc.apply(verdicts, "origin", run=run), 0)
        self.assertEqual(len(calls), 1)
        old = next(v for v in verdicts if v.name == "tmp/old")
        self.assertIn(f"--force-with-lease=refs/heads/tmp/old:{old.sha}", calls[0])
        self.assertIn(":refs/heads/tmp/old", calls[0])
        self.assertEqual(old.result, "deleted")

    def test_a_refused_delete_is_counted_and_reported(self):
        verdicts = tc.decide([br("tmp/old", 48)], set(), NOW, DAY)
        run = lambda cmd, **kw: subprocess.CompletedProcess(cmd, 1, "", "! [rejected] stale info\n")  # noqa: E731
        self.assertEqual(tc.apply(verdicts, "origin", run=run), 1)
        self.assertEqual(verdicts[0].result, "failed: ! [rejected] stale info")

    def test_the_summary_of_a_dry_run_says_nothing_changed(self):
        text = tc.summary(tc.decide([br("tmp/old", 48)], set(), NOW, DAY), applying=False)
        self.assertIn("dry run: nothing was changed", text)
        self.assertIn("| delete |", text)


class Arguments(unittest.TestCase):
    def test_an_age_under_an_hour_is_refused_before_anything_is_read(self):
        from unittest import mock
        with mock.patch.dict("os.environ", {"GITHUB_TOKEN": "dummy"}), \
             mock.patch.object(tc, "collect", side_effect=AssertionError("collected")) as collect:
            self.assertEqual(tc.main(["--min-age-hours", "0.5", "--repo", "a/b"]), 2)
            collect.assert_not_called()
            # one hour is allowed: the run goes on to collect (stubbed empty), so the refusal above is the age check
            collect.side_effect = None
            collect.return_value = ([], set())
            self.assertEqual(tc.main(["--min-age-hours", "1", "--repo", "a/b"]), 0)


class Running(unittest.TestCase):
    def test_a_branch_with_a_queued_or_running_workflow_is_kept_whatever_else_runs(self):
        asked = []

        def get(path, token):
            asked.append(path)
            if "targeted-tests.yml" in path:
                return {"total_count": 0, "workflow_runs": []}
            busy = "branch=tmp%2F971-pin" in path and "status=in_progress" in path
            return {"total_count": 1 if busy else 0, "workflow_runs": []}

        verdicts = tc.decide([br("tmp/971-pin", 48), br("tmp/old", 48), br("tmp/new", 1)], set(), NOW, DAY)
        tc.keep_running(verdicts, "a/b", "t", get)
        v = {x.name: x for x in verdicts}
        self.assertFalse(v["tmp/971-pin"].delete)
        self.assertIn("queued or running", v["tmp/971-pin"].why)
        self.assertTrue(v["tmp/old"].delete)
        self.assertFalse(any("tmp%2Fnew" in p for p in asked))  # only branches about to go are asked about

    def test_a_targeted_tests_run_dispatched_on_main_keeps_its_tmp_branch(self):
        def get(path, token):
            if "targeted-tests.yml" in path and "status=in_progress" in path:
                return {"total_count": 1, "workflow_runs": [
                    {"head_branch": "main", "display_title": "targeted-tests [f604-x] tmp/604-bgtopic :: FullyQualifiedName~UT_X"}]}
            return {"total_count": 0, "workflow_runs": []}

        verdicts = tc.decide([br("tmp/604-bgtopic", 48), br("tmp/604-bg", 48)], set(), NOW, DAY)
        tc.keep_running(verdicts, "a/b", "t", get)
        v = {x.name: x for x in verdicts}
        self.assertFalse(v["tmp/604-bgtopic"].delete)
        self.assertIn("targeted-tests", v["tmp/604-bgtopic"].why)
        self.assertTrue(v["tmp/604-bg"].delete)  # a prefix of a tested branch is not protected by it

    def test_more_targeted_runs_than_read_fails_closed(self):
        def get(path, token):
            if "targeted-tests.yml" in path:
                return {"total_count": 150, "workflow_runs": [{"display_title": "x"}] * 100 if path.endswith("&page=1") else []}
            return {"total_count": 0, "workflow_runs": []}

        with self.assertRaises(RuntimeError):
            tc.keep_running(tc.decide([br("tmp/old", 48)], set(), NOW, DAY), "a/b", "t", get)

    def test_main_checks_running_work_before_deleting(self):
        from unittest import mock
        with mock.patch.dict("os.environ", {"GITHUB_TOKEN": "dummy"}), \
             mock.patch.object(tc, "collect", return_value=([br("tmp/old", 48)], set())), \
             mock.patch.object(tc, "keep_running") as kr, mock.patch.object(tc, "apply", return_value=0):
            tc.main(["--repo", "a/b", "--apply"])
            kr.assert_called_once()

    def test_an_odd_api_answer_fails_closed(self):
        verdicts = tc.decide([br("tmp/old", 48)], set(), NOW, DAY)
        with self.assertRaises(KeyError):
            tc.keep_running(verdicts, "a/b", "t", lambda p, t: {"message": "rate limited"})

    def test_a_bare_tmp_name_is_never_judged(self):
        self.assertEqual(tc.decide([br("tmp", 900)], set(), NOW, DAY), [])


if __name__ == "__main__":
    unittest.main()
