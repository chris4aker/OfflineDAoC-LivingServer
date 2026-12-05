"""#1124: the server recognises Setup's write by its suggested XP ranges (LivingServerSettingsUpgrade.SetupPlayerXp and
SetupBotXp), which must be exactly the ranges the launcher's Setup path writes (SocialExpansionSettings.SuggestedPlayerXp
and SuggestedBotXp). If they drift, the one-time Setup repair would leave every installer world alone.

    python -m unittest discover -s source/tools/tests -v
"""
import re
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
SERVER = REPO / "source/server/GameServer/serverproperty/LivingServerSettingsUpgrade.cs"
LAUNCHER = REPO / "source/tools/DAoCLivingServer.Launcher/SocialExpansionSettings.cs"


def constant(path: Path, name: str) -> str:
    """A C# string constant's value, in either `const string A = "x";` or `const string A = "x", B = "y";` form."""
    found = re.findall(r'\b' + re.escape(name) + r'\s*=\s*"([^"]*)"', path.read_text(encoding="utf-8"))
    if len(found) != 1:
        raise AssertionError(f"{path.name}: expected one {name}, found {len(found)}")
    return found[0]


class SetupXpRanges(unittest.TestCase):
    def test_the_server_recognises_the_ranges_the_launcher_writes(self):
        self.assertEqual(constant(SERVER, "SetupPlayerXp"), constant(LAUNCHER, "SuggestedPlayerXp"))
        self.assertEqual(constant(SERVER, "SetupBotXp"), constant(LAUNCHER, "SuggestedBotXp"))

    def test_the_ranges_are_found_and_not_empty(self):
        for path, name in ((SERVER, "SetupPlayerXp"), (SERVER, "SetupBotXp"), (LAUNCHER, "SuggestedPlayerXp"), (LAUNCHER, "SuggestedBotXp")):
            self.assertRegex(constant(path, name), r"^\d+-\d+:[\d.]+(;\d+-\d+:[\d.]+)*$", name)


if __name__ == "__main__":
    unittest.main()
