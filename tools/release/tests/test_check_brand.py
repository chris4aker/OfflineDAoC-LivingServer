import hashlib
import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import check_brand as cb  # noqa: E402

SURFACES = [("cs", "src/**/*.cs"), ("ps", "scripts/*.ps1"), ("text", "docs/*.md")]


class BrandCheckTests(unittest.TestCase):
    """Issue #641: the brand check fails on a planted player-visible old name and passes the clean and allowed ones."""

    def run_on(self, files, allowlist=None):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            for rel, text in files.items():
                (root / rel).parent.mkdir(parents=True, exist_ok=True)
                (root / rel).write_text(text, encoding="utf-8")
            return cb.check(root, allowlist or {"files": {}, "lines": {}}, SURFACES)

    def test_a_planted_launcher_string_fails(self):
        problems, _ = self.run_on({"src/Form.cs": 'Text = "Welcome to Offline DAoC";\n'})
        self.assertEqual([(p[0], p[1]) for p in problems], [("src/Form.cs", 1)])

    def test_a_planted_doc_line_and_script_message_fail(self):
        problems, _ = self.run_on({"docs/PLAY.md": "Install OfflineDAoC first.\n",
                                   "scripts/install.ps1": "Write-Host 'Made by shadowofze'\n"})
        self.assertEqual(sorted(p[0] for p in problems), ["docs/PLAY.md", "scripts/install.ps1"])

    def test_comments_are_not_player_visible(self):
        problems, _ = self.run_on({"src/Form.cs": "// Offline DAoC did this first\n/// shadowofze's code\nint x = 1; \n",
                                   "scripts/install.ps1": "# Offline DAoC\nrem OfflineDAoC\n"})
        self.assertEqual(problems, [])

    def test_compatibility_names_pass(self):
        problems, allowed = self.run_on({
            "src/Updater.cs": 'string a = "OfflineDAoC.exe"; string b = "OfflineDAoC-LivingServer-" + v; '
                              'string c = "https://github.com/chris4aker/OfflineDAoC-LivingServer";\n',
            "docs/README.md": "Files: `OfflineDAoC-v0.36b.zip.001`, `Get-OfflineDAoC.ps1`.\n",
        })
        self.assertEqual(problems, [])
        self.assertEqual(len(allowed), 2)

    def test_an_allowlisted_line_and_file_pass_with_their_reason(self):
        allow = {"files": {"docs/CREDITS*.md": {"why": "credits"}},
                 "lines": {"docs/README.md": [{"text": "started from Offline DAoC", "why": "former name"}]}}
        problems, allowed = self.run_on({"docs/CREDITS.md": "By shadowofze.\n",
                                         "docs/README.md": "It started from Offline DAoC.\nOffline DAoC rocks.\n"}, allow)
        self.assertEqual([(p[0], p[1]) for p in problems], [("docs/README.md", 2)], "only the listed line is allowed")
        self.assertEqual(sorted(a[3] for a in allowed), ["credits", "former name"])

    def test_an_entry_without_a_reason_is_refused(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / "allow.json"
            path.write_text('{"files": {}, "lines": {"README.md": [{"text": "Offline DAoC"}]}}', encoding="utf-8")
            with self.assertRaises(SystemExit):
                cb.load_allowlist(path)

    def test_the_repository_passes(self):
        problems, _ = cb.check()
        self.assertEqual(problems, [], "\n".join(f"{p[0]}:{p[1]}: {p[2]}" for p in problems))


class VersionCheckTests(unittest.TestCase):
    """Issue #847 (owner, 2026-11-28: "all the '.37' stuff has got to go"): a reintroduced player-visible "0.37" fails."""

    run_on = BrandCheckTests.run_on

    def test_every_spelling_of_the_old_version_fails(self):
        lines = ["OFFLINE DAOC 0.37", "the 0.37b edition", "the 0.37c new client", "base files v0.37", "since 0.37-se.2",
                 "VERSION 0.37", "see RELEASE-0.37.md", "(0.37)", "0.37."]
        problems, _ = self.run_on({"docs/README.md": "\n".join(lines) + "\n"})
        self.assertEqual([p[1] for p in problems if p[3] == "0.37"], list(range(1, len(lines) + 1)))
        self.assertEqual({p[3] for p in problems if p[1] > 1}, {"0.37"}, "line 1 is also an old name (#847)")

    def test_other_numbers_pass(self):
        problems, _ = self.run_on({"docs/README.md": "10.37 seconds, 0.375 of a level, version 0.36 and 1.2.3, 20.37x\n"})
        self.assertEqual(problems, [])

    def test_urls_and_link_targets_are_not_read(self):
        problems, _ = self.run_on({"docs/README.md":
            "[the base files](https://github.com/chris4aker/OfflineDAoC-base-files/releases/tag/v0.37)\n"
            "[the earlier guide](history/PLAY-0.37.md), and https://example.org/v0.37/x.zip\n"})
        self.assertEqual(problems, [])

    def test_a_link_text_still_counts(self):
        problems, _ = self.run_on({"docs/README.md": "[PLAY-0.37.md](history/PLAY-0.37.md)\n"})
        self.assertEqual([p[1] for p in problems], [1])

    def test_a_setup_string_fails_and_a_comment_after_code_does_not(self):
        problems, _ = self.run_on({"src/Engine.cs": 'Add("Update the game to 0.37");\n'
                                                    'public string Release;  // e.g. "0.37", from the manifest\n'
                                                    '// "0.37" in a comment\n'})
        self.assertEqual([(p[1], p[3]) for p in problems], [(1, "0.37")])

    def test_a_script_message_fails(self):
        problems, _ = self.run_on({"scripts/install.ps1": "Write-Host 'This needs 0.37b'\n# 0.37 in a comment\n"})
        self.assertEqual([p[1] for p in problems], [1])

    def test_an_allowlisted_line_passes(self):
        allow = {"files": {}, "lines": {"src/Info.cs": [{"text": "BaseRelease = \"0.37\"", "why": "internal"}]}}
        problems, allowed = self.run_on({"src/Info.cs": 'public const string BaseRelease = "0.37";\n'}, allow)
        self.assertEqual(problems, [])
        self.assertEqual([a[3] for a in allowed], ["internal"])


class PastedReleaseTests(unittest.TestCase):
    """#847: Setup's step label was "Update the game to " + Payload.BaseRelease; such a line fails, a log line doesn't."""

    def test_a_label_with_the_release_fails(self):
        for line in ['Add(StepId.UpdateGame, "Update the game to " + Payload.BaseRelease, 1);',
                     'c.Lines.Add(("Made for " + Payload.FitsLabel + ".", Theme.Danger));']:
            self.assertTrue(cb.pastes_release("tools/installer/src/Engine.cs", "cs", line), line)
            self.assertTrue(cb.pastes_release("source/tools/DAoCLivingServer.Launcher/MainForm.cs", "cs", line), line)
            self.assertIn("base release in text", cb.line_problems("tools/installer/src/Engine.cs", "cs", line))

    def test_log_lines_comments_other_code_and_plain_reads_pass(self):
        rel = "tools/installer/src/Program.cs"
        self.assertFalse(cb.pastes_release(rel, "cs", 'Log.Write("for base game " + Payload.BaseRelease);'))
        self.assertFalse(cb.pastes_release(rel, "cs", '// "Update the game to " + Payload.BaseRelease'))
        self.assertFalse(cb.pastes_release(rel, "cs", 'if (g.Release == Payload.BaseRelease) return;'))
        self.assertFalse(cb.pastes_release(rel, "cs", 'public static string BaseRelease => NewestRelease(Get("BaseRelease"));'))
        self.assertFalse(cb.pastes_release("source/server/GameServer/X.cs", "cs", 'Say("v" + BaseRelease);'))


class BaseDocsTests(unittest.TestCase):
    """#847: Living Server's readme and notes replace the base game's, through whole-file content patches."""

    ROOT = cb.REPO / "tools/fork-build/content/base-docs"
    PATCHES = cb.REPO / "tools/fork-build/content-patches.json"
    BASELINE = cb.REPO / "source/tools/release-baselines/0.37/0.37b-package.sha256"

    def entries(self):
        return {e["Path"]: e for e in json.loads(self.PATCHES.read_text(encoding="utf-8"))
                if e.get("File", "").startswith("content/base-docs/")}

    def test_every_replacement_is_listed_with_its_hash_and_size(self):
        files = {p.relative_to(self.ROOT).as_posix(): p.read_bytes() for p in self.ROOT.rglob("*") if p.is_file()}
        entries = self.entries()
        self.assertIn("READ ME FIRST.txt", files)
        self.assertEqual(sorted(entries), sorted(files))
        for rel, data in files.items():
            e = entries[rel]
            self.assertEqual(e["File"], "content/base-docs/" + rel)
            self.assertEqual((e["Fixed"], e["Size"]), (hashlib.sha256(data).hexdigest(), len(data)), rel)
            self.assertFalse(e.get("Keep"), f"{rel}: rollback must put the base game's file back")

    # EDITION.txt is not in the package: the base game's downloader writes it at install (Get-OfflineDAoC.ps1, Windows
    # PowerShell's Set-Content -Encoding UTF8 with no BOM in its output: the rc.5 install's 78 bytes, #847).
    EDITION_WRITTEN = b"Offline DAoC 0.37 - no custom class (Classic + Shrouded Isles classes only).\r\n"

    def test_each_replaces_the_released_file(self):
        released = {"EDITION.txt": hashlib.sha256(self.EDITION_WRITTEN).hexdigest()}
        for line in self.BASELINE.read_text(encoding="utf-8").splitlines():
            h, _, name = line.partition("  ")
            released[name] = h
        for rel, e in self.entries().items():
            self.assertEqual(e["Released"], released.get(rel), rel)

    def test_the_replacements_are_read_by_the_check(self):
        read = {rel for _, rel, _ in cb.surface_files(cb.REPO)}
        for rel in self.entries():
            self.assertIn("tools/fork-build/content/base-docs/" + rel, read)

    def test_a_reintroduced_version_in_a_replacement_fails(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            doc = root / "tools/fork-build/content/base-docs/READ ME FIRST.txt"
            doc.parent.mkdir(parents=True)
            doc.write_text("OFFLINE DAOC 0.37\r\n", encoding="utf-8")
            problems, _ = cb.check(root, {"files": {}, "lines": {}})
        self.assertEqual([(p[0], p[3]) for p in problems if p[3] == "0.37"],
                         [("tools/fork-build/content/base-docs/READ ME FIRST.txt", "0.37")])


class BaseRootFilesTests(unittest.TestCase):
    """#847, rc.5 install: EDITION.txt, QUICK COMMANDS.txt, ALL SERVER COMMANDS.txt and START OFFLINE DAOC.cmd came from
    the base game with "Offline DAoC 0.37" / "OFFLINE DAOC" in them. Each is replaced, and the check fails if one isn't."""

    DOCS = cb.REPO / "tools/fork-build/content/base-docs"

    def test_every_base_player_file_is_replaced(self):
        self.assertEqual(cb.base_file_problems(), [])
        for name in ("EDITION.txt", "QUICK COMMANDS.txt", "ALL SERVER COMMANDS.txt", "START OFFLINE DAOC.cmd"):
            self.assertIn(name, cb.BASE_PLAYER_FILES)
            self.assertTrue((self.DOCS / name).is_file(), name)

    def test_a_base_file_without_a_replacement_fails(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            (root / "tools/fork-build").mkdir(parents=True)
            (root / cb.CONTENT_PATCHES).write_text(json.dumps([
                {"Path": "README.md", "File": "content/base-docs/README.md"},
                {"Path": "EDITION.txt", "Ops": []},
            ]), encoding="utf-8")
            problems = cb.base_file_problems(root, ("README.md", "EDITION.txt"))
        self.assertEqual(problems, [("EDITION.txt", 0, "", "base file not replaced")], "a byte patch is no replacement")

    def test_the_command_line_fails_on_an_unreplaced_base_file(self):
        import contextlib
        import io
        from unittest import mock
        problem = [("EDITION.txt", 0, "", "base file not replaced")]
        with mock.patch.object(cb, "base_file_problems", return_value=problem), contextlib.redirect_stdout(io.StringIO()) as out:
            self.assertEqual(cb.main([]), 1)
        self.assertIn("EDITION.txt", out.getvalue())
        with mock.patch.object(cb, "base_file_problems", return_value=[]), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(cb.main([]), 0)

    def test_the_root_references_are_read(self):
        read = {rel for _, rel, _ in cb.surface_files(cb.REPO)}
        self.assertIn("QUICK COMMANDS.txt", read)
        self.assertIn("ALL SERVER COMMANDS.txt", read)

    def test_the_old_name_fails_in_any_case(self):
        for line in ("OFFLINE DAOC - QUICK COMMANDS AND LAUNCHER SHORTCUTS", "OFFLINE DAOC 0.3 - SERVER COMMAND REFERENCE",
                     "Offline DAoC 0.37 - no custom class", "offline daoc", "OfflineDAoC"):
            self.assertIn("old name", cb.line_problems("QUICK COMMANDS.txt", "text", line), line)
        for kept in ("double-click START OFFLINE DAOC.cmd here", "run IMPORT PROGRESS FROM OLD OFFLINE DAOC.cmd",
                     "START OFFLINE DAOC - NEW CLIENT.cmd", "start \"\" \"%~dp0runtime\\OfflineDAoC.exe\"",
                     "StartupWMClass=offlinedaoc.exe", "tools\\ProgressImporter\\OfflineDaoc.ProgressImport.exe",
                     "OFFLINEDAOC_PASSPORT_DESK", "`start-offline-daoc.sh`"):
            self.assertEqual(cb.line_problems("README.md", "text", kept), [], kept)

    def test_the_replacements_say_living_server(self):
        edition = (self.DOCS / "EDITION.txt").read_bytes()
        self.assertTrue(edition.startswith(b"DAoC - Living Server"), "Setup only checks that EDITION.txt exists")
        quick = (self.DOCS / "QUICK COMMANDS.txt").read_bytes()
        self.assertTrue(quick.startswith(b"DAoC - LIVING SERVER - QUICK COMMANDS"))
        root = (cb.REPO / "QUICK COMMANDS.txt").read_text(encoding="utf-8").replace("\r\n", "\n")
        self.assertEqual(quick, root.replace("\n", "\r\n").encode("utf-8"), "the player's copy is the repository's, CRLF")
        commands = (self.DOCS / "ALL SERVER COMMANDS.txt").read_bytes()
        self.assertTrue(commands.startswith(b"DAoC - LIVING SERVER - SERVER COMMAND REFERENCE"))

    def test_the_start_file_changes_only_its_comment(self):
        released = (cb.REPO / "package-files/START OFFLINE DAOC.cmd").read_bytes().split(b"\r\n")
        ours = (self.DOCS / "START OFFLINE DAOC.cmd").read_bytes().split(b"\r\n")
        self.assertEqual(len(ours), len(released))
        changed = [(a, b) for a, b in zip(released, ours) if a != b]
        self.assertEqual(len(changed), 1)
        self.assertTrue(changed[0][0].startswith(b"rem Offline DAoC 0.37") and changed[0][1].startswith(b"rem DAoC - Living Server"))
        self.assertIn(b'start "" "%~dp0runtime\\OfflineDAoC.exe"', ours, "it still opens the launcher as before")

NAMING = """# Naming
<!-- naming-allowlist:start -->
| Pattern | Where | Why it stays |
|---|---|---|
| `OfflineDaoc\\.ProgressImport\\b` | assembly | installed games run the exe |
| `xq1\\|xq2` | test | an escaped pipe is part of the pattern |
<!-- naming-allowlist:end -->
<!-- naming-legacy:start -->
| Path | Why |
|---|---|
| `docs/history/**` | records |
<!-- naming-legacy:end -->
"""


class InternalNameTests(unittest.TestCase):
    """Issue #645: the internal check fails on a planted OfflineDaoc name and passes kept names and legacy paths."""

    def run_on(self, files, naming=NAMING):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            (root / "NAMING.md").write_text(naming, encoding="utf-8")
            for rel, text in files.items():
                (root / rel).parent.mkdir(parents=True, exist_ok=True)
                (root / rel).write_text(text, encoding="utf-8")
            return cb.check_internal(root, cb.load_naming(root / "NAMING.md"), sorted(files))

    def test_a_planted_namespace_fails(self):
        problems, _ = self.run_on({"src/Form.cs": "namespace OfflineDaoc.Launcher;\n",
                                   ".github/workflows/x.yml": "run: dotnet build source/tools/OfflineDaoc.Launcher\n"})
        self.assertEqual(sorted((p[0], p[1]) for p in problems), [(".github/workflows/x.yml", 1), ("src/Form.cs", 1)])

    def test_the_new_names_pass(self):
        problems, allowed = self.run_on({"src/Form.cs": "namespace DAoCLivingServer.Launcher; // DAoC-LivingServer\n"})
        self.assertEqual((problems, allowed), ([], []))

    def test_a_kept_name_passes_with_its_reason(self):
        problems, allowed = self.run_on({"x.csproj": "<AssemblyName>OfflineDaoc.ProgressImport</AssemblyName>\n"})
        self.assertEqual(problems, [])
        self.assertEqual([a[3] for a in allowed], ["installed games run the exe"])

    def test_a_kept_name_does_not_cover_another_on_the_same_line(self):
        problems, _ = self.run_on({"x.py": "copy('OfflineDaoc.ProgressImport.exe', 'OfflineDaoc.Launcher')\n"})
        self.assertEqual(len(problems), 1)

    def test_legacy_paths_are_skipped(self):
        problems, allowed = self.run_on({"docs/history/OLD.md": "source/tools/OfflineDaoc.Launcher\n"})
        self.assertEqual((problems, allowed), ([], []))

    def test_an_escaped_pipe_belongs_to_the_pattern(self):
        kept, _ = self.load(NAMING)
        self.assertEqual(kept[1][0].pattern, "xq1|xq2")

    def test_a_row_without_a_reason_or_pattern_is_refused(self):
        for bad in (NAMING.replace("installed games run the exe", ""),
                    NAMING.replace("`OfflineDaoc\\.ProgressImport\\b`", "OfflineDaoc")):
            with self.assertRaises(SystemExit):
                self.load(bad)

    def test_missing_markers_are_refused(self):
        with self.assertRaises(SystemExit):
            self.load("# Naming\n")

    def test_the_repository_passes(self):
        problems, _ = cb.check_internal()
        self.assertEqual(problems, [], "\n".join(f"{p[0]}:{p[1]}: {p[2]}" for p in problems))

    def load(self, text):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / "NAMING.md"
            path.write_text(text, encoding="utf-8")
            return cb.load_naming(path)


if __name__ == "__main__":
    unittest.main()
