"""Tests for tools/ci/merge_ready.py, the merge-ready label's decisions (issue #969).

    python3 -m unittest discover -s source/tools/tests -p test_merge_ready.py -v

Each refusal, the owner override and who may add it, the new-commit and unlabel paths, the guard list against the real
repository (every glob names a file that exists), and the workflow's safety (pull_request_target, main's checkout only).
"""
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(REPO / "tools" / "ci"))

import merge_ready as mr  # noqa: E402

GUARD = mr.load_guard()
OWNER = GUARD.owners[0]


def pr(labels=(), draft=False, base="main", state="open", auto=False, files=3):
    return {"number": 7, "node_id": "PR_x", "state": state, "draft": draft, "base": {"ref": base},
            "head": {"sha": "abcdef0123456789"}, "labels": [{"name": n} for n in labels],
            "auto_merge": {"merge_method": "merge"} if auto else None, "changed_files": files}


def f(name, patch="@@ -1 +1 @@\n-a\n+b", prev=None):
    out = {"filename": name, "status": "modified", "patch": patch}
    if prev:
        out["previous_filename"] = prev
    return out


CODE = [f("source/server/GameServer/bots/autonomous/AutonomousBotBrain.cs"), f("docs/CI.md")]


def decide(action, p, label=None, sender="reviewer", files=CODE, owner_override=False):
    return mr.decide(action, p, label, sender, GUARD, files, owner_override)


class Decisions(unittest.TestCase):
    def test_merge_ready_on_a_clean_pull_request_enables_auto_merge(self):
        plan = decide("labeled", pr([mr.LABEL]), mr.LABEL)
        self.assertTrue(plan.enable)
        self.assertFalse(plan.disable)
        self.assertEqual(plan.remove_labels, [])

    def test_needs_owner_and_blocked_refuse(self):
        for stop in mr.HARD_STOPS:
            with self.subTest(stop=stop):
                plan = decide("labeled", pr([mr.LABEL, stop]), mr.LABEL)
                self.assertFalse(plan.enable)
                self.assertTrue(plan.disable)
                self.assertIn(mr.LABEL, plan.remove_labels)
                self.assertIn(f"`{stop}`", plan.comment)

    def test_a_hard_stop_added_later_takes_it_out(self):
        plan = decide("labeled", pr([mr.LABEL, "needs-owner"], auto=True), "needs-owner")
        self.assertTrue(plan.disable)
        self.assertIn(mr.LABEL, plan.remove_labels)

    def test_the_owner_override_never_overrides_needs_owner(self):
        plan = decide("labeled", pr([mr.LABEL, mr.OVERRIDE, "needs-owner"]), mr.OVERRIDE, sender=OWNER,
                      owner_override=True)
        self.assertFalse(plan.enable)
        self.assertIn(mr.LABEL, plan.remove_labels)

    def test_draft_other_base_and_closed_refuse(self):
        for p, word in ((pr([mr.LABEL], draft=True), "draft"), (pr([mr.LABEL], base="integration/1.2"), "targets"),
                        (pr([mr.LABEL], state="closed"), "not open")):
            with self.subTest(word=word):
                plan = decide("labeled", p, mr.LABEL)
                self.assertFalse(plan.enable)
                self.assertIn(word, plan.comment)

    def test_a_guarded_path_refuses_and_names_it(self):
        files = CODE + [f("source/tools/DAoCLivingServer.Launcher/Updates/ReleaseFeed.cs")]
        plan = decide("labeled", pr([mr.LABEL]), mr.LABEL, files=files)
        self.assertFalse(plan.enable)
        self.assertIn(mr.LABEL, plan.remove_labels)
        self.assertIn("ReleaseFeed.cs", plan.comment)
        self.assertIn(mr.OVERRIDE, plan.comment)

    def test_a_rename_out_of_a_guarded_path_is_guarded(self):
        files = [f("docs/old/RAID-SIZES.md", prev="docs/RAID-SIZES.md")]
        self.assertFalse(decide("labeled", pr([mr.LABEL]), mr.LABEL, files=files).enable)

    def test_the_owners_override_clears_the_path_guard(self):
        files = [f(".github/workflows/update-contract.yml")]
        plan = decide("labeled", pr([mr.LABEL, mr.OVERRIDE]), mr.LABEL, files=files, owner_override=True)
        self.assertTrue(plan.enable)
        self.assertIn("update-contract.yml", plan.comment)

    def test_the_override_from_anyone_else_is_removed_and_does_not_count(self):
        files = [f(".github/workflows/update-contract.yml")]
        plan = decide("labeled", pr([mr.LABEL, mr.OVERRIDE]), mr.OVERRIDE, sender="someone-else", files=files,
                      owner_override=False)
        self.assertFalse(plan.enable)
        self.assertIn(mr.OVERRIDE, plan.remove_labels)
        self.assertIn(mr.LABEL, plan.remove_labels)
        # And one left over from earlier (its last labeled event not by the owner) is removed too.
        plan = decide("labeled", pr([mr.LABEL, mr.OVERRIDE]), mr.LABEL, files=files, owner_override=False)
        self.assertFalse(plan.enable)
        self.assertIn(mr.OVERRIDE, plan.remove_labels)

    def test_the_override_alone_enables_nothing(self):
        plan = decide("labeled", pr([mr.OVERRIDE]), mr.OVERRIDE, sender=OWNER, owner_override=True)
        self.assertFalse(plan.enable)
        self.assertFalse(plan.disable)

    def test_an_incomplete_file_list_refuses(self):
        plan = decide("labeled", pr([mr.LABEL]), mr.LABEL, files=None)
        self.assertFalse(plan.enable)
        self.assertIn("whole file list", plan.comment)

    def test_a_new_commit_disables_and_removes_both_labels(self):
        plan = decide("synchronize", pr([mr.LABEL, mr.OVERRIDE], auto=True))
        self.assertTrue(plan.disable)
        self.assertFalse(plan.enable)
        self.assertEqual(sorted(plan.remove_labels), sorted([mr.LABEL, mr.OVERRIDE]))
        self.assertIn("abcdef012345", plan.comment)

    def test_a_new_commit_without_the_label_but_with_auto_merge_still_disables(self):
        plan = decide("synchronize", pr([], auto=True))
        self.assertTrue(plan.disable)
        plan = decide("synchronize", pr([]))
        self.assertFalse(plan.disable)
        self.assertIsNone(plan.comment)

    def test_removing_the_label_disables(self):
        plan = decide("unlabeled", pr([], auto=True), mr.LABEL)
        self.assertTrue(plan.disable)
        self.assertFalse(plan.enable)

    def test_removing_the_override_re_checks_the_guard(self):
        files = [f("tools/bot-voices/say_gate_ratchet.json")]
        plan = decide("unlabeled", pr([mr.LABEL], auto=True), mr.OVERRIDE, files=files)
        self.assertFalse(plan.enable)
        self.assertTrue(plan.disable)
        self.assertIn(mr.LABEL, plan.remove_labels)

    def test_converting_to_a_draft_disables(self):
        plan = decide("converted_to_draft", pr([mr.LABEL], draft=True, auto=True))
        self.assertTrue(plan.disable)
        self.assertIn(mr.LABEL, plan.remove_labels)

    def test_override_added_by_owner_reads_the_latest_labeled_event(self):
        ev = lambda who: {"event": "labeled", "label": {"name": mr.OVERRIDE}, "actor": {"login": who}}  # noqa: E731
        self.assertTrue(mr.override_added_by_owner([ev("x"), ev(OWNER)], GUARD.owners))
        self.assertFalse(mr.override_added_by_owner([ev(OWNER), ev("x")], GUARD.owners))
        self.assertFalse(mr.override_added_by_owner([], GUARD.owners))


class GuardList(unittest.TestCase):
    def test_every_group_the_owner_asked_for_is_covered(self):
        groups = {r.group for r in GUARD.paths + GUARD.content}
        self.assertTrue({"update contract", "raid sizes", "ratchets", "merge machinery"} <= groups, groups)

    def test_every_glob_names_a_tracked_file(self):
        tracked = subprocess.run(["git", "ls-files", "--cached", "--others", "--exclude-standard"], cwd=REPO, capture_output=True, text=True, check=True).stdout.split()
        for rule in GUARD.paths + GUARD.content:
            with self.subTest(glob=rule.glob):
                self.assertTrue(any(rule.path_re.match(t) for t in tracked), f"{rule.glob} matches no tracked file")

    def test_the_guard_covers_itself_and_the_workflow(self):
        for path in (".github/merge-ready-guard.json", ".github/workflows/merge-ready.yml", "tools/ci/merge_ready.py"):
            self.assertTrue(mr.guard_hits(GUARD, [f(path)]), path)

    def test_the_frozen_update_contract_paths_are_guarded(self):
        for path in ("source/tools/DAoCLivingServer.Launcher/Updates/apply-update.ps1",
                     "source/tools/DAoCLivingServer.Launcher/Updates/ReleaseFeed.cs",
                     "tools/fork-build/INSTALL.cmd", "tools/fork-build/install-server-build.ps1",
                     "tools/installer/src/Model.cs", "Get-OfflineDAoC.ps1", ".github/workflows/update-contract.yml",
                     "tools/release/publish_release.py"):
            self.assertTrue(mr.guard_hits(GUARD, [f(path)]), path)

    def test_ratchets_are_guarded(self):
        for path in ("tools/bot-voices/say_gate_ratchet.json", "tools/bot-voices/eval/bench_ratchet.json",
                     "tools/bot-voices/eval/evening_ratchet.json", "tools/lore/repetition_caps.json"):
            self.assertTrue(mr.guard_hits(GUARD, [f(path)]), path)

    def test_a_raid_definition_line_is_guarded_but_other_raid_code_is_not(self):
        raid = "source/server/GameServer/bots/autonomous/AutonomousRealmRaid.cs"
        size = ('@@ -64 +64 @@\n-            new("dungeon-albion-krondon", "Krondon", eRealm.Albion, 61, "Orylle", 64,'
                '\n+            new("dungeon-albion-krondon", "Krondon", eRealm.Albion, 61, "Orylle", 72,')
        self.assertTrue(mr.guard_hits(GUARD, [f(raid, size)]))
        other = "@@ -900 +900 @@\n-            var leader = Pick(realm);\n+            var leader = PickLeader(realm);"
        self.assertFalse(mr.guard_hits(GUARD, [f(raid, other)]))
        self.assertTrue(mr.guard_hits(GUARD, [f("source/server/GameServer/bots/autonomous/Foo.cs",
                                                "@@ -1 +1 @@\n+ int n = d.SuggestedBots * 2;")]))
        catalog = '@@ -579 +579 @@\n-   "suggestedBots": 64,\n+   "suggestedBots": 72,'
        self.assertTrue(mr.guard_hits(GUARD, [f("docs/encounters/epic-encounters.json", catalog)]))
        self.assertTrue(mr.guard_hits(GUARD, [f("source/server/GameServer/bots/autonomous/RaidPeriodSizes.cs")]))

    def test_a_content_guarded_file_without_a_patch_is_guarded_whole(self):
        self.assertTrue(mr.guard_hits(GUARD, [f("source/server/GameServer/bots/autonomous/AutonomousRealmRaid.cs",
                                                patch=None)]))

    def test_excluding_a_test_from_ci_is_guarded_but_taking_one_back_is_not(self):
        path = ".github/ci-excluded-tests.txt"
        self.assertTrue(mr.guard_hits(GUARD, [f(path, "@@ -1 +1,2 @@\n+UT_Foo  # why (#1)")]))
        self.assertFalse(mr.guard_hits(GUARD, [f(path, "@@ -1,2 +1 @@\n-UT_Foo  # why (#1)")]))

    def test_gate_lines_of_build_and_test_are_guarded_and_comments_are_not(self):
        path = ".github/workflows/build-and-test.yml"
        for line in ("+  merge_group:", "+          python source/tools/ci_test_results.py trx x --min-executed 10",
                     "+    continue-on-error: true", "+  launcher-tests:", "+        if: github.event_name == 'push'",
                     "+          python x.py || true", "-  server:"):
            with self.subTest(line=line):
                self.assertTrue(mr.guard_hits(GUARD, [f(path, "@@ -1 +1 @@\n" + line)]))
        for line in ("+          # a comment about the bench", "+          classes=\"UT_A UT_B\""):
            with self.subTest(line=line):
                self.assertFalse(mr.guard_hits(GUARD, [f(path, "@@ -1 +1 @@\n" + line)]))

    def test_ordinary_code_and_docs_are_not_guarded(self):
        self.assertFalse(mr.guard_hits(GUARD, CODE))

    def test_a_broken_guard_file_is_refused(self):
        with tempfile.TemporaryDirectory() as tmp:
            for data in ({"owners": [], "paths": [{"glob": "a", "why": "b", "group": "c"}]},
                         {"owners": ["x"], "paths": []},
                         {"owners": ["x"], "paths": [{"glob": "a", "why": "b", "group": "c"}],
                          "content": [{"glob": "a", "why": "b", "group": "c", "regex": "x", "lines": "both"}]}):
                p = Path(tmp) / "g.json"
                p.write_text(json.dumps(data), encoding="utf-8")
                with self.subTest(data=data), self.assertRaises(ValueError):
                    mr.load_guard(p)

    def test_glob_semantics(self):
        self.assertTrue(mr.glob_regex("a/**").match("a/b/c.cs"))
        self.assertTrue(mr.glob_regex("a/**/*.cs").match("a/x.cs"))
        self.assertTrue(mr.glob_regex("a/**/*.cs").match("a/b/c/x.cs"))
        self.assertFalse(mr.glob_regex("a/*.cs").match("a/b/x.cs"))
        self.assertFalse(mr.glob_regex("Get-OfflineDAoC.ps1").match("x/Get-OfflineDAoC.ps1"))


class FakeGitHub(mr.GitHub):
    def __init__(self, files, events=(), state=None, enable_error=None):
        super().__init__("o/r")
        self._files, self._events = files, list(events)
        self._state = state or {"isMergeQueueEnabled": True, "isInMergeQueue": False, "autoMergeRequest": None,
                                "mergeQueueEntry": None}
        self.enable_error = enable_error
        self.calls = []

    def files(self, number, expected):
        return self._files if len(self._files) >= expected else None

    def events(self, number):
        return self._events

    def graphql(self, query, **variables):
        name = query.split("{", 2)[1].split("(")[0].strip()
        self.calls.append(name)
        if name == "node":
            return {"node": self._state}
        if name == "enablePullRequestAutoMerge" and self.enable_error:
            raise RuntimeError(self.enable_error)
        return {}

    def remove_label(self, number, name):
        self.calls.append(f"remove {name}")

    def comment(self, number, text):
        self.calls.append("comment")


class RunEvent(unittest.TestCase):
    def event(self, action, p, label=None, sender="reviewer"):
        return {"action": action, "pull_request": p, "label": {"name": label} if label else None,
                "sender": {"login": sender}, "repository": {"full_name": "o/r"}}

    def test_enable_with_the_queue_uses_the_queues_method(self):
        gh = FakeGitHub(CODE)
        self.assertEqual(mr.run_event(self.event("labeled", pr([mr.LABEL], files=2), mr.LABEL), gh, GUARD), 0)
        self.assertIn("enablePullRequestAutoMerge", gh.calls)

    def test_checks_already_green_go_straight_into_the_queue(self):
        gh = FakeGitHub(CODE, enable_error="Pull request is in clean status")
        mr.run_event(self.event("labeled", pr([mr.LABEL], files=2), mr.LABEL), gh, GUARD)
        self.assertIn("enqueuePullRequest", gh.calls)

    def test_disable_leaves_the_queue_and_turns_auto_merge_off(self):
        gh = FakeGitHub(CODE, state={"isMergeQueueEnabled": True, "isInMergeQueue": True,
                                     "autoMergeRequest": {"enabledAt": "x"}, "mergeQueueEntry": {"id": "Q"}})
        mr.run_event(self.event("synchronize", pr([mr.LABEL], auto=True, files=2)), gh, GUARD)
        self.assertIn("dequeuePullRequest", gh.calls)
        self.assertIn("disablePullRequestAutoMerge", gh.calls)
        self.assertIn(f"remove {mr.LABEL}", gh.calls)

    def test_an_enable_failure_comments_and_fails_the_run(self):
        gh = FakeGitHub(CODE, enable_error="Auto merge is not allowed for this repository")
        self.assertEqual(mr.run_event(self.event("labeled", pr([mr.LABEL], files=2), mr.LABEL), gh, GUARD), 1)
        self.assertIn("comment", gh.calls)

    def test_the_owner_override_is_read_from_the_label_events(self):
        files = [f(".github/workflows/update-contract.yml")]
        ev = [{"event": "labeled", "label": {"name": mr.OVERRIDE}, "actor": {"login": OWNER}}]
        gh = FakeGitHub(files, ev)
        mr.run_event(self.event("labeled", pr([mr.LABEL, mr.OVERRIDE], files=1), mr.LABEL), gh, GUARD)
        self.assertIn("enablePullRequestAutoMerge", gh.calls)
        gh = FakeGitHub(files, [{"event": "labeled", "label": {"name": mr.OVERRIDE}, "actor": {"login": "x"}}])
        mr.run_event(self.event("labeled", pr([mr.LABEL, mr.OVERRIDE], files=1), mr.LABEL), gh, GUARD)
        self.assertNotIn("enablePullRequestAutoMerge", gh.calls)


class Workflow(unittest.TestCase):
    def setUp(self):
        self.text = (REPO / ".github" / "workflows" / "merge-ready.yml").read_text(encoding="utf-8")

    def test_it_runs_on_pull_request_target_and_never_checks_out_the_pull_request(self):
        self.assertIn("pull_request_target:", self.text)
        self.assertIn("ref: ${{ github.event.repository.default_branch }}", self.text)
        self.assertIn("persist-credentials: false", self.text)
        for bad in ("github.event.pull_request.head.sha", "github.event.pull_request.head.ref", "github.head_ref",
                    "refs/pull/"):
            self.assertNotIn(bad, self.text)

    def test_it_listens_for_every_event_the_decisions_handle(self):
        for t in ("labeled", "unlabeled", "synchronize", "converted_to_draft"):
            self.assertIn(t, self.text)

    def test_the_guard_file_parses_from_the_command_line(self):
        run = subprocess.run([sys.executable, str(REPO / "tools" / "ci" / "merge_ready.py"), "--check-guard"],
                             capture_output=True, text=True)
        self.assertEqual(run.returncode, 0, run.stderr)


if __name__ == "__main__":
    unittest.main()
