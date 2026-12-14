#!/usr/bin/env bash
# Migrate a Grafana Agent (static mode, end of life) install to Grafana Alloy on Ubuntu, keeping the same metrics and
# logs flowing to Grafana Cloud (issue #650; FarmVibes's script, which cut a PC over on 2026-11-24). Optional: the kit
# never needs it (paths B and D run a separate Alloy for the game). The player approves each phase and types the sudo
# password; run them in order:
#
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh backup    # copy agent config + positions (no changes)
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh install   # add Grafana apt repo, install pinned Alloy, keep it stopped
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh convert   # agent YAML -> /etc/alloy/config.alloy + redacted review copy
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh cutover   # stop+disable agent, start+enable Alloy
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh verify    # check Alloy is shipping metrics and logs
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh rollback  # stop Alloy, bring the old agent back
#   tools/grafana/cloud/migrate-agent-to-alloy.sh varlog [config] # list the /var/log files a config ships (read-only)
#
# The agent and Alloy never run at the same time. Nothing is uninstalled; the old agent package and config stay in
# place for rollback. /var/log: cutover refuses while the converted config still ships files under /var/log unless
# KEEP_VARLOG=yes (the player's choice: it costs log volume, and auth.log is sensitive). To stop shipping them, remove
# those scrape targets from the agent YAML (the backup keeps the original) and run convert again.
# Settings can be overridden via environment variables (see below), so this works on other hosts.
set -euo pipefail

KIT="$(cd "$(dirname "$0")" && pwd)"
# The kit's pinned Alloy release (pins.json), the same version the user-level install downloads.
ALLOY_VERSION="${ALLOY_VERSION:-$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["alloy"]["version"])' "$KIT/pins.json" 2>/dev/null || echo 1.22.0)}"
AGENT_CONFIG="${AGENT_CONFIG:-/etc/grafana-agent.yaml}"
AGENT_DEFAULTS="${AGENT_DEFAULTS:-/etc/default/grafana-agent}"
AGENT_SERVICE="${AGENT_SERVICE:-grafana-agent}"
AGENT_STATE_DIR="${AGENT_STATE_DIR:-/var/lib/grafana-agent}"
ALLOY_CONFIG="${ALLOY_CONFIG:-/etc/alloy/config.alloy}"
ALLOY_DEFAULTS="${ALLOY_DEFAULTS:-/etc/default/alloy}"
# 12345 is Alloy's default but is used by ad-hoc test runs here; pick another loopback port.
ALLOY_LISTEN="${ALLOY_LISTEN:-127.0.0.1:12346}"
BACKUP_ROOT="${BACKUP_ROOT:-/var/backups/grafana-agent-to-alloy}"
# Redacted review copies go to the player's kit folder, never into the repository checkout.
REVIEW_HOME="$(getent passwd "${SUDO_USER:-root}" 2>/dev/null | cut -d: -f6)"
REVIEW_DIR="${REVIEW_DIR:-${REVIEW_HOME:-$HOME}/.local/share/livingserver-monitoring/alloy-review}"
KEEP_VARLOG="${KEEP_VARLOG:-}"

die() { echo "ERROR: $*" >&2; exit 1; }
# MIGRATE_TEST_AS_ROOT=1 is for the kit's tests only (tests/test_cloud_kit.py, with stubbed systemctl and alloy).
need_root() { [[ $EUID -eq 0 || ${MIGRATE_TEST_AS_ROOT:-} == 1 ]] || die "run with sudo"; }

varlog_targets() {
  # The /var/log paths a config ships (agent YAML __path__ globs, or the converted Alloy config), one per line.
  grep -oE '/var/log/[^"'"'"'[:space:],}]*' "$1" 2>/dev/null | sort -u || true
}
latest_backup() { ls -1d "$BACKUP_ROOT"/*/ 2>/dev/null | tail -n1; }

redact() {
  # Hide anything that looks like a credential before a human or AI reads the file.
  sed -E \
    -e 's/((password|username|api_key|bearer_token|token|secret|basic_auth_user)[[:space:]]*[=:][[:space:]]*).*/\1"<REDACTED>"/I' \
    -e 's#(https?://)[^/@[:space:]]+@#\1<REDACTED>@#g'
}

do_backup() {
  need_root
  local dir="$BACKUP_ROOT/$(date +%Y%m%d-%H%M%S)"
  install -d -m 0700 "$dir"
  cp -a "$AGENT_CONFIG" "$dir/"
  [[ -f $AGENT_DEFAULTS ]] && cp -a "$AGENT_DEFAULTS" "$dir/"
  cp -a "/usr/lib/systemd/system/$AGENT_SERVICE.service" "$dir/" 2>/dev/null || true
  # Logs positions (which byte of each file was already shipped), wherever the YAML points.
  local pos; pos=$(grep -E '^\s*positions_directory:' "$AGENT_CONFIG" | awk '{print $2}' | head -n1 || true)
  for p in "$pos" "$AGENT_STATE_DIR"; do
    [[ -n $p && -e $p ]] && cp -a "$p" "$dir/" 2>/dev/null || true
  done
  systemctl status "$AGENT_SERVICE" --no-pager > "$dir/agent-status.txt" 2>&1 || true
  ( cd "$dir" && sha256sum "$(basename "$AGENT_CONFIG")" > SHA256SUMS )
  echo "Backup written to $dir (root-only, 0700)."
  echo "Positions directory in agent config: ${pos:-<none found>}"
}

do_install() {
  need_root
  [[ -n $(latest_backup) ]] || die "run 'backup' first"
  if [[ ! -f /etc/apt/keyrings/grafana.gpg ]]; then
    install -d -m 0755 /etc/apt/keyrings
    curl -fsSL https://apt.grafana.com/gpg.key | gpg --dearmor -o /etc/apt/keyrings/grafana.gpg
  fi
  echo "deb [signed-by=/etc/apt/keyrings/grafana.gpg] https://apt.grafana.com stable main" \
    > /etc/apt/sources.list.d/grafana.list
  apt-get update -o Dir::Etc::sourcelist=/etc/apt/sources.list.d/grafana.list \
                 -o Dir::Etc::sourceparts=- -o APT::Get::List-Cleanup=0
  # Keep the package from starting a service before we've written our config.
  printf '#!/bin/sh\nexit 101\n' > /usr/sbin/policy-rc.d; chmod +x /usr/sbin/policy-rc.d
  trap 'rm -f /usr/sbin/policy-rc.d' EXIT
  local pkgver; pkgver=$(apt-cache madison alloy | awk -v v="$ALLOY_VERSION" '$3 ~ "^"v"(-|$)" {print $3}' | head -n1 || true)
  [[ -n $pkgver ]] || die "alloy $ALLOY_VERSION not found in the Grafana apt repo"
  DEBIAN_FRONTEND=noninteractive apt-get install -y "alloy=$pkgver"
  apt-mark hold alloy   # upgrade deliberately later, not with routine apt upgrades
  rm -f /usr/sbin/policy-rc.d; trap - EXIT
  systemctl stop alloy 2>/dev/null || true
  systemctl disable alloy 2>/dev/null || true
  # Same group access the agent user has, so /var/log files stay readable.
  usermod -aG adm alloy
  alloy --version | head -n1
  echo "Alloy installed and left stopped/disabled."
}

do_convert() {
  need_root
  command -v alloy >/dev/null || die "run 'install' first"
  local tmp; tmp=$(mktemp -d); chmod 0700 "$tmp"
  alloy convert --source-format=static --bypass-errors \
    --report="$tmp/convert-report.txt" --output="$tmp/config.alloy" "$AGENT_CONFIG"
  # Static mode added agent_hostname to integration metrics automatically; the converter
  # doesn't, so add it back so existing dashboards/alerts keep matching.
  if ! grep -q agent_hostname "$tmp/config.alloy"; then
    awk '{print} /^discovery\.relabel "integrations_[^"]*" \{$/ {
      print "\trule {\n\t\ttarget_label = \"agent_hostname\"\n\t\treplacement  = constants.hostname\n\t}\n" }' \
      "$tmp/config.alloy" > "$tmp/c2" && mv "$tmp/c2" "$tmp/config.alloy"
  fi
  # Logs: Alloy imports the agent's positions once (no re-shipping of old lines), but the
  # alloy user must be able to read them, so copy them to Alloy's state dir.
  install -d -o alloy -g alloy -m 0750 /var/lib/alloy/legacy-positions
  grep -oE 'legacy_positions_file = "[^"]+"' "$tmp/config.alloy" | cut -d'"' -f2 | sort -u |
  while read -r f; do
    if [[ -f $f ]]; then
      local dest="/var/lib/alloy/legacy-positions/$(basename "$f")"
      install -o alloy -g alloy -m 0640 "$f" "$dest"
      sed -i "s|legacy_positions_file = \"$f\"|legacy_positions_file = \"$dest\"|" "$tmp/config.alloy"
    else
      echo "WARN: positions file $f not found; those logs would be read from the start" >&2
    fi
  done
  alloy fmt -w "$tmp/config.alloy"
  alloy validate "$tmp/config.alloy"
  [[ -f $ALLOY_CONFIG ]] && cp -a "$ALLOY_CONFIG" "$ALLOY_CONFIG.pkg-default.bak"
  install -m 0640 -o root -g alloy "$tmp/config.alloy" "$ALLOY_CONFIG"
  # Service flags: loopback-only UI on a non-conflicting port, no usage reporting.
  if [[ -f $ALLOY_DEFAULTS ]]; then
    cp -a "$ALLOY_DEFAULTS" "$ALLOY_DEFAULTS.pkg-default.bak"
    sed -i -E "s|^CUSTOM_ARGS=.*|CUSTOM_ARGS=\"--server.http.listen-addr=$ALLOY_LISTEN --disable-reporting\"|" "$ALLOY_DEFAULTS"
  fi
  # Redacted copies the owner (or an assistant) can review without seeing secrets.
  local owner="${SUDO_USER:-root}"
  install -d -o "$owner" -m 0755 "$REVIEW_DIR"
  redact < "$ALLOY_CONFIG" > "$REVIEW_DIR/config.redacted.alloy"
  redact < "$tmp/convert-report.txt" > "$REVIEW_DIR/convert-report.txt"
  redact < "$AGENT_CONFIG" > "$REVIEW_DIR/grafana-agent.redacted.yaml"
  grep -E '^CUSTOM_ARGS' "$ALLOY_DEFAULTS" > "$REVIEW_DIR/alloy-defaults.txt" || true
  chown "$owner" "$REVIEW_DIR"/*
  rm -rf "$tmp"
  echo "Converted config: $ALLOY_CONFIG (root:alloy 0640)"
  echo "Review copies (secrets redacted): $REVIEW_DIR"
  local varlog; varlog=$(varlog_targets "$ALLOY_CONFIG")
  if [[ -n $varlog ]]; then
    echo "This config ships system logs under /var/log (log volume; auth.log is sensitive):"
    sed 's/^/  /' <<<"$varlog"
    echo "Ask the player: keep them (cutover with KEEP_VARLOG=yes), or drop them from the agent YAML and convert again."
  fi
}

do_cutover() {
  need_root
  alloy validate "$ALLOY_CONFIG"
  if [[ -n $(varlog_targets "$ALLOY_CONFIG") && $KEEP_VARLOG != yes ]]; then
    die "the converted config ships /var/log files; the player decides first: KEEP_VARLOG=yes to keep them, or drop them from the agent YAML and run convert again"
  fi
  # Stop the agent first so the two never ship the same series/log lines at once.
  systemctl stop "$AGENT_SERVICE"
  systemctl disable "$AGENT_SERVICE"
  systemctl enable --now alloy
  sleep 5
  systemctl is-active alloy || { echo "Alloy failed to start; rolling back"; do_rollback; exit 1; }
  echo "Cutover done. Wait ~2 minutes, then run 'verify'."
}

do_verify() {
  local m; m=$(curl -fsS "http://$ALLOY_LISTEN/metrics") || die "Alloy UI not reachable on $ALLOY_LISTEN"
  curl -fsS "http://$ALLOY_LISTEN/-/ready"; echo
  echo "--- metrics remote_write"
  grep -E '^prometheus_remote_storage_(samples_total|samples_failed_total|samples_dropped_total)' <<<"$m" | sed -E 's/url="[^"]*"/url="…"/' || true
  echo "--- logs (loki.write)"
  grep -E '^loki_write_(sent_entries_total|dropped_entries_total|request_duration_seconds_count)' <<<"$m" | sed -E 's/host="[^"]*"/host="…"/' || true
  echo "--- unhealthy components"
  curl -fsS "http://$ALLOY_LISTEN/api/v0/web/components" \
    | grep -oE '"localID":"[^"]+"|"state":"[a-z]+"' | paste - - | grep -v '"healthy"' || echo "none"
  echo "--- recent errors"
  journalctl -u alloy --since "-5 min" --no-pager | grep -iE 'level=(error|warn)' | redact | tail -n 15 || true
}

do_rollback() {
  need_root
  systemctl disable --now alloy 2>/dev/null || true
  systemctl enable --now "$AGENT_SERVICE"
  systemctl is-active "$AGENT_SERVICE"
  echo "Rolled back: $AGENT_SERVICE running again, Alloy stopped and disabled."
}

case "${1:-}" in
  backup) do_backup ;; install) do_install ;; convert) do_convert ;;
  cutover) do_cutover ;; verify) do_verify ;; rollback) do_rollback ;;
  varlog) varlog_targets "${2:-$AGENT_CONFIG}" ;;
  *) sed -n '2,23p' "$0"; exit 2 ;;
esac
