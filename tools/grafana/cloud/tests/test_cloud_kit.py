"""Tests for the Grafana Cloud kit (issues #649, #651): detect and the env check on all four paths, the install dry run,
the Alloy configs (portable, privacy, the generated row filter's labels), and the PowerShell scripts when pwsh is present.

    python3 -m unittest discover -s tools/grafana/cloud/tests
    ALLOY_BIN=/path/to/alloy python3 -m unittest discover -s tools/grafana/cloud/tests   # also runs a real Alloy
    PWSH_BIN=/path/to/pwsh ...                                                            # also parses and runs the .ps1
"""
from __future__ import annotations

import json
import os
import re
import shutil
import socket
import stat
import subprocess
import tempfile
import time
import unittest
import sys
import urllib.request
from pathlib import Path

KIT = Path(__file__).resolve().parents[1]
REPO = KIT.parents[2]
sys.path.insert(0, str(KIT.parent))
import kit as grafana_kit  # noqa: E402

REQUIRED = ["PROM_URL", "PROM_USERNAME", "LOKI_URL", "LOKI_USERNAME", "LOKI_PASSWORD", "OFFLINEDAOC_LOGS",
            "OFFLINEDAOC_INSTANCE"]
# #651: kit 1's names, still read for one release (run-alloy.sh, run-alloy.ps1, detect.sh, detect.ps1).
ALIASES = {"LOKI_URL": "GC_LOKI_URL", "LOKI_USERNAME": "GC_LOKI_USER", "LOKI_PASSWORD": "GC_TOKEN",
           "PROM_URL": "GC_PROM_URL", "PROM_USERNAME": "GC_PROM_USER", "OFFLINEDAOC_LOGS": "LS_LOG_DIR",
           "OFFLINEDAOC_INSTANCE": "LS_INSTANCE", "OFFLINEDAOC_TZ": "LS_TZ", "OFFLINEDAOC_JOB": "LS_JOB",
           "OFFLINEDAOC_ALLOY_ADDR": "LS_ALLOY_ADDR"}
SECRET = "glc_THIS_MUST_NEVER_BE_PRINTED"
_FILTER = None


def generated_filter() -> str:
    """The log filter the install copies (tools/grafana/alloy/config.alloy), built from this checkout's code: the
    committed copy lags a pull request's code (#817)."""
    global _FILTER
    if _FILTER is None:
        _FILTER = grafana_kit.Kit(REPO).alloy_config()
    return _FILTER
# Values in the fixture that must never reach Loki: a player's and a bot's name, chat text, a Windows user folder, an IP.
PRIVATE = ["Testplayer", "Testaccount", "Aelwynbot", "Knights", "secret words", "player1", "192.168.1.20", "10.0.0.5",
           "C:\\Users", "boom", "Bot.cs", "mill", "dark"]


def _stub(folder: Path, name: str, body: str) -> None:
    p = folder / name
    p.write_text("#!/bin/sh\n" + body + "\n")
    p.chmod(p.stat().st_mode | stat.S_IEXEC)


class DetectLinux(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.home = self.tmp / "home"
        self.logs = self.home / "OfflineDAoC" / "LivingServer" / "runtime" / "server" / "logs"
        self.logs.mkdir(parents=True)
        (self.logs / "server.log").write_text("")
        self.stub = self.tmp / "stub"
        self.stub.mkdir()
        # A quiet PC by default: no services, no processes, nothing listening.
        _stub(self.stub, "systemctl", 'echo inactive; exit 3')
        _stub(self.stub, "pgrep", 'exit 1')
        _stub(self.stub, "ss", 'exit 0')
        _stub(self.stub, "timedatectl", 'echo America/New_York')
        # The system tools, minus any collector this PC has installed, so a dev or CI box with Alloy
        # still looks like a quiet PC.
        self.sysbin = self.tmp / "sysbin"
        self.sysbin.mkdir()
        for folder in ("/usr/local/bin", "/usr/bin", "/bin"):
            for tool in Path(folder).iterdir() if Path(folder).is_dir() else []:
                if tool.name in ("alloy", "grafana-agent", "grafana-agent-flow") or os.path.lexists(self.sysbin / tool.name):
                    continue  # lexists: a broken link from an earlier folder (usr-merge /bin) counts as taken
                (self.sysbin / tool.name).symlink_to(tool)

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def detect(self, *args: str) -> dict:
        env = {"HOME": str(self.home), "PATH": f"{self.stub}:{self.sysbin}"}
        out = subprocess.run(["bash", str(KIT / "detect.sh"), *args], env=env, capture_output=True, text=True, check=True)
        return json.loads(out.stdout)

    def write_env(self, complete: bool, old_names: bool = False) -> Path:
        home = self.home / ".local" / "share" / "livingserver-monitoring"
        home.mkdir(parents=True, exist_ok=True)
        name = (lambda k: ALIASES[k]) if old_names else (lambda k: k)
        lines = [f"{name(k)}={SECRET if k == 'LOKI_PASSWORD' else 'x'}" for k in REQUIRED
                 if complete or k != "LOKI_PASSWORD"]
        env = home / "monitoring.env"
        env.write_text("\n".join(lines) + "\n")
        env.chmod(0o600)
        return env

    def test_path_a_new_account_no_alloy(self):
        r = self.detect("--has-account", "no")
        self.assertEqual(r["path"], "A")
        self.assertEqual(r["logs_dirs"], [str(self.logs)])
        self.assertEqual(r["timezone"], "America/New_York")
        self.assertEqual(r["next"], "user_credentials")
        self.assertEqual(r["env"]["missing_keys"], REQUIRED)
        self.assertEqual(r["free_port"], 12347)

    def test_path_b_new_account_system_alloy(self):
        _stub(self.stub, "systemctl", 'case "$*" in *"is-active alloy.service"*) echo active;; *) echo inactive; exit 3;; esac')
        r = self.detect("--has-account", "no")
        self.assertTrue(r["alloy"]["system_service_active"])
        self.assertEqual(r["path"], "B")

    def test_path_c_existing_account_no_alloy(self):
        self.write_env(complete=True)
        r = self.detect("--has-account", "yes")
        self.assertEqual(r["path"], "C")
        self.assertEqual(r["next"], "install")
        self.assertEqual(r["env"]["missing_keys"], [])

    def test_path_d_existing_account_legacy_agent(self):
        _stub(self.stub, "grafana-agent", 'exit 0')
        r = self.detect("--has-account", "yes")
        self.assertTrue(r["grafana_agent"]["installed"])
        self.assertEqual(r["path"], "D")

    def test_unknown_account_asks(self):
        r = self.detect()
        self.assertIsNone(r["path"])
        self.assertEqual(r["next"], "ask_has_account")

    def test_no_logs_asks_for_folder(self):
        shutil.rmtree(self.home / "OfflineDAoC")
        self.assertEqual(self.detect("--has-account", "no")["next"], "ask_logs_folder")

    def test_port_in_use_is_skipped(self):
        _stub(self.stub, "ss", 'echo "LISTEN 0 4096 127.0.0.1:12347 0.0.0.0:*"')
        self.assertEqual(self.detect()["free_port"], 12348)

    def test_running_kit_goes_to_verify(self):
        _stub(self.stub, "systemctl", 'case "$*" in *"--user is-active livingserver-alloy.service"*) echo active;; *) echo inactive; exit 3;; esac')
        self.assertEqual(self.detect("--has-account", "yes")["next"], "verify")

    def test_check_env_never_prints_values(self):
        env = self.write_env(complete=False)
        bad = subprocess.run(["bash", str(KIT / "detect.sh"), "--check-env", str(env)], capture_output=True, text=True)
        self.assertEqual(bad.returncode, 1)
        self.assertIn("LOKI_PASSWORD", bad.stderr)
        env = self.write_env(complete=True)
        ok = subprocess.run(["bash", str(KIT / "detect.sh"), "--check-env", str(env)], capture_output=True, text=True)
        self.assertEqual(ok.returncode, 0, ok.stderr)
        self.assertNotIn(SECRET, ok.stdout + ok.stderr)
        self.assertNotIn(SECRET, json.dumps(self.detect("--has-account", "yes")))

    def test_check_env_takes_kit_1_names_for_one_release(self):
        env = self.write_env(complete=True, old_names=True)
        ok = subprocess.run(["bash", str(KIT / "detect.sh"), "--check-env", str(env)], capture_output=True, text=True)
        self.assertEqual(ok.returncode, 0, ok.stderr)
        env = self.write_env(complete=False, old_names=True)
        bad = subprocess.run(["bash", str(KIT / "detect.sh"), "--check-env", str(env)], capture_output=True, text=True)
        self.assertEqual(bad.returncode, 1)
        self.assertIn("LOKI_PASSWORD", bad.stderr)


class RunAlloyNames(unittest.TestCase):
    """run-alloy.sh maps kit 1's names onto the new ones (#651), a new name winning, before Alloy starts."""

    def run_alloy_env(self, given: dict) -> dict:
        tmp = Path(tempfile.mkdtemp())
        try:
            (tmp / "bin").mkdir()
            shutil.copy(KIT / "run-alloy.sh", tmp / "run-alloy.sh")
            _stub(tmp / "bin", "alloy", 'env; echo "ARGS $*"')
            out = subprocess.run(["bash", str(tmp / "run-alloy.sh")], env={"PATH": "/usr/bin:/bin", **given},
                                 capture_output=True, text=True, check=True).stdout
            return dict(line.split("=", 1) for line in out.splitlines() if "=" in line and not line.startswith("ARGS"))
        finally:
            shutil.rmtree(tmp, ignore_errors=True)

    def test_old_names_fill_new_ones(self):
        old = {v: f"value-{k}" for k, v in ALIASES.items() if k not in ("LOKI_URL", "OFFLINEDAOC_ALLOY_ADDR")}
        old.update(GC_LOKI_URL="https://logs.example/loki/api/v1/push", LS_ALLOY_ADDR="127.0.0.1:12399")
        env = self.run_alloy_env(old)
        for new, was in ALIASES.items():
            self.assertEqual(env.get(new), old[was], new)
        self.assertEqual(env["PROM_PASSWORD"], old["GC_TOKEN"], "one Cloud token for Loki and Prometheus")

    def test_new_name_wins_and_push_path_added(self):
        env = self.run_alloy_env({"LOKI_URL": "https://logs.example", "GC_LOKI_URL": "https://old.example",
                                  "LOKI_PASSWORD": "a", "PROM_PASSWORD": "b"})
        self.assertEqual(env["LOKI_URL"], "https://logs.example/loki/api/v1/push")
        self.assertEqual(env["PROM_PASSWORD"], "b")
        self.assertEqual(env["OFFLINEDAOC_ALLOY_ADDR"], "127.0.0.1:12347")


# What `alloy convert` wrote for a static-mode agent config with a Bearer remote_write, a /var/log scrape, a journal
# scrape and basic-auth Loki (Alloy 1.22.0, 2026-12-14); the tokens are fake. POSITIONS is replaced per test.
CONVERTED_FIXTURE = """prometheus.remote_write "metrics_x" {
	endpoint {
		url  = "https://prom.example/api/prom/push"

		authorization {
			type        = "Bearer"
			credentials = "glc_AAAASECRET1"
		}
	}
}

loki.source.file "logs_default_varlog" {
	targets = [{
		__address__ = "localhost",
		__path__    = "/var/log/*log",
	}]
	forward_to = [loki.write.logs_default.receiver]
	legacy_positions_file = "POSITIONS"
}

loki.source.journal "logs_default_journal" {
	max_age    = "12h0m0s"
	forward_to = [loki.write.logs_default.receiver]
}

loki.write "logs_default" {
	endpoint {
		url = "https://logs.example/loki/api/v1/push"
		headers = {
			"Authorization" = "Bearer glc_AAAASECRET2",
		}
		basic_auth {
			username = "123456"
			password = "glc_AAAASECRET4"
		}
	}
}
"""
CONVERTED_NO_SYSTEM_LOGS = """prometheus.remote_write "metrics_x" {
	endpoint {
		url = "https://prom.example/api/prom/push"
	}
}
"""
GRAFANA_FPR = "B53AE77BADB630A683046005963FA27710458545"


class MigrateAgent(unittest.TestCase):
    """migrate-agent-to-alloy.sh (#650), every phase but verify, against stubbed systemctl, apt, gpg, curl and alloy: no
    root, no real service or package is touched. MIGRATE_TEST_AS_ROOT stands in for sudo; an `install` stub drops
    -o/-g so files can be written without root."""

    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.stub = self.tmp / "stub"
        self.stub.mkdir()
        self.calls = self.tmp / "calls.log"
        log = f'echo "$(basename "$0") $*" >> "{self.calls}"'
        _stub(self.stub, "systemctl", log + '\n'
              'case "$*" in\n'
              '  "is-active --quiet alloy") [ "$EXISTING_ALLOY" = yes ];;\n'
              '  "is-active alloy") [ "$ALLOY_STARTS" = yes ] && { echo active; exit 0; }; echo failed; exit 3;;\n'
              '  "enable --now alloy") [ "$ALLOY_ENABLE_FAILS" != yes ];;\n'
              '  "cat grafana-agent") [ "$NO_AGENT_UNIT" != yes ];;\n'
              '  *) exit 0;;\n'
              'esac')
        _stub(self.stub, "alloy", log + '\n'
              'case "$1" in convert)\n'
              '  for a in "$@"; do case "$a" in --output=*) out="${a#--output=}";; --report=*) rep="${a#--report=}";; esac; done\n'
              '  cp "$CONVERTED" "$out"; cp "$REPORT" "$rep";; esac; exit 0')
        _stub(self.stub, "install", 'args=""; skip=0\n'
              'for a in "$@"; do if [ $skip = 1 ]; then skip=0; continue; fi\n'
              '  case "$a" in -o|-g) skip=1;; *) args="$args \'$a\'";; esac; done\n'
              'eval exec /usr/bin/install $args')
        for tool in ("usermod", "gpasswd", "apt-get", "apt-mark", "sleep"):
            _stub(self.stub, tool, log + "; exit 0")
        _stub(self.stub, "id", 'case "$*" in "-nG alloy") echo alloy;; *) exec /usr/bin/id "$@";; esac')
        _stub(self.stub, "apt-cache", log + '; echo " alloy | ${MADISON_VERSION:-1.22.0}-1 | https://apt.grafana.com stable/main amd64 Packages"')
        _stub(self.stub, "curl", log + '; for a in "$@"; do last="$a"; prev="$a"; done; '
              'while [ $# -gt 0 ]; do [ "$1" = -o ] && { echo KEY > "$2"; exit 0; }; shift; done; exit 0')
        _stub(self.stub, "gpg", 'case "$*" in *--show-keys*) echo "fpr:::::::::$GPG_FPR:";; *--dearmor*) cat;; esac')
        self.agent = self.tmp / "grafana-agent.yaml"
        self.agent.write_text("server:\n  log_level: info\nlogs:\n  positions_directory: /nonexistent\n"
                              "  configs:\n  - name: game\n    clients:\n    - basic_auth: {password: glc_AAAASECRET5}\n"
                              "      credentials: glc_AAAASECRET3\n")
        self.positions = self.tmp / "agent-positions.yml"
        self.positions.write_text("positions: {}\n")
        self.converted = self.tmp / "converted.alloy"
        self.converted.write_text(CONVERTED_FIXTURE.replace("POSITIONS", str(self.positions)))
        self.report = self.tmp / "report.txt"
        self.report.write_text("(Info) Converted 1 remote_write[s]\n(Warning) Please review your agent command line flags\n")
        self.etc = self.tmp / "etc"
        (self.etc / "alloy").mkdir(parents=True)
        (self.etc / "apt" / "sources.list.d").mkdir(parents=True)
        self.alloy_config = self.etc / "alloy" / "config.alloy"
        self.alloy_config.write_text('logging { level = "warn" }\n')  # the package's default: it validates
        self.alloy_defaults = self.etc / "alloy-defaults"
        self.alloy_defaults.write_text('CUSTOM_ARGS=""\n')
        self.review = self.tmp / "home" / ".local" / "share" / "livingserver-monitoring" / "alloy-review"
        self.pins = self.tmp / "pins.json"
        self.pins.write_text((KIT / "pins.json").read_text())

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def run_phase(self, *args, **extra):
        env = {"PATH": f"{self.stub}:/usr/bin:/bin", "HOME": str(self.tmp / "home"), "MIGRATE_TEST_AS_ROOT": "1",
               "AGENT_CONFIG": str(self.agent), "ALLOY_CONFIG": str(self.alloy_config),
               "ALLOY_DEFAULTS": str(self.alloy_defaults), "ALLOY_STATE_DIR": str(self.tmp / "alloy-state"),
               "BACKUP_ROOT": str(self.tmp / "backups"), "AGENT_STATE_DIR": str(self.tmp / "no-state"),
               "APT_DIR": str(self.etc / "apt"), "POLICY_RC": str(self.tmp / "policy-rc.d"), "PINS_FILE": str(self.pins),
               "REVIEW_DIR": str(self.review), "CONVERTED": str(self.converted), "REPORT": str(self.report),
               "ALLOY_STARTS": "yes", "GPG_FPR": GRAFANA_FPR, **extra}
        return subprocess.run(["bash", str(KIT / "migrate-agent-to-alloy.sh"), *args], env=env,
                              capture_output=True, text=True)

    def calls_of(self, tool: str) -> list[str]:
        if not self.calls.exists():
            return []
        return [ln for ln in self.calls.read_text().splitlines() if ln.startswith(tool + " ")]

    def converted_ready(self, **extra):
        """backup and convert, as a player would run them before cutover."""
        for phase in ("backup", "convert"):
            r = self.run_phase(phase, **extra)
            self.assertEqual(r.returncode, 0, phase + ": " + r.stdout + r.stderr)
        self.calls.unlink(missing_ok=True)

    def assert_agent_back(self):
        sc = self.calls_of("systemctl")
        self.assertIn("systemctl enable --now grafana-agent", sc)
        self.assertGreater(sc.index("systemctl enable --now grafana-agent"), sc.index("systemctl stop grafana-agent"))

    # ---- shape --------------------------------------------------------------------------------------------------
    def test_script_parses(self):
        r = subprocess.run(["bash", "-n", str(KIT / "migrate-agent-to-alloy.sh")], capture_output=True, text=True)
        self.assertEqual(r.returncode, 0, r.stderr)
        if shutil.which("shellcheck"):
            r = subprocess.run(["shellcheck", "-S", "error", str(KIT / "migrate-agent-to-alloy.sh")], capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stdout)

    @unittest.skipIf(os.geteuid() == 0, "running as root: the sudo check can't refuse")
    def test_needs_root(self):
        r = subprocess.run(["bash", str(KIT / "migrate-agent-to-alloy.sh"), "rollback"],
                           env={"PATH": "/usr/bin:/bin"}, capture_output=True, text=True)
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("run with sudo", r.stderr)

    # ---- backup and install ---------------------------------------------------------------------------------------
    def test_backup_copies_and_checksums_the_agent_config(self):
        r = self.run_phase("backup")
        self.assertEqual(r.returncode, 0, r.stderr)
        backups = list((self.tmp / "backups").iterdir())
        self.assertEqual(len(backups), 1)
        self.assertEqual((backups[0] / "grafana-agent.yaml").read_text(), self.agent.read_text())
        self.assertIn("grafana-agent.yaml", (backups[0] / "SHA256SUMS").read_text())
        self.assertEqual(stat.S_IMODE(backups[0].stat().st_mode), 0o700)
        self.assertEqual((backups[0] / "alloy-before" / "config.alloy").read_text(), self.alloy_config.read_text())

    def test_install_uses_the_pinned_version(self):
        self.pins.write_text(json.dumps({"alloy": {"version": "9.8.7"}}))
        self.assertEqual(self.run_phase("backup").returncode, 0)
        r = self.run_phase("install", MADISON_VERSION="9.8.7")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("apt-get install -y alloy=9.8.7-1", self.calls_of("apt-get"))

    def test_install_fails_without_a_readable_pin(self):
        self.pins.write_text("{}")
        self.assertEqual(self.run_phase("backup").returncode, 0)
        r = self.run_phase("install")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("pins.json", r.stderr)
        self.assertEqual(self.calls_of("apt-get"), [])

    def test_install_checks_the_key_fingerprint(self):
        self.assertEqual(self.run_phase("backup").returncode, 0)
        r = self.run_phase("install", GPG_FPR="0" * 40)
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("fingerprint", r.stderr)
        self.assertFalse((self.etc / "apt" / "keyrings" / "grafana.gpg").exists())
        self.assertFalse((self.etc / "apt" / "sources.list.d" / "grafana.list").exists())

    def test_install_keeps_an_existing_grafana_source_and_policy_rc(self):
        existing = self.etc / "apt" / "sources.list.d" / "grafana-agent.list"
        existing.write_text("deb [signed-by=/usr/share/keyrings/grafana.key] https://apt.grafana.com stable main\n")
        policy = self.tmp / "policy-rc.d"
        policy.write_text("#!/bin/sh\nexit 0\n")
        self.assertEqual(self.run_phase("backup").returncode, 0)
        r = self.run_phase("install")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertFalse((self.etc / "apt" / "sources.list.d" / "grafana.list").exists(), "no second, clashing source")
        self.assertEqual(self.calls_of("curl"), [], "the configured key is used, nothing fetched")
        self.assertEqual(policy.read_text(), "#!/bin/sh\nexit 0\n", "the image's own policy-rc.d is put back")

    def test_install_and_convert_refuse_a_running_alloy(self):
        self.assertEqual(self.run_phase("backup").returncode, 0)
        for phase in ("install", "convert"):
            r = self.run_phase(phase, EXISTING_ALLOY="yes")
            self.assertNotEqual(r.returncode, 0, phase)
            self.assertIn("CONFIRM_EXISTING_ALLOY=yes", r.stderr)
        self.assertNotIn("systemctl stop alloy", self.calls_of("systemctl"))
        self.assertEqual(self.alloy_config.read_text(), 'logging { level = "warn" }\n')

    # ---- convert -------------------------------------------------------------------------------------------------
    def test_convert_review_copies_are_private_and_redacted(self):
        self.converted_ready()
        self.assertEqual(stat.S_IMODE(self.review.stat().st_mode), 0o700)
        files = sorted(self.review.iterdir())
        self.assertTrue(files)
        for f in files:
            self.assertEqual(stat.S_IMODE(f.stat().st_mode), 0o600, f.name)
            self.assertNotIn("glc_", f.read_text(), f.name)
            self.assertNotIn("123456", f.read_text(), f.name)
        self.assertIn("legacy-positions", self.alloy_config.read_text())
        self.assertIn("--server.http.listen-addr=127.0.0.1:12346", self.alloy_defaults.read_text())

    def test_convert_doesnt_copy_positions_yet_and_keeps_the_first_original(self):
        self.converted_ready()
        self.assertFalse((self.tmp / "alloy-state" / "legacy-positions" / self.positions.name).exists())
        before = next((self.tmp / "backups").iterdir()) / "alloy-before" / "config.alloy"
        self.assertEqual(before.read_text(), 'logging { level = "warn" }\n')
        self.assertEqual(self.run_phase("convert").returncode, 0)
        self.assertEqual(before.read_text(), 'logging { level = "warn" }\n', "a second convert keeps the original")

    def test_convert_reports_dropped_parts(self):
        self.report.write_text("(Error) unsupported integration\n(Warning) flags\n")
        self.assertEqual(self.run_phase("backup").returncode, 0)
        r = self.run_phase("convert")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("1 error(s), 1 warning(s)", r.stdout)

    # ---- cutover -------------------------------------------------------------------------------------------------
    def test_cutover_stops_the_agent_then_copies_positions_then_starts_alloy(self):
        self.converted_ready()
        self.positions.write_text("positions: {late: 42}\n")  # the agent kept shipping between convert and cutover
        r = self.run_phase("cutover", KEEP_VARLOG="yes")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        sc = self.calls_of("systemctl")
        self.assertLess(sc.index("systemctl stop grafana-agent"), sc.index("systemctl enable --now alloy"))
        self.assertIn("systemctl disable grafana-agent", sc)
        copied = self.tmp / "alloy-state" / "legacy-positions" / self.positions.name
        self.assertEqual(copied.read_text(), "positions: {late: 42}\n")

    def test_cutover_refuses_without_backup_or_convert(self):
        r = self.run_phase("cutover", KEEP_VARLOG="yes")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("backup", r.stderr)
        self.assertEqual(self.run_phase("backup").returncode, 0)
        r = self.run_phase("cutover", KEEP_VARLOG="yes")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("run 'convert' first", r.stderr)
        self.assertFalse([c for c in self.calls_of("systemctl") if " stop " in c or " enable " in c], "nothing stopped")

    def test_cutover_refuses_a_config_changed_since_convert(self):
        self.converted_ready()
        self.alloy_config.write_text('logging { level = "warn" }\n')
        r = self.run_phase("cutover", KEEP_VARLOG="yes")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("changed since convert", r.stderr)
        self.assertNotIn("systemctl stop grafana-agent", self.calls_of("systemctl"))

    def test_failed_alloy_enable_rolls_back(self):
        self.converted_ready()
        r = self.run_phase("cutover", KEEP_VARLOG="yes", ALLOY_ENABLE_FAILS="yes")
        self.assertNotEqual(r.returncode, 0)
        self.assert_agent_back()
        self.assertIn("rolling back", r.stderr)

    def test_failed_alloy_start_rolls_back(self):
        self.converted_ready()
        r = self.run_phase("cutover", KEEP_VARLOG="yes", ALLOY_STARTS="no")
        self.assertNotEqual(r.returncode, 0)
        self.assert_agent_back()
        self.assertIn("systemctl disable --now alloy", self.calls_of("systemctl"))

    def test_system_logs_are_the_players_choice(self):
        listed = self.run_phase("varlog", str(self.converted))
        self.assertEqual(listed.stdout.splitlines(), ["/var/log/*log", "systemd journal"])
        self.converted_ready()
        refused = self.run_phase("cutover")
        self.assertNotEqual(refused.returncode, 0)
        self.assertIn("KEEP_VARLOG=yes", refused.stderr)
        self.assertEqual(self.calls_of("systemctl"), [], "nothing is stopped before the player decides")
        self.assertEqual(self.calls_of("usermod"), [])
        kept = self.run_phase("cutover", KEEP_VARLOG="yes")
        self.assertEqual(kept.returncode, 0, kept.stderr)
        self.assertEqual(self.calls_of("usermod"), ["usermod -aG adm alloy"], "adm only once the player keeps /var/log")

    def test_the_journal_alone_is_gated_too(self):
        self.converted.write_text(CONVERTED_NO_SYSTEM_LOGS + '\nloki.source.journal "j" {\n\tforward_to = []\n}\n')
        self.converted_ready()
        r = self.run_phase("cutover")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("systemd journal", r.stderr)
        self.assertEqual(self.run_phase("cutover", KEEP_VARLOG="yes").returncode, 0)
        self.assertEqual(self.calls_of("usermod"), [], "the journal needs no adm")

    def test_no_system_logs_no_gate_no_adm(self):
        self.converted.write_text(CONVERTED_NO_SYSTEM_LOGS)
        self.converted_ready()
        r = self.run_phase("cutover")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertEqual(self.calls_of("usermod"), [])

    def test_convert_errors_need_the_players_ok(self):
        self.converted.write_text(CONVERTED_NO_SYSTEM_LOGS)
        self.report.write_text("(Error) unsupported integration\n")
        self.converted_ready()
        r = self.run_phase("cutover")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("ACCEPT_CONVERT_ERRORS=yes", r.stderr)
        self.assertEqual(self.run_phase("cutover", ACCEPT_CONVERT_ERRORS="yes").returncode, 0)

    # ---- rollback ------------------------------------------------------------------------------------------------
    def test_rollback_brings_the_agent_back_and_undoes_adm(self):
        self.converted_ready()
        self.assertEqual(self.run_phase("cutover", KEEP_VARLOG="yes").returncode, 0)
        r = self.run_phase("rollback")
        self.assertEqual(r.returncode, 0, r.stderr)
        sc = self.calls_of("systemctl")
        self.assertLess(sc.index("systemctl disable --now alloy"), sc.index("systemctl enable --now grafana-agent"))
        self.assertEqual(self.calls_of("gpasswd"), ["gpasswd -d alloy adm"])
        self.assertIn("Left in place", r.stdout)

    def test_rollback_needs_the_agent_unit(self):
        r = self.run_phase("rollback", NO_AGENT_UNIT="yes")
        self.assertNotEqual(r.returncode, 0)
        self.assertNotIn("Rolled back", r.stdout)
        self.assertNotIn("systemctl disable --now alloy", self.calls_of("systemctl"))

    # ---- redaction -----------------------------------------------------------------------------------------------
    def test_redaction(self):
        script = KIT / "migrate-agent-to-alloy.sh"
        sample = ('password: glc_AAAASECRET5\nurl: https://123:glc_AAAASECRET6@logs.example/push\n  token = "abc"\n'
                  '      credentials = "glc_AAAASECRET1"\n      "Authorization" = "Bearer glc_AAAASECRET2",\n'
                  '  credentials: glc_AAAASECRET3\n  secret_key: s3cr3t\n  client_secret: xyz\n'
                  '  headers: {X-Scope: "Bearer tok123"}\n  note = "stray glc_AAAASECRET7 here"\n'
                  '  authorization {\n  username = "123456"\n  credentials: plainpass77\n')
        r = subprocess.run(["bash", "-c", f'source <(sed -n "/^redact()/,/^}}/p" "{script}"); redact'],
                           input=sample, capture_output=True, text=True)
        self.assertEqual(r.returncode, 0, r.stderr)
        for secret in ("glc_", "abc", "s3cr3t", "xyz", "tok123", "123456", "plainpass77"):
            self.assertNotIn(secret, r.stdout)
        self.assertIn("authorization {", r.stdout, "a block opener stays readable")


class InstallDryRun(unittest.TestCase):
    def test_dry_run_changes_nothing_and_writes_a_user_unit(self):
        tmp = Path(tempfile.mkdtemp())
        try:
            env = {"HOME": str(tmp), "PATH": "/usr/bin:/bin", "USER": "player"}
            out = subprocess.run(["bash", str(KIT / "install.sh"), "--dry-run", "--port", "12350"], env=env,
                                 capture_output=True, text=True, check=True).stdout
            self.assertEqual(list(tmp.iterdir()), [], "a dry run must not create files")
            self.assertIn("systemctl --user enable livingserver-alloy.service", out)
            self.assertIn("systemctl --user restart livingserver-alloy.service", out)
            self.assertRegex(out, r"ExecStart=/bin/bash \"[^\"]+/run-alloy.sh\"")
            self.assertIn("EnvironmentFile=", out)
            self.assertNotIn("sudo", out)
            self.assertNotIn("/etc/", out)
        finally:
            shutil.rmtree(tmp, ignore_errors=True)

    def test_pins_are_release_hashes(self):
        pins = json.loads((KIT / "pins.json").read_text())["alloy"]
        for key in ("linux-amd64", "linux-arm64", "windows-amd64"):
            p = pins[key]
            self.assertRegex(p["sha256"], r"^[0-9a-f]{64}$")
            self.assertTrue(p["url"].startswith(f"https://github.com/grafana/alloy/releases/download/v{pins['version']}/"))
            self.assertTrue(p["url"].endswith("/" + p["file"]))


class Configs(unittest.TestCase):
    FILES = sorted((KIT / "alloy").rglob("*.alloy"))

    def test_nothing_specific_to_one_pc(self):
        for f in [*self.FILES, *KIT.glob("*.sh"), *KIT.glob("*.ps1"), KIT / "monitoring.env.example"]:
            text = f.read_text()
            for bad in ("/home/", "C:\\Users\\", ".grafana.net", "glc_", "glsa_"):
                self.assertNotIn(bad, text, f"{f.name} holds {bad!r}")

    def test_secrets_come_from_the_environment(self):
        text = "\n".join(f.read_text() for f in self.FILES)
        self.assertIn('password = sys.env("PROM_PASSWORD")', text)
        self.assertIn('password = sys.env("LOKI_PASSWORD")', generated_filter())
        self.assertNotRegex(text + generated_filter(), r'password\s*=\s*"')

    def test_kit_ships_no_log_sanitizer_of_its_own(self):
        """#651: logs ship only through the generated row filter; the kit's own files never write to Loki."""
        for f in self.FILES:
            self.assertNotIn("loki.write", f.read_text(), f.name)
        metrics_from_logs = (KIT / "alloy" / "common" / "metrics-from-logs.alloy").read_text()
        self.assertRegex(metrics_from_logs, r"(?m)^\s*forward_to = \[\]$")
        self.assertRegex(metrics_from_logs, r'stage\.drop \{\s*expression\s*= "\.\*"\s*drop_counter_reason = "metrics_only"')
        for script in ("install.sh", "install.ps1"):
            self.assertRegex((KIT / script).read_text(), r"alloy.config\.alloy.*offlinedaoc-logs\.alloy", script)

    def test_metrics_side_counts_every_event_the_dashboards_ask_for(self):
        # #651 review: a dashboard event missing from event_kept is counted as "other" and its tile stays empty.
        import re
        sys.path.insert(0, str(KIT))
        from dashboard_parts import KEPT_BOT_EVENTS
        alloy = (KIT / "alloy" / "common" / "metrics-from-logs.alloy").read_text()
        kept = set(re.findall(r'\\"([A-Z][A-Z0-9_]+)\\"', alloy))
        wanted = {name for name, _ in KEPT_BOT_EVENTS}
        for path in (KIT / "dashboards").glob("*.json"):
            wanted |= set(re.findall(r'event=\\"([A-Z][A-Z0-9_]+)\\"', path.read_text()))
        self.assertEqual(sorted(wanted - kept), [], "events the dashboards ask for but the metrics side drops")

    def test_filename_label_dropped(self):
        logs = (KIT / "alloy" / "common" / "metrics-from-logs.alloy").read_text()
        self.assertIn('stage.label_drop {\n    values = ["filename"]', logs)
        self.assertIn('"filename"', generated_filter())
        self.assertIn('regex  = "component_id|component_path|filename"', (KIT / "alloy" / "common" / "metrics.alloy").read_text())

    def test_example_env_lists_every_required_key(self):
        text = (KIT / "monitoring.env.example").read_text()
        for k in REQUIRED:
            self.assertRegex(text, rf"(?m)^{k}=$")

    def test_ignored_by_git(self):
        repo = KIT.parents[2]
        out = subprocess.run(["git", "check-ignore", "-q", "tools/grafana/cloud/monitoring.env"], cwd=repo)
        self.assertEqual(out.returncode, 0, "monitoring.env must be gitignored")


class Dashboards(unittest.TestCase):
    """The three ✦ dashboards (issue #652)."""
    DIR = KIT / "dashboards"

    def boards(self):
        return {f.stem: json.loads(f.read_text()) for f in sorted(self.DIR.glob("*.json"))}

    def test_generated_files_are_current(self):
        r = subprocess.run(["python3", str(KIT / "dashboards.py"), "--check"], capture_output=True, text=True)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)

    def test_only_the_three_star_dashboards(self):
        titles = sorted(d["title"] for d in self.boards().values())
        self.assertEqual(titles, ["Living Server ✦ Bots & World", "Living Server ✦ Overview",
                                  "Living Server ✦ Server Health"])
        gcx = sorted(f.name for f in (self.DIR / "gcx").glob("*.json"))
        self.assertEqual(gcx, ["dashboard-living-server-bots-world-showcase.json", "dashboard-living-server-health-showcase.json",
                               "dashboard-living-server-overview-showcase.json"])
        self.assertTrue((self.DIR / "gcx-folder" / "folder-living-server.json").exists())

    def test_no_hard_coded_datasource_or_stack(self):
        for name, d in self.boards().items():
            text = json.dumps(d)
            uids = set(re.findall(r'"uid": "([^"]*)"', text)) - {d["uid"]}
            self.assertLessEqual(uids, {"${ds_prom}", "${ds_loki}"}, name)
            for bad in (".grafana.net", "/home/", "C:\\Users"):
                self.assertNotIn(bad, text, name)

    def test_gcx_manifests_wrap_the_dashboards(self):
        for name, d in self.boards().items():
            m = json.loads((self.DIR / "gcx" / f"dashboard-{name}.json").read_text())
            self.assertEqual(m["apiVersion"], "dashboard.grafana.app/v1beta1")
            self.assertEqual(m["metadata"]["annotations"]["grafana.app/folder"], "living-server")
            self.assertEqual(m["spec"], d)

    def test_queries_read_metrics_the_pipeline_makes(self):
        alloy = "\n".join(f.read_text() for f in (KIT / "alloy").rglob("*.alloy"))
        made = set(re.findall(r'name\s+=\s+"([a-z0-9_]+)"', alloy))
        for name, d in self.boards().items():
            for metric in set(re.findall(r"loki_process_custom_([a-z0-9_]+)", json.dumps(d))):
                self.assertIn(metric, made, f"{name} reads loki_process_custom_{metric}, which the pipeline doesn't make")
            for expr in _loki_exprs(d):
                for label, value in re.findall(r"(\w+)=~?\"([^\"]*)\"", expr.split("}")[0]):
                    self.assertIn(label, filter_labels(), f"{name}: Loki label {label}")
                    if label == "job":
                        self.assertEqual(value, "offlinedaoc", f"{name}: the filter's job label")


def filter_labels() -> set[str]:
    """Every Loki label the generated row filter sets (#651, FarmVibes's review on #651): the file targets' labels, the
    stage.labels values and the external labels, read from the config itself."""
    text = generated_filter()
    labels = set(re.findall(r'"(\w+)" = "', text.split("sync_period")[0]))
    for block in re.findall(r"stage\.labels \{\s*values = \{([^}]*)\}", text):
        labels |= set(re.findall(r'"(\w+)"', block))
    labels |= set(re.findall(r'"(\w+)" = coalesce', re.search(r"external_labels = \{(.*)\}", text).group(1)))
    return labels - {"__path__"}


def _loki_exprs(node):
    """The expr of every query target that uses the Loki datasource variable."""
    if isinstance(node, dict):
        if "expr" in node and node.get("datasource", {}).get("uid") == "${ds_loki}":
            yield node["expr"]
        for v in node.values():
            yield from _loki_exprs(v)
    elif isinstance(node, list):
        for v in node:
            yield from _loki_exprs(v)


class Docs(unittest.TestCase):
    """RUNBOOK.md (for agents) and USER-ACTIONS.md (for players) stay in step with each other and with the kit."""

    def test_user_steps_match(self):
        runbook = (KIT / "RUNBOOK.md").read_text()
        actions = (KIT / "USER-ACTIONS.md").read_text()
        steps = re.findall(r"^## (U[\w-]+)\.", actions, re.M)
        self.assertEqual(steps, ["U0", "U1", "U-B", "U2", "U3", "U4"])
        for step in steps:
            self.assertRegex(runbook, rf"(?m)^## {re.escape(step)} \[USER\]", f"RUNBOOK.md has no [USER] section for {step}")
            self.assertIn(f"USER-ACTIONS.md {step}", runbook, f"RUNBOOK.md's {step} doesn't point to USER-ACTIONS.md")

    def test_paths_named_in_the_docs_exist(self):
        repo = KIT.parents[2]
        for doc in ("RUNBOOK.md", "USER-ACTIONS.md", "README.md"):
            for rel in set(re.findall(r"tools[/\\]grafana[/\\]cloud[/\\][\w./\\-]+", (KIT / doc).read_text())):
                path = repo / rel.replace("\\", "/").rstrip(".")
                self.assertTrue(path.exists(), f"{doc} names {rel}, which doesn't exist")

    def test_env_keys_in_user_actions(self):
        actions = (KIT / "USER-ACTIONS.md").read_text()
        for k in REQUIRED:
            self.assertIn(k, actions)


def _free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


# A server.log as the server writes it (#651: inline, since *.log is gitignored), with names, chat, an account row, an
# IP, a Windows path and a stack trace that must never reach Loki, and the rows the metrics side reads.
FIXTURE_LINES = [
    "12/05 20:00:01 | INF | DOL.GS.ServerMemoryDiagnostics | SERVER_MEMORY heapMB=812 liveMB=640 handles=2210 threads=88",
    "12/05 20:00:02 | INF | DOL.GS.AiProfileReport | AI_PROFILE window_s=60 ticks=600 tick_p50=2.10 p95=4.80 p99=6.47 max=9.90 serial_ms=1.2 parallel_ms=3.4 top=npc",
    "12/05 20:00:03 | INF | DOL.GS.GameLoopWorkMetrics | SERVER_WORK stage=npc samples=600 avgMs=1.50 maxMs=7.20 overBudget=0",
    "12/05 20:00:04 | INF | DOL.GS.BotSkillGrowth | BOT_SKILL_BUDGET online=147 alb=20/20/10 mid=15/15/19 hib=16/16/16 minutes=5",
    "12/05 20:00:05 | INF | DOL.GS.AutonomousDeathDiagnostics | AUTONOMOUS_BOT_DEATH bot=Aelwynbot id=12 realm=Albion class=Cleric level=30 zone=Salisbury killer=Testplayer killerKind=player",
    '12/05 20:00:06 | INF | DOL.GS.BotChatTranscript | CHAT_LINE who=player ch=say realm=Albion from="Testplayer" text="secret words about the mill in the dark" zone="Camelot City"',
    "12/05 20:00:07 | INF | DOL.GS.LoginRequestHandler | ACCOUNT_LOGIN Testaccount from 192.168.1.20",
    "12/05 20:00:08 | WRN | DOL.GS.Db | Player player1 of the Knights left from 10.0.0.5 (C:\\Users\\player1\\Bot.cs)",
    "System.Exception: boom",
    "   at DOL.GS.Bot.Think() in C:\\Users\\player1\\Bot.cs:line 10",
    "12/05 20:00:09 | DBG | DOL.GS.Foo | debug about Testplayer",
    '12/05 20:00:10 | INF | DOL.GS.AutonomousBotRealmPointRewards | RVR_BOT_KILLED id=3 realm=Midgard victim="Aelwynbot" killer="Testplayer" killerRealm=Albion zone=Emain',
]


@unittest.skipUnless(os.environ.get("ALLOY_BIN"), "set ALLOY_BIN to run the configs in a real Alloy")
class RealAlloy(unittest.TestCase):
    """The configs the install copies (the generated row filter, the metrics side and the Linux process file) in a real
    Alloy, with the filter's loki.write swapped for loki.echo, so nothing is sent anywhere (#651)."""

    def test_pipeline(self):
        tmp = Path(tempfile.mkdtemp())
        proc = None
        out = None
        try:
            conf = tmp / "config"
            conf.mkdir()
            for f in [*(KIT / "alloy" / "common").glob("*.alloy"), *(KIT / "alloy" / "linux").glob("*.alloy")]:
                (conf / f.name).write_text(f.read_text())
            text = generated_filter()
            text = text[:text.index('loki.write "offlinedaoc"')] + 'loki.echo "test" { }\n'
            text = text.replace("forward_to = [loki.write.offlinedaoc.receiver]", "forward_to = [loki.echo.test.receiver]")
            (conf / "offlinedaoc-logs.alloy").write_text(text)
            logs = tmp / "logs"
            logs.mkdir()
            (logs / "server.log").write_text("")
            addr = f"127.0.0.1:{_free_port()}"
            env = dict(os.environ, PROM_URL="http://127.0.0.1:9/api/prom/push", PROM_USERNAME="1", PROM_PASSWORD=SECRET,
                       OFFLINEDAOC_LOGS=str(logs), OFFLINEDAOC_TZ="America/New_York", OFFLINEDAOC_INSTANCE="test-pc",
                       OFFLINEDAOC_ALLOY_ADDR=addr)
            out = open(tmp / "alloy.out", "w")
            proc = subprocess.Popen([os.environ["ALLOY_BIN"], "run", str(conf), f"--server.http.listen-addr={addr}",
                                     f"--storage.path={tmp / 'data'}", "--disable-reporting"], env=env, stdout=out, stderr=out)
            metrics = ""
            for _ in range(60):
                time.sleep(0.5)
                try:
                    urllib.request.urlopen(f"http://{addr}/-/ready", timeout=1)
                    break
                except Exception:
                    pass
            time.sleep(1)
            with open(logs / "server.log", "a") as f:  # tail_from_end on the metrics side: only new lines are read
                f.write("\n".join(FIXTURE_LINES) + "\n")
            for _ in range(40):
                time.sleep(0.5)
                metrics = urllib.request.urlopen(f"http://{addr}/metrics", timeout=2).read().decode()
                if "loki_process_custom_server_memory_heap_mb" in metrics and "RVR_BOT_KILLED" in (tmp / "alloy.out").read_text():
                    break
            echoed = (tmp / "alloy.out").read_text()
            # The metrics side: the same gauges under the same names as kit 1, numbers only.
            self.assertRegex(metrics, r'loki_process_custom_bots_online\{[^}]*\} 147')
            self.assertRegex(metrics, r'loki_process_custom_bots_online_albion\{[^}]*\} 50')
            self.assertRegex(metrics, r'loki_process_custom_ai_tick_p99_ms\{[^}]*\} 6.47')
            self.assertRegex(metrics, r'loki_process_custom_server_memory_heap_mb\{[^}]*\} 812')
            self.assertRegex(metrics, r'loki_process_custom_lines_total\{[^}]*event="AUTONOMOUS_BOT_DEATH"[^}]*level="INF"[^}]*\} 1')
            # The logs: only through the row filter, each entry an allowlisted row with the filter's labels.
            found = re.findall(r'component_id=loki\.echo\.test labels="((?:[^"\\]|\\.)*)" entry="((?:[^"\\]|\\.)*)"', echoed)
            self.assertTrue(found, echoed[-3000:])
            entries = [e for _, e in found]
            for labels, entry in found:
                self.assertRegex(entry, r"^[A-Z][A-Z0-9_]*(?: |$)", entry)
                self.assertIn('job=\\"offlinedaoc\\"', labels)
                self.assertIn('row=\\"', labels)
                self.assertNotIn("filename", labels)
            self.assertTrue(any(e.startswith("AUTONOMOUS_BOT_DEATH ") and "realm=Albion" in e and "zone=Salisbury" in e
                                for e in entries), entries)
            self.assertTrue(any(e.startswith("RVR_BOT_KILLED ") for e in entries), entries)
            self.assertFalse(any(e.startswith("ACCOUNT_LOGIN") for e in entries), entries)
            # CHAT_LINE ships as the filter ships it locally (#628): who, channel, intent, realm and zone, never the
            # speaker, the listener or the text.
            self.assertTrue(all("from=" not in e and "text=" not in e for e in entries if e.startswith("CHAT_LINE")), entries)
            joined = "\n".join(entries)
            for word in PRIVATE:
                self.assertNotIn(word, joined)
            self.assertNotIn("debug about", joined)
            self.assertNotIn(SECRET, echoed + metrics)
        finally:
            if proc:
                proc.terminate()
                proc.wait(10)
            if out:
                out.close()
            shutil.rmtree(tmp, ignore_errors=True)


PWSH = os.environ.get("PWSH_BIN") or shutil.which("pwsh")


@unittest.skipUnless(PWSH, "PowerShell 7 (pwsh) not found")
class PowerShell(unittest.TestCase):
    def test_scripts_parse(self):
        for f in sorted(KIT.glob("*.ps1")):
            cmd = ("$e=$null; [void][System.Management.Automation.Language.Parser]::ParseFile("
                   f"'{f}',[ref]$null,[ref]$e); if($e){{$e|%{{$_.ToString()}}; exit 1}}")
            r = subprocess.run([PWSH, "-NoProfile", "-c", cmd], capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, f"{f.name}: {r.stdout}{r.stderr}")

    def test_detect_and_check_env(self):
        tmp = Path(tempfile.mkdtemp())
        try:
            logs = tmp / "logs"
            logs.mkdir()
            (logs / "server.log").write_text("")
            env = dict(os.environ, LOCALAPPDATA=str(tmp / "la"), USERPROFILE=str(tmp))
            r = subprocess.run([PWSH, "-NoProfile", "-File", str(KIT / "detect.ps1"), "-HasAccount", "no", "-Logs", str(logs)],
                               env=env, capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stderr)
            j = json.loads(r.stdout)
            self.assertEqual(j["path"], "A")
            self.assertEqual(j["next"], "user_credentials")
            envfile = tmp / "monitoring.env"
            envfile.write_text("\n".join(f"{k}={SECRET}" for k in REQUIRED))
            r = subprocess.run([PWSH, "-NoProfile", "-File", str(KIT / "detect.ps1"), "-CheckEnv", str(envfile)],
                               env=env, capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stderr)
            self.assertNotIn(SECRET, r.stdout + r.stderr)
            # Kit 1's names are still accepted for one release (#651); a missing token is still named.
            envfile.write_text("\n".join(f"{ALIASES[k]}={SECRET}" for k in REQUIRED))
            r = subprocess.run([PWSH, "-NoProfile", "-File", str(KIT / "detect.ps1"), "-CheckEnv", str(envfile)],
                               env=env, capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stderr)
            envfile.write_text("\n".join(f"{ALIASES[k]}={SECRET}" for k in REQUIRED if k != "LOKI_PASSWORD"))
            r = subprocess.run([PWSH, "-NoProfile", "-File", str(KIT / "detect.ps1"), "-CheckEnv", str(envfile)],
                               env=env, capture_output=True, text=True)
            self.assertNotEqual(r.returncode, 0)
            self.assertIn("LOKI_PASSWORD", r.stdout + r.stderr)
        finally:
            shutil.rmtree(tmp, ignore_errors=True)

    def test_install_dry_run(self):
        tmp = Path(tempfile.mkdtemp())
        try:
            env = dict(os.environ, LOCALAPPDATA=str(tmp))
            r = subprocess.run([PWSH, "-NoProfile", "-File", str(KIT / "install.ps1"), "-DryRun"], env=env,
                               capture_output=True, text=True)
            self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
            self.assertIn("[dry-run] register logon start (LivingServerAlloy)", r.stdout)
            self.assertEqual(list(tmp.iterdir()), [], "a dry run must not create files")
        finally:
            shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    unittest.main()
