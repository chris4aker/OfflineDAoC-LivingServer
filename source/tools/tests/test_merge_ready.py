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
sys.path.insert(0, str(Path(__file__).resolve().parent))  # gitmerge_fixture, also when run by path (review of #976)

import merge_ready as mr  # noqa: E402
import gitmerge_fixture as gf  # noqa: E402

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


def decide(action, p, label=None, files=CODE, owner_override=False, moved=None):
    return mr.decide(action, p, label, GUARD, files, owner_override, moved)


HEAD = "abcdef0123456789"
NEW_HEAD = "1234567890abcdef1234567890abcdef12345678"


def label_event(name, who=None, app=None, at="2026-12-01T10:00:00Z", kind="labeled"):
    return {"event": kind, "label": {"name": name}, "actor": {"login": who or OWNER},
            "performed_via_github_app": {"slug": app} if app else None, "created_at": at}


def unlabel_event(name, at="2026-12-01T11:00:00Z", who="github-actions[bot]"):
    return label_event(name, who, at=at, kind="unlabeled")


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
        plan = decide("labeled", pr([mr.LABEL, mr.OVERRIDE, "needs-owner"]), mr.OVERRIDE, owner_override=True)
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

    def test_an_override_not_added_by_the_owner_by_hand_is_removed_and_does_not_count(self):
        files = [f(".github/workflows/update-contract.yml")]
        for action, label in (("labeled", mr.OVERRIDE), ("labeled", mr.LABEL)):
            with self.subTest(action=action, label=label):
                plan = decide(action, pr([mr.LABEL, mr.OVERRIDE]), label, files=files, owner_override=False)
                self.assertFalse(plan.enable)
                self.assertIn(mr.OVERRIDE, plan.remove_labels)
                self.assertIn(mr.LABEL, plan.remove_labels)
                self.assertIn("not through an app", plan.comment)

    def test_the_override_alone_enables_nothing(self):
        plan = decide("labeled", pr([mr.OVERRIDE]), mr.OVERRIDE, owner_override=True)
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

    def test_a_new_commit_always_disables_even_when_the_payload_shows_nothing_on(self):
        plan = decide("synchronize", pr([], auto=True))
        self.assertTrue(plan.disable)
        self.assertIsNotNone(plan.comment)
        # The payload's auto_merge can be stale (enabled after the push): disable anyway, quietly.
        plan = decide("synchronize", pr([]))
        self.assertTrue(plan.disable)
        self.assertIsNone(plan.comment)

    def test_a_moved_head_disables_and_removes_the_labels_instead_of_enabling(self):
        plan = decide("labeled", pr([mr.LABEL, mr.OVERRIDE], auto=True), mr.LABEL, owner_override=True,
                      moved="The head is now `123456789012`")
        self.assertFalse(plan.enable)
        self.assertTrue(plan.disable)
        self.assertEqual(sorted(plan.remove_labels), sorted([mr.LABEL, mr.OVERRIDE]))
        self.assertIn("reviewing the current head", plan.comment)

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

    def test_override_added_by_owner_reads_the_event_that_put_the_label_on(self):
        self.assertTrue(mr.override_added_by_owner([label_event(mr.OVERRIDE, "x"), label_event(mr.OVERRIDE)], GUARD.owners))
        self.assertFalse(mr.override_added_by_owner([label_event(mr.OVERRIDE), label_event(mr.OVERRIDE, "x")], GUARD.owners))
        # Nothing listed: unknown (read again, then fail closed), never the owner's.
        self.assertIsNone(mr.override_added_by_owner([], GUARD.owners))
        self.assertIsNone(mr.override_added_by_owner([label_event(mr.LABEL)], GUARD.owners))

    def test_an_owner_event_before_the_last_removal_never_counts(self):
        # Re-review of #971: owner labeled, a synchronize run unlabeled it, an agent relabels, and the agent's labeled
        # event isn't listed yet. The old owner event must not stand in for it.
        events = [label_event(mr.OVERRIDE, at="2026-12-01T10:00:00Z"), unlabel_event(mr.OVERRIDE, at="2026-12-01T11:00:00Z")]
        self.assertIsNone(mr.override_added_by_owner(events, GUARD.owners))
        events.append(label_event(mr.OVERRIDE, OWNER, app="claude", at="2026-12-01T12:00:00Z"))
        self.assertFalse(mr.override_added_by_owner(events, GUARD.owners))
        # The owner adding it again by hand after the removal counts.
        events.append(unlabel_event(mr.OVERRIDE, at="2026-12-01T12:01:00Z"))
        events.append(label_event(mr.OVERRIDE, at="2026-12-01T13:00:00Z"))
        self.assertTrue(mr.override_added_by_owner(events, GUARD.owners))

    def test_a_recorded_clearing_outranks_a_lagging_unlabeled_event(self):
        # Even if the unlabeled event lags too, the workflow's clearing comment is newer than the old owner event.
        events = [label_event(mr.OVERRIDE, at="2026-12-01T10:00:00Z")]
        self.assertIsNone(mr.override_added_by_owner(events, GUARD.owners, cleared_at="2026-12-01T11:00:00Z"))
        self.assertTrue(mr.override_added_by_owner([label_event(mr.OVERRIDE, at="2026-12-01T12:00:00Z")], GUARD.owners,
                                                   cleared_at="2026-12-01T11:00:00Z"))
        anyone = {"user": {"login": "x"}, "body": f"x {mr.CLEARED_MARKER}", "created_at": "2026-12-01T11:00:00Z"}
        older = {"user": {"login": "y"}, "body": mr.CLEARED_MARKER, "created_at": "2026-12-01T09:00:00Z"}
        self.assertEqual(mr.last_cleared([anyone, older]), "2026-12-01T11:00:00Z")
        self.assertIsNone(mr.last_cleared([{"body": "nothing"}]))

    def test_an_override_added_through_an_app_by_the_owners_login_does_not_count(self):
        # Review of #971: every agent session authenticates as the owner's login; its events carry the app.
        self.assertFalse(mr.override_added_by_owner([label_event(mr.OVERRIDE, OWNER, app="claude")], GUARD.owners))
        self.assertFalse(mr.override_added_by_owner([label_event(mr.OVERRIDE), label_event(mr.OVERRIDE, OWNER, "claude")],
                                                    GUARD.owners))
        self.assertTrue(mr.override_added_by_owner([label_event(mr.OVERRIDE, OWNER, "claude"), label_event(mr.OVERRIDE)],
                                                   GUARD.owners))

    def test_head_moved(self):
        st = lambda head, auto=False: {"headRefOid": head, "autoMergeRequest": {"x": 1} if auto else None,  # noqa: E731
                                       "isInMergeQueue": False}
        full = HEAD + "0" * 24
        self.assertIsNone(mr.head_moved(full, st(full), None))
        self.assertIn("newer than this event", mr.head_moved(full, st(NEW_HEAD), None))
        self.assertIsNone(mr.head_moved(full, st(full, auto=True), full))
        self.assertIn("was turned on for", mr.head_moved(full, st(full, auto=True), NEW_HEAD))
        self.assertIn("no merge-ready enable comment", mr.head_moved(full, st(full, auto=True), None))

    def test_enabled_head_trusts_only_the_workflows_comments(self):
        body = f"<!-- merge-ready (#969) enabled-head={NEW_HEAD} -->\nx"
        bot = {"user": {"login": mr.BOT_LOGIN}, "performed_via_github_app": None, "body": body}
        agent = {"user": {"login": OWNER}, "performed_via_github_app": {"slug": "claude"}, "body": body}
        owner_token = {"user": {"login": OWNER}, "performed_via_github_app": None, "body": body}
        stranger = {"user": {"login": "x"}, "performed_via_github_app": None, "body": body}
        self.assertEqual(mr.enabled_head([bot], GUARD.owners), NEW_HEAD)
        self.assertEqual(mr.enabled_head([owner_token], GUARD.owners), NEW_HEAD)
        self.assertIsNone(mr.enabled_head([agent, stranger], GUARD.owners))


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

    def test_every_workflow_is_guarded_whole(self):
        # Review of #971: a run: edit or the package step (BUILD-INFO.txt, contract item 6) slipped past line rules.
        for path in (".github/workflows/build-and-test.yml", ".github/workflows/generated-files.yml",
                     ".github/workflows/a-new-one.yml", ".github/workflows/determinism-nightly.yml"):
            with self.subTest(path=path):
                self.assertTrue(mr.guard_hits(GUARD, [f(path, "@@ -1 +1 @@\n+          # just a comment")]))

    def test_the_other_update_contract_inputs_are_guarded(self):
        for path in ("source/server/GameServer/gameutils/ForkBuildInfo.cs", "tools/installer/src/LivingServerSetup.csproj",
                     "source/tools/DAoCLivingServer.Launcher/DAoCLivingServer.Launcher.csproj", "tools/installer/build.py",
                     "tools/release/brand-allowlist.json",
                     "source/server/GameServer/bots/autonomous/RealmRaidRecruitmentPolicy.cs"):
            with self.subTest(path=path):
                self.assertTrue(mr.guard_hits(GUARD, [f(path)]))

    def test_any_raid_definition_shape_is_guarded_wherever_it_is(self):
        typed = '@@ -1 +1 @@\n+            new RaidDungeon("dungeon-x", "X", eRealm.Albion, 1, "Boss", 200,'
        other_prefix = '@@ -1 +1 @@\n+            new("keep-raid-x", "X", eRealm.Midgard, 1, "Boss", 64,'
        multiline = '@@ -1 +1 @@\n+            new OpenWorldRaid("strange-id", "Name",'
        new_file = "source/server/GameServer/bots/autonomous/RealmRaidSeaside.cs"
        for path, patch in ((new_file, typed), (new_file, other_prefix),
                            ("source/server/GameServer/bots/autonomous/RealmRaidOpenWorld.cs", multiline),
                            ("source/server/GameServer/bots/autonomous/AutonomousRealmRaid.cs", other_prefix)):
            with self.subTest(path=path, patch=patch):
                self.assertTrue(mr.guard_hits(GUARD, [f(path, patch)]))

    def test_raid_logic_and_muster_points_are_not_flagged(self):
        # The safer choice: definitions by their shape (id, name, realm), and raid-style ids only in the two definition
        # files, so the 51 rally points of RealmRaidMuster.cs and the camps of the controller don't send every raid PR
        # to the owner.
        for path, patch in (
                ("source/server/GameServer/bots/autonomous/RealmRaidMuster.cs",
                 '@@ -66 +66 @@\n+        new("dragon-albion", "Yarley\'s farm", 1, 6, 43, 77, new(370140,680047,5531)),'),
                ("source/server/GameServer/bots/autonomous/AutonomousWorldBotController.cs",
                 '@@ -1 +1 @@\n+            _camp = new("group-matchmaking-egress", "group rendezvous", capital.Name,'),
                ("source/server/GameServer/bots/autonomous/AutonomousRealmRaid.cs",
                 "@@ -900 +900 @@\n+            var leader = PickLeader(realm);")):
            with self.subTest(path=path):
                self.assertFalse(mr.guard_hits(GUARD, [f(path, patch)]))

    def test_the_pin_file_is_guarded_and_matches_the_encounter_catalog(self):
        # Re-review of #971: a new raid or a changed size, however its definition is written, must change a guarded file.
        pins = REPO / "source/server/Tests/UnitTests/UT_RaidSizePins.cs"
        self.assertTrue(mr.guard_hits(GUARD, [f(str(pins.relative_to(REPO)))]))
        import re as _re
        text = pins.read_text(encoding="utf-8")
        pinned = {i: int(n) for i, n in _re.findall(r'\["([\w-]+)"\] = (\d+),', text)}
        count = int(_re.search(r"RaidCount = (\d+);", text).group(1))
        catalog = json.loads((REPO / "docs/encounters/epic-encounters.json").read_text(encoding="utf-8"))

        def walk(o):
            if isinstance(o, dict):
                if "suggestedBots" in o and "id" in o:
                    yield o["id"], o["suggestedBots"]
                for v in o.values():
                    yield from walk(v)
            elif isinstance(o, list):
                for v in o:
                    yield from walk(v)
        self.assertEqual(pinned, dict(walk(catalog)))
        self.assertEqual(count, len(pinned))

    def test_a_spread_line_of_the_definitions_is_guarded(self):
        path = "source/server/GameServer/bots/autonomous/AutonomousRealmRaid.cs"
        self.assertTrue(mr.guard_hits(GUARD, [f(path, "@@ -620 +620 @@\n+            ..RealmRaidFrontier.Overrides,")]))

    def test_the_definition_shape_matches_every_definition_in_the_repo(self):
        import re as _re
        shape = next(r for r in GUARD.content if "realm, the shape" in r.why)
        for name in ("AutonomousRealmRaid.cs", "RealmRaidOpenWorld.cs"):
            text = (REPO / "source/server/GameServer/bots/autonomous" / name).read_text(encoding="utf-8")
            ids = _re.findall(r'new\w*\s*\(\s*"((?:dungeon|dragon|epic|summoners|darkness|openworld)-[\w-]+)"', text)
            lines = [ln for ln in text.splitlines() if any(f'"{i}"' in ln for i in ids)]
            with self.subTest(name=name):
                self.assertTrue(ids)
                self.assertTrue(all(shape.line_re.search(ln) for ln in lines if _re.search(r'\bnew\w*\s*\(\s*"', ln)))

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
    def __init__(self, files, events=(), state=None, enable_error=None, comments=(), fail=()):
        super().__init__("o/r")
        self._files, self._events, self._comments = files, list(events), list(comments)
        self._state = {"headRefOid": FULL_HEAD, "isMergeQueueEnabled": True, "isInMergeQueue": False,
                       "autoMergeRequest": None, "mergeQueueEntry": None}
        self._state.update(state or {})
        self.enable_error = enable_error
        self.fail = set(fail)
        self.calls = []
        self.variables = {}
        self.comment_markers = []
        self.cleared = []

    # Not a merge by default: any head change is unreviewed (StubHistory).
    _history = None

    def main_sha(self):
        return MAIN

    def paged(self, path):
        if "/files" in path:
            return self._files
        if "/events" in path:
            return self._events
        if "/comments" in path:
            return self._comments
        raise AssertionError(path)

    def graphql(self, query, **variables):
        name = query.split("{", 2)[1].split("(")[0].strip()
        self.calls.append(name)
        self.variables[name] = variables
        self.queries = getattr(self, "queries", {})
        self.queries[name] = query
        if name in self.fail:
            raise RuntimeError(f"{name} failed")
        if name == "node":
            return {"node": self._state}
        if name == "enablePullRequestAutoMerge" and self.enable_error:
            raise RuntimeError(self.enable_error)
        return {}

    def remove_label(self, number, name):
        self.calls.append(f"remove {name}")

    def comment(self, number, text, enabled_for=None, cleared=False):
        self.calls.append("comment")
        self.comment_markers.append(enabled_for)
        self.cleared.append(cleared)


FULL_HEAD = HEAD + "0" * 24
MAIN = "5" * 40
UPDATE = "e" * 40
MAIN_OLD = "6" * 40


class StubHistory:
    """GitHistory for run_event tests: UPDATE is git's own merge of FULL_HEAD and MAIN_OLD (on main) unless `bad`."""

    def __init__(self, bad=False, parents=None):
        self.bad = bad
        self.parents_ = {UPDATE: [FULL_HEAD, MAIN_OLD]} if parents is None else parents

    def fetch(self, *shas):
        pass

    def parents(self, sha):
        return self.parents_.get(sha, [])

    def is_ancestor(self, a, b):
        return a == MAIN_OLD and b == MAIN

    def merged_tree(self, p1, p2):
        return "tree-git"

    def tree(self, sha):
        return "tree-other" if self.bad else "tree-git"


def payload(labels, auto=False, files=2, head=FULL_HEAD):
    p = pr(labels, auto=auto, files=files)
    p["head"] = {"sha": head}
    return p


class RunEvent(unittest.TestCase):
    def event(self, action, p, label=None, sender="reviewer"):
        return {"action": action, "pull_request": p, "label": {"name": label} if label else None,
                "sender": {"login": sender}, "repository": {"full_name": "o/r"}}

    def run_event(self, gh, *args, **kw):
        return mr.run_event(self.event(*args, **kw), gh, GUARD, sleep=lambda s: None)

    def test_enable_names_the_head_the_event_saw_and_records_it(self):
        gh = FakeGitHub(CODE)
        self.assertEqual(self.run_event(gh, "labeled", payload([mr.LABEL]), mr.LABEL), 0)
        self.assertIn("enablePullRequestAutoMerge", gh.calls)
        self.assertEqual(gh.variables["enablePullRequestAutoMerge"]["head"], FULL_HEAD)
        self.assertEqual(gh.comment_markers[-1], FULL_HEAD)

    def test_checks_already_green_go_straight_into_the_queue_for_that_head(self):
        gh = FakeGitHub(CODE, enable_error="Pull request is in clean status")
        self.run_event(gh, "labeled", payload([mr.LABEL]), mr.LABEL)
        self.assertIn("enqueuePullRequest", gh.calls)
        self.assertEqual(gh.variables["enqueuePullRequest"]["head"], FULL_HEAD)

    def test_without_a_merge_queue_a_clean_status_pr_is_merged_for_the_reviewed_head(self):
        # Review of #976, follow-up 1: auto-merge can't be turned on, so it is merged now, naming the head.
        gh = FakeGitHub(CODE, enable_error="Pull request is in clean status", state={"isMergeQueueEnabled": False})
        gh.check_runs = lambda s: [{"id": i, "name": n, "status": "completed", "conclusion": "success"}
                                   for i, n in enumerate(mr.REQUIRED)]
        gh.get = lambda path: payload([mr.LABEL])
        self.assertEqual(self.run_event(gh, "labeled", payload([mr.LABEL]), mr.LABEL), 0)
        self.assertIn("mergePullRequest", gh.calls)
        self.assertEqual(gh.variables["mergePullRequest"]["head"], FULL_HEAD)
        self.assertIn("expectedHeadOid: $head", gh.queries["mergePullRequest"])
        self.assertIn("mergeMethod: MERGE", gh.queries["mergePullRequest"])
        self.assertEqual(gh.comment_markers[-1], FULL_HEAD)

    def test_a_clean_status_pr_is_not_merged_unless_every_required_check_is_green(self):
        for runs in ([], [{"id": 1, "name": "server", "status": "completed", "conclusion": "failure"}],
                     [{"id": i, "name": n, "status": "in_progress", "conclusion": None} for i, n in enumerate(mr.REQUIRED)]):
            with self.subTest(runs=len(runs)):
                gh = FakeGitHub(CODE, enable_error="Pull request is in clean status", state={"isMergeQueueEnabled": False})
                gh.check_runs = lambda s, runs=runs: runs
                gh.get = lambda path: payload([mr.LABEL])
                self.assertEqual(self.run_event(gh, "labeled", payload([mr.LABEL]), mr.LABEL), 0)
                self.assertNotIn("mergePullRequest", gh.calls)
                self.assertNotIn(f"remove {mr.LABEL}", gh.calls)  # merge-next takes it from here

    def merge_now_gh(self, labels=(mr.LABEL,), files=CODE):
        gh = FakeGitHub(files, state={"headRefOid": FULL_HEAD})
        gh.check_runs = lambda s: [{"id": i, "name": n, "status": "completed", "conclusion": "success"}
                                   for i, n in enumerate(mr.REQUIRED)]
        fresh = payload(list(labels), files=len(files))
        gh.get = lambda path: fresh
        return gh

    def test_merge_now_rereads_the_refusals_right_before_merging(self):
        # Review of #976: a needs-owner (or blocked, or a guarded path) that arrived after the event wins over the merge.
        cases = (((mr.LABEL, "needs-owner"), CODE), ((mr.LABEL, "blocked"), CODE),
                 ((mr.LABEL,), [f("tools/bot-voices/say_gate_ratchet.json")]), ((), CODE))
        for labels, files in cases:
            with self.subTest(labels=labels, files=files[0]["filename"]):
                gh = self.merge_now_gh(labels, files)
                with self.assertRaises(RuntimeError):
                    gh.merge_now("PR_x", FULL_HEAD, 7, GUARD, sleep=lambda s: None)
                self.assertNotIn("mergePullRequest", gh.calls)
        gh = self.merge_now_gh()
        gh.merge_now("PR_x", FULL_HEAD, 7, GUARD, sleep=lambda s: None)
        self.assertIn("mergePullRequest", gh.calls)

    def test_a_needs_owner_added_after_the_label_event_stops_the_direct_merge(self):
        gh = FakeGitHub(CODE, enable_error="Pull request is in clean status", state={"isMergeQueueEnabled": False})
        gh.check_runs = lambda s: [{"id": i, "name": n, "status": "completed", "conclusion": "success"}
                                   for i, n in enumerate(mr.REQUIRED)]
        gh.get = lambda path: payload([mr.LABEL, "needs-owner"])  # read fresh inside merge_now
        self.assertEqual(self.run_event(gh, "labeled", payload([mr.LABEL]), mr.LABEL), 0)
        self.assertNotIn("mergePullRequest", gh.calls)

    def test_merge_now_refuses_a_moved_head(self):
        gh = FakeGitHub(CODE, state={"headRefOid": NEW_HEAD})
        gh.check_runs = lambda s: [{"id": i, "name": n, "status": "completed", "conclusion": "success"}
                                   for i, n in enumerate(mr.REQUIRED)]
        gh.get = lambda path: payload([mr.LABEL])
        with self.assertRaises(RuntimeError):
            gh.merge_now("PR_x", FULL_HEAD, 7, GUARD, sleep=lambda s: None)
        self.assertNotIn("mergePullRequest", gh.calls)

    def test_race_a_push_before_the_labeled_run_enables_nothing(self):
        # The label was added on FULL_HEAD; a push moved the head before this run reached GitHub. The synchronize run
        # found nothing to disable; this run must not enable for the new head.
        gh = FakeGitHub(CODE, state={"headRefOid": NEW_HEAD})
        self.assertEqual(self.run_event(gh, "labeled", payload([mr.LABEL]), mr.LABEL), 0)
        self.assertNotIn("enablePullRequestAutoMerge", gh.calls)
        self.assertIn(f"remove {mr.LABEL}", gh.calls)

    def test_race_the_head_moves_between_the_check_and_the_enable(self):
        gh = FakeGitHub(CODE)
        states = iter([{"headRefOid": FULL_HEAD}, {"headRefOid": NEW_HEAD}])
        orig = gh.state
        gh.state = lambda node: {**orig(node), **next(states)}
        self.assertEqual(self.run_event(gh, "labeled", payload([mr.LABEL]), mr.LABEL), 1)
        self.assertNotIn("enablePullRequestAutoMerge", gh.calls)

    def test_race_a_lost_synchronize_run_is_caught_by_the_next_run(self):
        # Auto-merge was enabled for FULL_HEAD, the push's synchronize run was lost, then a label edit arrives whose
        # payload already shows the new head: the enable comment says FULL_HEAD, so it is taken out.
        comments = [{"user": {"login": mr.BOT_LOGIN}, "performed_via_github_app": None,
                     "body": f"<!-- merge-ready (#969) enabled-head={FULL_HEAD} -->\nok"}]
        gh = FakeGitHub(CODE, comments=comments, state={"headRefOid": NEW_HEAD, "autoMergeRequest": {"enabledAt": "x"},
                                                        "isInMergeQueue": True, "mergeQueueEntry": {"id": "Q"}})
        self.run_event(gh, "labeled", payload([mr.LABEL, "documentation"], auto=True, head=NEW_HEAD), "documentation")
        self.assertIn("dequeuePullRequest", gh.calls)
        self.assertIn("disablePullRequestAutoMerge", gh.calls)
        self.assertIn(f"remove {mr.LABEL}", gh.calls)
        self.assertIsNone(gh.comment_markers[-1])  # no record of the new head

    def test_disable_leaves_the_queue_and_turns_auto_merge_off(self):
        gh = FakeGitHub(CODE, state={"isInMergeQueue": True, "autoMergeRequest": {"enabledAt": "x"},
                                     "mergeQueueEntry": {"id": "Q"}})
        self.assertEqual(self.run_event(gh, "synchronize", payload([mr.LABEL], auto=True)), 0)
        self.assertIn("dequeuePullRequest", gh.calls)
        self.assertIn("disablePullRequestAutoMerge", gh.calls)
        self.assertIn(f"remove {mr.LABEL}", gh.calls)

    def test_a_failed_disable_fails_the_job(self):
        for failing in ("node", "dequeuePullRequest", "disablePullRequestAutoMerge"):
            with self.subTest(failing=failing):
                gh = FakeGitHub(CODE, fail={failing}, state={"isInMergeQueue": True, "autoMergeRequest": {"enabledAt": "x"},
                                                             "mergeQueueEntry": {"id": "Q"}})
                self.assertEqual(self.run_event(gh, "synchronize", payload([mr.LABEL], auto=True)), 1)

    def test_an_enable_failure_comments_and_fails_the_run(self):
        gh = FakeGitHub(CODE, enable_error="Auto merge is not allowed for this repository")
        self.assertEqual(self.run_event(gh, "labeled", payload([mr.LABEL]), mr.LABEL), 1)
        self.assertIn("comment", gh.calls)

    def test_the_owner_override_is_read_from_the_label_events_not_the_sender(self):
        files = [f(".github/workflows/update-contract.yml")]
        p = payload([mr.LABEL, mr.OVERRIDE], files=1)
        gh = FakeGitHub(files, [label_event(mr.OVERRIDE)])
        self.run_event(gh, "labeled", p, mr.LABEL)
        self.assertIn("enablePullRequestAutoMerge", gh.calls)
        # An agent session: the owner's login through the claude app, and the webhook sender is the owner's login too.
        gh = FakeGitHub(files, [label_event(mr.OVERRIDE, OWNER, app="claude")])
        self.run_event(gh, "labeled", p, mr.OVERRIDE, sender=OWNER)
        self.assertNotIn("enablePullRequestAutoMerge", gh.calls)
        self.assertIn(f"remove {mr.OVERRIDE}", gh.calls)
        self.assertIn(f"remove {mr.LABEL}", gh.calls)

    def test_the_override_waits_for_its_labeled_event_to_show(self):
        files = [f(".github/workflows/update-contract.yml")]
        gh = FakeGitHub(files)
        reads = iter([[], [], [label_event(mr.OVERRIDE)]])
        gh.events = lambda n: next(reads)
        self.run_event(gh, "labeled", payload([mr.LABEL, mr.OVERRIDE], files=1), mr.OVERRIDE, sender=OWNER)
        self.assertIn("enablePullRequestAutoMerge", gh.calls)

    def test_reviewers_sequence_old_owner_event_unlabeled_agent_relabels_events_lag(self):
        # Re-review of #971, end to end: the agent adds both labels in one call; in the runs they start, the agent's
        # labeled event isn't listed. Every run (here the merge-ready one, not the override's own) reads again and then
        # fails closed: nothing is enabled and the override is removed (and the removal recorded).
        files = [f("docs/RAID-SIZES.md")]
        lagging = [label_event(mr.OVERRIDE, at="2026-12-01T10:00:00Z"), unlabel_event(mr.OVERRIDE, at="2026-12-01T11:00:00Z")]
        reads = []
        gh = FakeGitHub(files, lagging)
        gh.events = lambda n: reads.append(1) or lagging
        rc = self.run_event(gh, "labeled", payload([mr.LABEL, mr.OVERRIDE], files=1), mr.LABEL, sender=OWNER)
        self.assertEqual(rc, 0)
        self.assertGreater(len(reads), 1, "read again while the event that put the label on isn't listed")
        self.assertNotIn("enablePullRequestAutoMerge", gh.calls)
        self.assertIn(f"remove {mr.OVERRIDE}", gh.calls)
        self.assertIn(f"remove {mr.LABEL}", gh.calls)
        self.assertIn(True, gh.cleared)

    def test_a_removed_override_is_recorded_on_synchronize(self):
        gh = FakeGitHub(CODE, [label_event(mr.OVERRIDE)])
        self.run_event(gh, "synchronize", payload([mr.LABEL, mr.OVERRIDE], auto=True))
        self.assertIn(True, gh.cleared)


class CleanUpdate(unittest.TestCase):
    """#975, review of #976: only git's own merge of the reviewed head and main keeps the review. Real git repositories
    (the reviewer's probe as tests)."""

    def setUp(self):
        self.repo = gf.MergeRepo()
        self.addCleanup(self.repo.close)

    def test_each_case(self):
        for name, build, accepted in gf.CASES:
            with self.subTest(name=name):
                head = self.repo.merge(build)
                why = self.repo.check(head)
                if accepted:
                    self.assertIsNone(why, name)
                else:
                    self.assertIsNotNone(why, name)

    def test_the_ours_merge_and_the_kept_old_fix_say_why(self):
        for build in (gf.ours, gf.keep_old_fix):
            self.assertIn("not git's own merge", self.repo.check(self.repo.merge(build)))

    def test_an_octopus_is_refused_not_crashed(self):
        why = self.repo.check(self.repo.merge(gf.octopus))
        self.assertIn("not a two-parent merge (3 parents)", why)

    def test_the_wrong_first_parent_and_a_second_parent_off_main(self):
        head = self.repo.merge(gf.honest)
        self.assertIn("first parent", self.repo.check(head, base=self.repo.side))
        self.assertIn("not on main", self.repo.check(self.repo.merge(gf.non_main)))

    def test_a_hand_resolved_conflict_is_refused(self):
        r = self.repo
        r.git("checkout", "-q", "main")
        r.write(conflict="main says two\n")
        r.git("commit", "-qam", "main conflict")
        main2 = r.rev("HEAD")
        r.git("checkout", "-q", "--detach", r.reviewed)
        r.write(conflict="pr says three\n")
        r.git("commit", "-qam", "pr conflict")
        reviewed2 = r.rev("HEAD")
        r.git("merge", "-q", "--no-edit", main2, ok=True)
        r.write(conflict="resolved by hand\n")
        r.git("add", ".")
        r.git("commit", "-qm", "resolved")
        why = mr.clean_update(r.history, reviewed2, r.rev("HEAD"), main2)
        self.assertIn("conflicts", why)

    def test_a_git_error_fails_closed(self):
        self.assertIn("couldn't check it with git", self.repo.check("0" * 40))
        self.assertIsNotNone(mr.clean_update(self.repo.history, None, "x", self.repo.main))

    def test_head_moved_accepts_a_clean_update_of_the_record_only(self):
        r = self.repo
        head = r.merge(gf.honest)
        st = {"headRefOid": head, "autoMergeRequest": {"x": 1}, "isInMergeQueue": False}
        accept = lambda base, cur: mr.clean_update(r.history, base, cur, r.main)  # noqa: E731
        self.assertIsNone(mr.head_moved(head, st, r.reviewed, accept))
        self.assertIn("first parent", mr.head_moved(head, st, r.side, accept))
        st["headRefOid"] = r.merge(gf.ours)
        self.assertIn("not git's own merge", mr.head_moved(head, st, r.reviewed, accept))
        self.assertIsNotNone(mr.head_moved(head, st, r.reviewed, None))


class SynchronizeUpdate(unittest.TestCase):
    def history_gh(self, hist, files=CODE, labels=(mr.LABEL,)):
        gh = FakeGitHub(files, comments=[{"user": {"login": mr.BOT_LOGIN}, "performed_via_github_app": None,
                                          "body": f"<!-- merge-ready (#969) enabled-head={FULL_HEAD} -->\nok"}],
                        state={"headRefOid": UPDATE, "autoMergeRequest": {"enabledAt": "x"}})
        gh._history = hist
        return gh

    def event(self, p):
        return {"action": "synchronize", "pull_request": p, "label": None, "sender": {"login": "x"}}

    def test_a_clean_update_keeps_the_label_and_records_the_new_head(self):
        gh = self.history_gh(StubHistory())
        self.assertEqual(mr.run_event(self.event(payload([mr.LABEL], auto=True, head=UPDATE)), gh, GUARD,
                                      sleep=lambda s: None), 0)
        self.assertNotIn("disablePullRequestAutoMerge", gh.calls)
        self.assertNotIn(f"remove {mr.LABEL}", gh.calls)
        self.assertEqual(gh.comment_markers[-1], UPDATE)

    def test_any_other_new_commit_still_disables(self):
        for hist in (StubHistory(parents={UPDATE: [FULL_HEAD]}), StubHistory(bad=True),
                     StubHistory(parents={UPDATE: [FULL_HEAD, MAIN_OLD, NEW_HEAD]})):
            with self.subTest():
                gh = self.history_gh(hist)
                mr.run_event(self.event(payload([mr.LABEL], auto=True, head=UPDATE)), gh, GUARD, sleep=lambda s: None)
                self.assertIn("disablePullRequestAutoMerge", gh.calls)
                self.assertIn(f"remove {mr.LABEL}", gh.calls)

    def test_a_clean_update_is_refused_when_the_new_file_list_hits_the_guard_or_a_hard_stop(self):
        # Review of #976: the guard list and the hard stops run again on the clean-update path.
        for files, labels in (([f("tools/lore/repetition_caps.json")], [mr.LABEL]), (CODE, [mr.LABEL, "blocked"])):
            with self.subTest(labels=labels):
                gh = self.history_gh(StubHistory(), files=files)
                mr.run_event(self.event(payload(labels, auto=True, head=UPDATE, files=len(files))), gh, GUARD,
                             sleep=lambda s: None)
                self.assertIn("disablePullRequestAutoMerge", gh.calls)
                self.assertIn(f"remove {mr.LABEL}", gh.calls)


def trusted_record(head):
    return {"user": {"login": mr.BOT_LOGIN}, "performed_via_github_app": None,
            "body": f"<!-- merge-ready (#969) enabled-head={head} -->\nok"}


class SynchronizeAfterMergeNextRecord(unittest.TestCase):
    """#975, 2026-12-02 (#951 and every pull request after #982): merge-next's update-branch comment, recording the new
    head, landed before merge-ready's synchronize run for that head read the comments. The run compared the head with
    itself and took the label off. The new head is checked against the reviewed head before it, in real git."""

    def setUp(self):
        self.repo = gf.MergeRepo()
        self.addCleanup(self.repo.close)

    def sync(self, reviewed, head, main, merge_next_first):
        records = [trusted_record(reviewed)] + ([trusted_record(head)] if merge_next_first else [])
        gh = FakeGitHub(CODE, comments=records, state={"headRefOid": head, "autoMergeRequest": {"enabledAt": "x"}})
        gh._history = self.repo.history
        gh.main_sha = lambda: main
        ev = {"action": "synchronize", "pull_request": payload([mr.LABEL], auto=True, head=head), "label": None,
              "sender": {"login": "x"}}
        self.assertEqual(mr.run_event(ev, gh, GUARD, sleep=lambda s: None), 0)
        return gh

    def assert_kept(self, gh, head):
        self.assertNotIn("disablePullRequestAutoMerge", gh.calls)
        self.assertNotIn(f"remove {mr.LABEL}", gh.calls)
        self.assertEqual(gh.comment_markers[-1], head)  # the new head is recorded; auto-merge stays on for it

    def assert_removed(self, gh):
        self.assertIn("disablePullRequestAutoMerge", gh.calls)
        self.assertIn(f"remove {mr.LABEL}", gh.calls)
        self.assertIsNone(gh.comment_markers[-1])  # no record of the new head

    def test_an_update_only_merge_keeps_the_label_in_either_order(self):
        r = self.repo
        head = r.merge(gf.honest)
        for first in (True, False):
            with self.subTest(merge_next_recorded_first=first):
                self.assert_kept(self.sync(r.reviewed, head, r.main, first), head)

    def test_a_merge_with_an_extra_change_removes_the_label(self):
        r = self.repo
        for build in (gf.extra_edit, gf.new_file, gf.ours):
            head = r.merge(build)
            for first in (True, False):
                with self.subTest(build=build.__name__, merge_next_recorded_first=first):
                    self.assert_removed(self.sync(r.reviewed, head, r.main, first))

    def test_a_hand_resolved_conflict_removes_the_label(self):
        reviewed, main, head = self.repo.hand_resolved()
        for first in (True, False):
            with self.subTest(merge_next_recorded_first=first):
                self.assert_removed(self.sync(reviewed, head, main, first))

    def test_a_record_of_only_the_new_head_is_not_a_review_of_it(self):
        r = self.repo
        head = r.merge(gf.honest)
        gh = FakeGitHub(CODE, comments=[trusted_record(head)],
                        state={"headRefOid": head, "autoMergeRequest": {"enabledAt": "x"}})
        gh._history = r.history
        gh.main_sha = lambda: r.main
        ev = {"action": "synchronize", "pull_request": payload([mr.LABEL], auto=True, head=head), "label": None,
              "sender": {"login": "x"}}
        mr.run_event(ev, gh, GUARD, sleep=lambda s: None)
        self.assert_removed(gh)

    def test_reviewed_before(self):
        self.assertEqual(mr.reviewed_before(["a", "b"], "c"), "b")
        self.assertEqual(mr.reviewed_before(["a", "b"], "b"), "a")
        self.assertEqual(mr.reviewed_before(["a", "b", "b"], "b"), "a")
        self.assertIsNone(mr.reviewed_before(["b"], "b"))
        self.assertIsNone(mr.reviewed_before([], "b"))


class FilesCompleteness(unittest.TestCase):
    """The real GitHub.files (review of #971: a mutation returning a partial list survived when only a fake was tested)."""

    class Paged(mr.GitHub):
        def __init__(self, files):
            super().__init__("o/r")
            self._files = files

        def paged(self, path):
            assert "/pulls/7/files" in path, path
            return self._files

    def test_a_partial_list_is_none(self):
        self.assertIsNone(self.Paged([f("a"), f("b")]).files(7, 3))

    def test_a_whole_list_is_returned(self):
        files = [f("a"), f("b"), f("c")]
        self.assertEqual(self.Paged(files).files(7, 3), files)

    def test_an_unknown_count_is_none(self):
        self.assertIsNone(self.Paged([f("a")]).files(7, 0))

    def test_run_event_refuses_on_a_partial_list(self):
        gh = FakeGitHub(CODE)
        gh.files = mr.GitHub.files.__get__(gh)
        rc = mr.run_event({"action": "labeled", "pull_request": payload([mr.LABEL], files=3), "label": {"name": mr.LABEL},
                           "sender": {"login": "r"}}, gh, GUARD, sleep=lambda s: None)
        self.assertEqual(rc, 0)
        self.assertNotIn("enablePullRequestAutoMerge", gh.calls)
        self.assertIn(f"remove {mr.LABEL}", gh.calls)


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

    def test_a_pending_run_is_never_cancelled_by_a_newer_one(self):
        # Review of #971: one group per PR drops pending runs, so the group is per run.
        self.assertIn("group: merge-ready-${{ github.event.pull_request.number }}-${{ github.run_id }}", self.text)
        self.assertIn("cancel-in-progress: false", self.text)

    def test_it_listens_for_every_event_the_decisions_handle(self):
        for t in ("labeled", "unlabeled", "synchronize", "converted_to_draft"):
            self.assertIn(t, self.text)

    def test_the_guard_file_parses_from_the_command_line(self):
        run = subprocess.run([sys.executable, str(REPO / "tools" / "ci" / "merge_ready.py"), "--check-guard"],
                             capture_output=True, text=True)
        self.assertEqual(run.returncode, 0, run.stderr)


if __name__ == "__main__":
    unittest.main()
