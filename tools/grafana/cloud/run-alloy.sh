#!/usr/bin/env bash
# Started by livingserver-alloy.service (issue #649). The settings come from monitoring.env via EnvironmentFile=;
# nothing is printed.
set -euo pipefail
cd "$(dirname "$0")"
HERE="$(pwd)"  # absolute paths, so detect can tell this Alloy from any other on the PC
# #651: the env names are #628's (LOKI_*, OFFLINEDAOC_*) plus PROM_*. The kit 1 names (GC_*, LS_*) are still read for
# one release: an old name fills its new name only when the new one is empty. ALIASES in tests/test_cloud_kit.py.
alias_env() { local new="$1" old="$2"; if [ -z "${!new:-}" ] && [ -n "${!old:-}" ]; then export "$new=${!old}"; fi; }
alias_env LOKI_URL GC_LOKI_URL; alias_env LOKI_USERNAME GC_LOKI_USER; alias_env LOKI_PASSWORD GC_TOKEN
alias_env PROM_URL GC_PROM_URL; alias_env PROM_USERNAME GC_PROM_USER
alias_env OFFLINEDAOC_LOGS LS_LOG_DIR; alias_env OFFLINEDAOC_INSTANCE LS_INSTANCE; alias_env OFFLINEDAOC_TZ LS_TZ
alias_env OFFLINEDAOC_JOB LS_JOB; alias_env OFFLINEDAOC_ALLOY_ADDR LS_ALLOY_ADDR
alias_env PROM_PASSWORD LOKI_PASSWORD  # one Cloud token with metrics:write and logs:write
# The stack page may give the bare Loki URL; add the push path when it is missing.
case "${LOKI_URL:-}" in */loki/api/v1/push) ;; *) export LOKI_URL="${LOKI_URL%/}/loki/api/v1/push" ;; esac
export OFFLINEDAOC_ALLOY_ADDR="${OFFLINEDAOC_ALLOY_ADDR:-127.0.0.1:12347}"
exec "$HERE/bin/alloy" run "$HERE/config" --server.http.listen-addr="$OFFLINEDAOC_ALLOY_ADDR" --storage.path="$HERE/data" --disable-reporting
