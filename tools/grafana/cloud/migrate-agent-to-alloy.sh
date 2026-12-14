#!/usr/bin/env bash
# Migrate a Grafana Agent (static mode, end of life) install to Grafana Alloy on Ubuntu, keeping the same metrics and
# logs flowing to Grafana Cloud (issue #650; FarmVibes's script, which cut a PC over on 2026-11-24). Optional: the kit
# never needs it (paths B and D run a separate Alloy for the game). The player approves each phase and types the sudo
# password; run them in order:
#
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh backup    # copy agent config, apt files (no changes)
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh install   # Grafana apt repo (key fingerprint checked), pinned Alloy, stopped
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh convert   # agent YAML -> /etc/alloy/config.alloy + redacted review copy
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh cutover   # stop+disable agent, copy positions, start+enable Alloy
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh verify    # check Alloy is shipping metrics and logs
#   sudo tools/grafana/cloud/migrate-agent-to-alloy.sh rollback  # stop Alloy, bring the old agent back
#   tools/grafana/cloud/migrate-agent-to-alloy.sh varlog [config] # list the system logs a config ships (read-only)
#
# The agent and Alloy never run at the same time; once cutover has stopped the agent, any failure rolls back. Nothing
# is uninstalled; the old agent package and config stay in place for rollback.
# Gates (each refuses until the player has decided; the RUNBOOK asks):
#   - install and convert refuse while an Alloy service is already active (CONFIRM_EXISTING_ALLOY=yes);
#   - cutover refuses without a backup, or when /etc/alloy/config.alloy isn't the file convert wrote;
#   - cutover refuses while the converted config ships system logs (/var/log files or the journal: log volume, and
#     auth.log and the journal hold login records) unless KEEP_VARLOG=yes. To stop shipping them, remove those scrape
#     configs from the agent YAML (the backup keeps the original) and run convert again;
#   - cutover refuses while the converter reported errors (parts of the agent config it dropped) unless
#     ACCEPT_CONVERT_ERRORS=yes.
# Settings can be overridden via environment variables (see below), so this works on other hosts.
# -E: the ERR trap cutover sets also fires inside the functions it calls.
set -Eeuo pipefail

KIT="$(cd "$(dirname "$0")" && pwd)"
PINS_FILE="${PINS_FILE:-$KIT/pins.json}"
AGENT_CONFIG="${AGENT_CONFIG:-/etc/grafana-agent.yaml}"
AGENT_DEFAULTS="${AGENT_DEFAULTS:-/etc/default/grafana-agent}"
AGENT_SERVICE="${AGENT_SERVICE:-grafana-agent}"
AGENT_STATE_DIR="${AGENT_STATE_DIR:-/var/lib/grafana-agent}"
ALLOY_CONFIG="${ALLOY_CONFIG:-/etc/alloy/config.alloy}"
ALLOY_DEFAULTS="${ALLOY_DEFAULTS:-/etc/default/alloy}"
ALLOY_STATE_DIR="${ALLOY_STATE_DIR:-/var/lib/alloy}"
# 12345 is Alloy's default but is used by ad-hoc test runs; pick another loopback port.
ALLOY_LISTEN="${ALLOY_LISTEN:-127.0.0.1:12346}"
BACKUP_ROOT="${BACKUP_ROOT:-/var/backups/grafana-agent-to-alloy}"
APT_DIR="${APT_DIR:-/etc/apt}"
POLICY_RC="${POLICY_RC:-/usr/sbin/policy-rc.d}"
# Grafana Labs' package-signing key since the 2023-08-24 rotation (grafana.com/blog, "GPG signing key rotation").
GRAFANA_KEY_FINGERPRINT="${GRAFANA_KEY_FINGERPRINT:-B53AE77BADB630A683046005963FA27710458545}"
# Redacted review copies go to the player's kit folder, never into the repository checkout.
OWNER="${SUDO_USER:-$(id -un)}"
OWNER_HOME="$(getent passwd "$OWNER" 2>/dev/null | cut -d: -f6)"
REVIEW_DIR="${REVIEW_DIR:-${OWNER_HOME:-$HOME}/.local/share/livingserver-monitoring/alloy-review}"
KEEP_VARLOG="${KEEP_VARLOG:-}"
CONFIRM_EXISTING_ALLOY="${CONFIRM_EXISTING_ALLOY:-}"
ACCEPT_CONVERT_ERRORS="${ACCEPT_CONVERT_ERRORS:-}"

die() { echo "ERROR: $*" >&2; exit 1; }
# MIGRATE_TEST_AS_ROOT=1 is for the kit's tests only (tests/test_cloud_kit.py, with stubbed systemctl, apt and alloy).
need_root() { [[ $EUID -eq 0 || ${MIGRATE_TEST_AS_ROOT:-} == 1 ]] || die "run with sudo"; }
latest_backup() { ls -1d "$BACKUP_ROOT"/*/ 2>/dev/null | tail -n1 | sed 's#/$##'; }
need_backup() { local b; b=$(latest_backup); [[ -n $b ]] || die "run 'backup' first"; echo "$b"; }

alloy_version() {
  # The kit's pinned Alloy release (pins.json), the same version the user-level install downloads. No fallback: a pin
  # bump must never be ignored silently.
  python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["alloy"]["version"])' "$PINS_FILE" 2>/dev/null \
    || die "can't read the Alloy version from $PINS_FILE"
}

redact() {
  # Hide anything that looks like a credential before a human or AI reads the file: credential-named keys (YAML and
  # Alloy, quoted or not), Authorization headers, Bearer values, URL userinfo and Grafana Cloud tokens anywhere.
  sed -E \
    -e 's/^([[:space:]]*-?[[:space:]]*"?([A-Za-z_]*(password|passwd|token|secret|credentials|api_?key)[A-Za-z_]*|username|basic_auth_user|authorization)"?[[:space:]]*[=:][[:space:]]*)[^{[:space:]].*/\1"<REDACTED>"/I' \
    -e 's/(Bearer[[:space:]]+)[^"[:space:],}]+/\1<REDACTED>/Ig' \
    -e 's#(https?://)[^/@[:space:]]+@#\1<REDACTED>@#g' \
    -e 's#gl[c]_[A-Za-z0-9_=+/-]+#<REDACTED>#g'
}

varlog_targets() {
  # The system logs a config ships, one per line: /var/log paths (agent YAML __path__ globs or the converted Alloy
  # config) and the systemd journal (an agent `journal:` scrape config, or loki.source.journal once converted).
  { grep -oE '/var/log/[^"'"'"'[:space:],}]*' "$1" 2>/dev/null || true
    if grep -qE '^[[:space:]]*loki\.source\.journal[[:space:]]|^[[:space:]]*-?[[:space:]]*journal:' "$1" 2>/dev/null; then
      echo "systemd journal"
    fi; } | sort -u
}

convert_errors() {
  # Count of (Critical) and (Error) lines in a converter report: parts of the agent config that were dropped.
  grep -cE '^\((Critical|Error)\)' "$1" 2>/dev/null || true
}

alloy_active() { systemctl is-active --quiet alloy 2>/dev/null; }

refuse_running_alloy() {
  if alloy_active && [[ $CONFIRM_EXISTING_ALLOY != yes ]]; then
    die "an Alloy service is already running here. The player decides first (it may be their own, or this script's from an earlier run): CONFIRM_EXISTING_ALLOY=yes to go on"
  fi
}

write_private_dir_as_owner() {
  # Create the review folder as the player, not root, so the kit's own no-sudo install can still use its parents.
  if [[ $EUID -eq 0 && -n ${SUDO_USER:-} ]]; then
    sudo -u "$SUDO_USER" install -d -m 0700 "$1"
  else
    install -d -m 0700 "$1"
  fi
  chmod 0700 "$1"
}

do_backup() {
  need_root
  local dir="$BACKUP_ROOT/$(date +%Y%m%d-%H%M%S)"
  install -d -m 0700 "$dir"
  cp -a "$AGENT_CONFIG" "$dir/"
  [[ -f $AGENT_DEFAULTS ]] && cp -a "$AGENT_DEFAULTS" "$dir/"
  cp -a "/usr/lib/systemd/system/$AGENT_SERVICE.service" "$dir/" 2>/dev/null || true
  # The apt files install changes, so rollback (or the player) can put them back.
  install -d -m 0700 "$dir/apt"
  [[ -f $APT_DIR/sources.list.d/grafana.list ]] && cp -a "$APT_DIR/sources.list.d/grafana.list" "$dir/apt/"
  [[ -f $POLICY_RC ]] && cp -a "$POLICY_RC" "$dir/apt/policy-rc.d"
  # An Alloy config and defaults already here: kept once, never overwritten by a later run.
  install -d -m 0700 "$dir/alloy-before"
  [[ -f $ALLOY_CONFIG ]] && cp -a "$ALLOY_CONFIG" "$dir/alloy-before/"
  [[ -f $ALLOY_DEFAULTS ]] && cp -a "$ALLOY_DEFAULTS" "$dir/alloy-before/"
  local pos; pos=$(grep -E '^\s*positions_directory:' "$AGENT_CONFIG" | awk '{print $2}' | head -n1 || true)
  systemctl status "$AGENT_SERVICE" --no-pager > "$dir/agent-status.txt" 2>&1 || true
  ( cd "$dir" && sha256sum "$(basename "$AGENT_CONFIG")" > SHA256SUMS )
  echo "Backup written to $dir (root-only, 0700)."
  echo "Positions directory in agent config: ${pos:-<none found>} (copied at cutover, after the agent stops)"
}

grafana_source_files() {
  # Every apt source that already names Grafana's repository (another key path there would clash with ours).
  grep -lE 'apt\.grafana\.com' "$APT_DIR"/sources.list "$APT_DIR"/sources.list.d/*.list \
    "$APT_DIR"/sources.list.d/*.sources 2>/dev/null || true
}

do_install() {
  need_root
  local backup; backup=$(need_backup)
  refuse_running_alloy
  local version; version=$(alloy_version)
  local source; source=$(grafana_source_files | head -n1)
  if [[ -n $source ]]; then
    echo "Using the Grafana apt source already configured: $source"
  else
    local tmp; tmp=$(mktemp -d)
    curl -fsSL https://apt.grafana.com/gpg.key -o "$tmp/gpg.key"
    local fpr; fpr=$(gpg --show-keys --with-colons "$tmp/gpg.key" 2>/dev/null | awk -F: '/^fpr/ {print $10; exit}')
    [[ $fpr == "$GRAFANA_KEY_FINGERPRINT" ]] || { rm -rf "$tmp"; die "Grafana's apt key has fingerprint '${fpr:-none}', expected $GRAFANA_KEY_FINGERPRINT; not adding it"; }
    install -d -m 0755 "$APT_DIR/keyrings"
    gpg --dearmor < "$tmp/gpg.key" > "$APT_DIR/keyrings/grafana.gpg"
    rm -rf "$tmp"
    source="$APT_DIR/sources.list.d/grafana.list"
    echo "deb [signed-by=$APT_DIR/keyrings/grafana.gpg] https://apt.grafana.com stable main" > "$source"
  fi
  apt-get update -o Dir::Etc::sourcelist="$source" -o Dir::Etc::sourceparts=- -o APT::Get::List-Cleanup=0
  # Keep the package from starting a service before we've written our config; a policy-rc.d already there is put back.
  restore_policy() { if [[ -f $backup/apt/policy-rc.d ]]; then cp -a "$backup/apt/policy-rc.d" "$POLICY_RC"; else rm -f "$POLICY_RC"; fi; }
  printf '#!/bin/sh\nexit 101\n' > "$POLICY_RC"; chmod +x "$POLICY_RC"
  trap restore_policy EXIT
  local pkgver; pkgver=$(apt-cache madison alloy | awk -v v="$version" '$3 ~ "^"v"(-|$)" {print $3}' | head -n1 || true)
  [[ -n $pkgver ]] || die "alloy $version not found in the Grafana apt repo"
  DEBIAN_FRONTEND=noninteractive apt-get install -y "alloy=$pkgver"
  apt-mark hold alloy   # upgrade deliberately later, not with routine apt upgrades
  restore_policy; trap - EXIT
  systemctl stop alloy 2>/dev/null || true
  systemctl disable alloy 2>/dev/null || true
  alloy --version | head -n1
  echo "Alloy $version installed, held, and left stopped/disabled."
}

do_convert() {
  need_root
  local backup; backup=$(need_backup)
  command -v alloy >/dev/null || die "run 'install' first"
  refuse_running_alloy
  local tmp; tmp=$(mktemp -d); chmod 0700 "$tmp"
  alloy convert --source-format=static --bypass-errors \
    --report="$tmp/convert-report.txt" --output="$tmp/config.alloy" "$AGENT_CONFIG" || true
  [[ -s $tmp/config.alloy ]] || { redact < "$tmp/convert-report.txt" >&2 || true; rm -rf "$tmp"; die "the converter wrote no config (critical issues above)"; }
  # Static mode added agent_hostname to integration metrics automatically; the converter
  # doesn't, so add it back so existing dashboards/alerts keep matching.
  if ! grep -q agent_hostname "$tmp/config.alloy"; then
    awk '{print} /^discovery\.relabel "integrations_[^"]*" \{$/ {
      print "\trule {\n\t\ttarget_label = \"agent_hostname\"\n\t\treplacement  = constants.hostname\n\t}\n" }' \
      "$tmp/config.alloy" > "$tmp/c2" && mv "$tmp/c2" "$tmp/config.alloy"
  fi
  # Logs: Alloy imports the agent's positions once (no re-shipping of old lines). They are copied at cutover, after the
  # agent stops, so Alloy doesn't start from stale positions; here only the paths move to Alloy's state folder.
  : > "$backup/positions.list"
  local f
  while read -r f; do
    [[ -n $f ]] || continue
    local dest="$ALLOY_STATE_DIR/legacy-positions/$(basename "$f")"
    printf '%s\t%s\n' "$f" "$dest" >> "$backup/positions.list"
    sed -i "s|legacy_positions_file = \"$f\"|legacy_positions_file = \"$dest\"|" "$tmp/config.alloy"
  done < <(grep -oE 'legacy_positions_file = "[^"]+"' "$tmp/config.alloy" | cut -d'"' -f2 | sort -u)
  alloy fmt -w "$tmp/config.alloy"
  alloy validate "$tmp/config.alloy"
  install -m 0640 -o root -g alloy "$tmp/config.alloy" "$ALLOY_CONFIG"
  ( cd "$(dirname "$ALLOY_CONFIG")" && sha256sum "$(basename "$ALLOY_CONFIG")" ) > "$backup/converted.sha256"
  install -m 0600 "$tmp/convert-report.txt" "$backup/convert-report.txt"
  # Service flags: loopback-only UI on a non-conflicting port, no usage reporting. The original is in the backup.
  if [[ -f $ALLOY_DEFAULTS ]]; then
    sed -i -E "s|^CUSTOM_ARGS=.*|CUSTOM_ARGS=\"--server.http.listen-addr=$ALLOY_LISTEN --disable-reporting\"|" "$ALLOY_DEFAULTS"
  fi
  # Redacted copies the player (or an assistant) can review without seeing secrets: player-only folder and files.
  write_private_dir_as_owner "$REVIEW_DIR"
  ( umask 077
    redact < "$ALLOY_CONFIG" > "$REVIEW_DIR/config.redacted.alloy"
    redact < "$tmp/convert-report.txt" > "$REVIEW_DIR/convert-report.txt"
    redact < "$AGENT_CONFIG" > "$REVIEW_DIR/grafana-agent.redacted.yaml"
    { grep -E '^CUSTOM_ARGS' "$ALLOY_DEFAULTS" 2>/dev/null || true; } > "$REVIEW_DIR/alloy-defaults.txt" )
  chmod 0600 "$REVIEW_DIR"/*
  if [[ $EUID -eq 0 && -n ${SUDO_USER:-} ]]; then chown "$SUDO_USER" "$REVIEW_DIR" "$REVIEW_DIR"/*; fi
  rm -rf "$tmp"
  echo "Converted config: $ALLOY_CONFIG (root:alloy 0640)"
  echo "Review copies (secrets redacted, yours only): $REVIEW_DIR"
  local errors; errors=$(convert_errors "$backup/convert-report.txt")
  local warnings; warnings=$(grep -cE '^\(Warning\)' "$backup/convert-report.txt" || true)
  echo "Converter report: $errors error(s), $warnings warning(s) (convert-report.txt in the review folder)."
  [[ $errors == 0 ]] || echo "Parts of the agent config were dropped. Read the report with the player; cutover needs ACCEPT_CONVERT_ERRORS=yes."
  local varlog; varlog=$(varlog_targets "$ALLOY_CONFIG")
  if [[ -n $varlog ]]; then
    echo "This config ships system logs (log volume; auth.log and the journal hold login records):"
    sed 's/^/  /' <<<"$varlog"
    echo "Ask the player: keep them (cutover with KEEP_VARLOG=yes), or drop them from the agent YAML and convert again."
  fi
}

do_cutover() {
  need_root
  local backup; backup=$(need_backup)
  [[ -f $backup/converted.sha256 ]] || die "run 'convert' first: $ALLOY_CONFIG isn't a converted agent config"
  ( cd "$(dirname "$ALLOY_CONFIG")" && sha256sum --quiet -c "$backup/converted.sha256" ) >/dev/null 2>&1 \
    || die "$ALLOY_CONFIG changed since convert wrote it; run 'convert' again"
  alloy validate "$ALLOY_CONFIG"
  local errors; errors=$(convert_errors "$backup/convert-report.txt")
  if [[ $errors != 0 && $ACCEPT_CONVERT_ERRORS != yes ]]; then
    die "the converter reported $errors error(s): parts of the agent config were dropped. The player reads convert-report.txt first; ACCEPT_CONVERT_ERRORS=yes to go on"
  fi
  local varlog; varlog=$(varlog_targets "$ALLOY_CONFIG")
  if [[ -n $varlog && $KEEP_VARLOG != yes ]]; then
    die "the converted config ships system logs ($(tr '\n' ' ' <<<"$varlog")); the player decides first: KEEP_VARLOG=yes to keep them, or drop them from the agent YAML and run convert again"
  fi
  # From here on any failure brings the agent back: the agent and Alloy never both run, and never both stop.
  trap 'echo "cutover failed; rolling back" >&2; trap - ERR; do_rollback; exit 1' ERR
  # Stop the agent first so the two never ship the same series/log lines at once.
  systemctl stop "$AGENT_SERVICE"
  systemctl disable "$AGENT_SERVICE"
  # Positions now, with the agent stopped, so Alloy starts exactly where the agent left off.
  install -d -o alloy -g alloy -m 0750 "$ALLOY_STATE_DIR/legacy-positions"
  local src dest
  while IFS=$'\t' read -r src dest; do
    [[ -n $src ]] || continue
    if [[ -f $src ]]; then
      install -o alloy -g alloy -m 0640 "$src" "$dest"
    else
      echo "WARN: positions file $src not found; those logs would be read from the start" >&2
    fi
  done < "$backup/positions.list"
  # /var/log is readable by group adm: only when the player keeps those logs, and recorded so rollback can undo it.
  if grep -q '^/var/log/' <<<"$varlog" && ! id -nG alloy 2>/dev/null | tr ' ' '\n' | grep -qx adm; then
    usermod -aG adm alloy
    touch "$backup/alloy-added-to-adm"
  fi
  systemctl enable --now alloy
  sleep 5
  systemctl is-active alloy
  trap - ERR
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
  systemctl cat "$AGENT_SERVICE" >/dev/null 2>&1 || die "no $AGENT_SERVICE service here to roll back to"
  systemctl disable --now alloy 2>/dev/null || true
  systemctl enable --now "$AGENT_SERVICE"
  systemctl is-active "$AGENT_SERVICE"
  local backup; backup=$(latest_backup)
  local first; first=$(ls -1d "$BACKUP_ROOT"/*/ 2>/dev/null | head -n1 | sed 's#/$##')
  if [[ -n $backup && -f $backup/alloy-added-to-adm ]]; then
    gpasswd -d alloy adm >/dev/null 2>&1 || true
    rm -f "$backup/alloy-added-to-adm"
  fi
  echo "Rolled back: $AGENT_SERVICE running again, Alloy stopped and disabled."
  echo "Left in place: the alloy package (held), the Grafana apt source and key, /etc/alloy/config.alloy and"
  echo "/etc/default/alloy as convert wrote them (the originals are in ${first:-the first backup}/alloy-before)."
}

case "${1:-}" in
  backup) do_backup ;; install) do_install ;; convert) do_convert ;;
  cutover) do_cutover ;; verify) do_verify ;; rollback) do_rollback ;;
  varlog) varlog_targets "${2:-$AGENT_CONFIG}" ;;
  *) sed -n '2,27p' "$0"; exit 2 ;;
esac
