"""Issue #618: the source/tools checkers CI runs, each shown failing on a planted defect and passing without it. The
epic encounter catalog's is in test_check.py (tools/check.py, issue #615), the CI glue's in test_ci_test_results.py.

    python3 -m unittest discover -s source/tools/tests -v
"""
import contextlib
import hashlib
import io
import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

HERE = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(HERE))
import make_command_reference as reference  # noqa: E402


class CommandReferenceCheck(unittest.TestCase):
    """make_command_reference.py --check: ALL SERVER COMMANDS.txt must be what the registrations render to."""

    def test_an_up_to_date_file_passes_and_a_stale_or_missing_one_fails(self):
        text = reference.render(reference.commands())
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp) / "ALL SERVER COMMANDS.txt"
            with mock.patch.object(reference, "OUT", out), mock.patch.object(reference, "commands", return_value=reference.commands()), \
                    mock.patch.object(sys, "argv", ["make_command_reference.py", "--check"]), \
                    contextlib.redirect_stderr(io.StringIO()):
                out.write_bytes(text.replace("\n", "\r\n").encode("utf-8"))
                self.assertEqual(reference.main(), 0)
                out.write_text(text.replace("/hire", "/hyre", 1), encoding="utf-8")
                self.assertEqual(reference.main(), 1)
                out.unlink()
                self.assertEqual(reference.main(), 1)


    def test_a_stale_player_copy_or_patch_entry_fails_and_writing_fixes_both(self):
        """#847: the game folder's copy (base-docs) and its content-patches.json entry follow the file."""
        text = reference.render(reference.commands())
        data = text.replace("\n", "\r\n").encode("utf-8")
        with tempfile.TemporaryDirectory() as tmp:
            out, copy, patches = Path(tmp) / "ALL SERVER COMMANDS.txt", Path(tmp) / "base-docs" / "ALL SERVER COMMANDS.txt", Path(tmp) / "content-patches.json"
            copy.parent.mkdir()
            entry = {"Path": "ALL SERVER COMMANDS.txt", "Released": "r", "Fixed": "x", "Size": 1, "File": "base-docs/ALL SERVER COMMANDS.txt"}
            patches.write_text(json.dumps([{"Path": "other"}, entry], indent=1) + "\n", encoding="utf-8")
            commands = reference.commands()
            with mock.patch.object(reference, "OUT", out), mock.patch.object(reference, "PLAYER_COPY", copy), \
                    mock.patch.object(reference, "PATCHES", patches), mock.patch.object(reference, "commands", return_value=commands), \
                    contextlib.redirect_stderr(io.StringIO()), contextlib.redirect_stdout(io.StringIO()):
                out.write_bytes(data)
                copy.write_bytes(data)
                with mock.patch.object(sys, "argv", ["make_command_reference.py", "--check"]):
                    self.assertEqual(reference.main(), 1, "the entry's hash is stale")
                copy.write_bytes(b"OFFLINE DAOC 0.3 - SERVER COMMAND REFERENCE\r\n")
                with mock.patch.object(sys, "argv", ["make_command_reference.py"]):
                    self.assertEqual(reference.main(), 0)
                written = json.loads(patches.read_text(encoding="utf-8"))
                self.assertEqual(written[1]["Fixed"], hashlib.sha256(data).hexdigest())
                self.assertEqual(written[1]["Size"], len(data))
                self.assertEqual(written[0], {"Path": "other"})
                self.assertEqual(copy.read_bytes(), data)
                with mock.patch.object(sys, "argv", ["make_command_reference.py", "--check"]):
                    self.assertEqual(reference.main(), 0)
                    copy.write_bytes(data.replace(b"LIVING SERVER", b"OFFLINE DAOC", 1))
                    self.assertEqual(reference.main(), 1, "the player's copy is stale")

if __name__ == "__main__":
    unittest.main()
