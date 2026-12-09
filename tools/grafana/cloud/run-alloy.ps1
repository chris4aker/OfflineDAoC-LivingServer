# Starts this kit's Alloy on Windows (issue #649); copied next to monitoring.env by install.ps1 and started at logon.
# Loads monitoring.env into this process only (nothing is printed) and restarts Alloy if it exits.
$ErrorActionPreference = 'Stop'
$home_ = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $home_
foreach ($line in Get-Content -LiteralPath (Join-Path $home_ 'monitoring.env')) {
    if ($line -match '^\s*([A-Z_][A-Z0-9_]*)=(.*)$') { [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2].Trim().Trim('"'), 'Process') }
}
# #651: the env names are #628's (LOKI_*, OFFLINEDAOC_*) plus PROM_*. The kit 1 names (GC_*, LS_*) are still read for
# one release: an old name fills its new name only when the new one is empty (the same table as run-alloy.sh).
foreach ($pair in @(@('LOKI_URL', 'GC_LOKI_URL'), @('LOKI_USERNAME', 'GC_LOKI_USER'), @('LOKI_PASSWORD', 'GC_TOKEN'),
        @('PROM_URL', 'GC_PROM_URL'), @('PROM_USERNAME', 'GC_PROM_USER'), @('OFFLINEDAOC_LOGS', 'LS_LOG_DIR'),
        @('OFFLINEDAOC_INSTANCE', 'LS_INSTANCE'), @('OFFLINEDAOC_TZ', 'LS_TZ'), @('OFFLINEDAOC_JOB', 'LS_JOB'),
        @('OFFLINEDAOC_ALLOY_ADDR', 'LS_ALLOY_ADDR'), @('PROM_PASSWORD', 'LOKI_PASSWORD'))) {
    $new = [Environment]::GetEnvironmentVariable($pair[0], 'Process'); $old = [Environment]::GetEnvironmentVariable($pair[1], 'Process')
    if (-not $new -and $old) { [Environment]::SetEnvironmentVariable($pair[0], $old, 'Process') }
}
if ($env:LOKI_URL -and $env:LOKI_URL -notmatch '/loki/api/v1/push$') { $env:LOKI_URL = $env:LOKI_URL.TrimEnd('/') + '/loki/api/v1/push' }
if (-not $env:OFFLINEDAOC_ALLOY_ADDR) { $env:OFFLINEDAOC_ALLOY_ADDR = '127.0.0.1:12347' }
$log = Join-Path $home_ 'logs\alloy.log'
while ($true) {
    $p = Start-Process -FilePath (Join-Path $home_ 'bin\alloy.exe') -NoNewWindow -PassThru -Wait `
        -ArgumentList @('run', 'config', "--server.http.listen-addr=$($env:OFFLINEDAOC_ALLOY_ADDR)", '--storage.path=data', '--disable-reporting') `
        -RedirectStandardError $log
    Start-Sleep -Seconds 30
}
