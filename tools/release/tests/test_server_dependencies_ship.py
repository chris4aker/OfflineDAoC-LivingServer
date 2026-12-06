"""#873: the OpenTelemetry assemblies GameServer.dll is built against ship with every server build.

A server build package ships GameServer.dll and core/; an installed game keeps every other assembly of its base release.
OpenTelemetry moved to 1.20.1 while installs kept 0.37's 1.15.0, and MetricsEnabled=true stopped the server at start.
These checks keep the four lists in step: the packages GameServer.csproj references, the OpenTelemetry files the base
release carries, the package step in build-and-test.yml, and the core files of both installers.

Only OpenTelemetry assemblies are covered, not their transitive Microsoft.Extensions.* dependencies: at 1.20.1 those bind
from what installs already carry (checked by hand on a Linux/Wine 1.2.2 install, 2026-11-30). Check them again at the
next OpenTelemetry bump. MySqlConnector (CoreDatabase) has the same gap: see its follow-up issue.
"""
import re
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
BASELINE = REPO / "source/tools/release-baselines/0.37/0.37b-package.sha256"


def _otel(names):
    return {n for n in names if n.startswith("OpenTelemetry")}


def csproj_packages():
    text = (REPO / "source/server/GameServer/GameServer.csproj").read_text(encoding="utf-8")
    return {m + ".dll" for m in re.findall(r'<PackageReference Include="([^"]+)"', text)}


def baseline_server_files():
    names = set()
    for line in BASELINE.read_text(encoding="utf-8").splitlines():
        parts = line.split(None, 1)
        if len(parts) == 2 and parts[1].startswith(("runtime/server/", "runtime/server/win-x64/")):
            rest = parts[1][len("runtime/server/"):]
            names.add(rest.split("/")[-1])
    return names


def powershell_core_files():
    text = (REPO / "tools/fork-build/fork-build-common.ps1").read_text(encoding="utf-8")
    block = re.search(r"\$Script:CoreFiles = @\((.*?)\)", text, re.S).group(1)
    return set(re.findall(r"'([^']+)'", block))


def linux_core_files():
    text = (REPO / "linux/install_living_server.py").read_text(encoding="utf-8")
    block = re.search(r"^CORE_FILES = \[(.*?)\]", text, re.S | re.M).group(1)
    return set(re.findall(r'"([^"]+)"', block))


def packaged_files():
    text = (REPO / ".github/workflows/build-and-test.yml").read_text(encoding="utf-8")
    block = re.search(r"\$otel = @\((.*?)\)", text, re.S).group(1)
    return set(re.findall(r'"([^"]+)"', block))


class ServerDependenciesShip(unittest.TestCase):
    def test_every_referenced_opentelemetry_package_ships(self):
        for name in sorted(_otel(csproj_packages())):
            with self.subTest(name=name):
                self.assertIn(name, packaged_files(), "build-and-test.yml packages it into core/")
                self.assertIn(name, powershell_core_files(), "install-server-build.ps1 installs it")
                self.assertIn(name, linux_core_files(), "install_living_server.py installs it")

    def test_every_opentelemetry_file_installs_carry_is_replaced(self):
        # A base-release copy left behind would be an older version beside a GameServer.dll built against the new one.
        carried = _otel(baseline_server_files())
        self.assertTrue(carried, "the 0.37 baseline lists the OpenTelemetry files installs carry")
        self.assertEqual(carried - packaged_files(), set())
        self.assertEqual(carried - powershell_core_files(), set())
        self.assertEqual(carried - linux_core_files(), set())

    def test_both_installers_list_the_same_core_files(self):
        self.assertEqual(powershell_core_files(), linux_core_files())


if __name__ == "__main__":
    unittest.main()
