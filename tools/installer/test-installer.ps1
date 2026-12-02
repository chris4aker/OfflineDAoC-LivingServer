# End-to-end checks of the Living Server Setup exe on a real Windows PC (GitHub's windows runners in CI):
# a real download of Offline DAoC from shadowofze's releases, then every path Setup takes with it.
#
#   powershell -File tools\installer\test-installer.ps1 -Exe dist\LivingServer-Setup-1.0-beta.exe -Package payload\LivingServer.zip -Work C:\lstest
#
# Scenarios (all by default, in this order, sharing one download cache):
#   fresh     new install of the b edition with Living Server; scan; run again (already installed); refuse while the
#             game runs; remove; reinstall; refuse a hand-changed server, then -Force
#   update036 shadowofze's 0.36b installed with his own downloader, the 0.36 Social Expansion build on top, then Setup:
#             released server back, official update to 0.37, Living Server
#   client    new install with the 0.37c new client (about 33 GB), Living Server in both launchers
#   resume    Stop part-way through the download; kill Setup mid-download and mid-unpack (a crash); then finish
#   import    shadowofze's 0.35b, then a new install that brings its progress over
#   freshcopy a 0.36b game with a game file changed by hand: the update refuses, then a fresh copy with the progress
#   netfx     .NET Framework 3.5 turned on through Setup (informational where the runner can't turn it off first)
#   smoke     the installed game's server starts with Living Server (FORK_BUILD in its log) and a login works
#   ui        the real window, driven page by page through a new install (--autopilot), with pictures
#   newest    (no game needed) which package Setup installs: a newer one from GitHub's newest release, the embedded one
#             with --no-update, and the embedded one when the release's digest is wrong or missing
#   classoff  (after fresh, 1.2) the new install is the 0.37 edition (classes / enable_sluaghbinder False, the classic
#             game.dll), and its installed server, on a playtester copy of that world, refuses the Sluaghbinder at
#             character creation, makes a classic class, and keeps a character over a restart (-Playtester); the
#             world passes source/tools/check_release_edition.py (#848)
#   update114 (1.2) Living Server 1.1.4's own published Setup (-FromSetup) installs a new 1.1.4 game; a character, a
#             gamebot roster and changed settings are seeded (seed_progress.py); this Setup updates the game; everything
#             seeded must be kept, also after the updated server's first start (smoke on the updated game)
#   update12  (1.2.1) the same from Living Server 1.2's published Setup (-FromSetup LivingServer-Setup-1.2.exe)
#   update121 (1.2.2) the same from Living Server 1.2.1's published Setup (-FromSetup LivingServer-Setup-1.2.1.exe)
#
# Every run except "newest" passes --no-update, so Setup installs the package it embeds and the checks below hold.
param(
    [Parameter(Mandatory)] [string]$Exe,
    [Parameter(Mandatory)] [string]$Package,
    [string]$Work = 'C:\lstest',
    [string[]]$Scenario = @('fresh', 'update036'),
    [string]$Shots = '',
    # update114 / update12 / update121: the earlier Living Server's published Setup exe (LivingServer-Setup-1.1.4-beta.exe, -1.2.exe, -1.2.1.exe)
    [string]$FromSetup = '',
    # classoff: the built playtester (source/tools/DAoCLivingServer.Playtester/bin/Release/net10.0/DAoCLivingServer.Playtester.dll)
    [string]$Playtester = ''
)
$ErrorActionPreference = 'Stop'
$Exe = (Resolve-Path $Exe).Path
$Package = (Resolve-Path $Package).Path
$root = Join-Path $Work 'games'
$logs = Join-Path $Work 'logs'
New-Item -ItemType Directory -Force -Path $root, $logs | Out-Null
$failures = New-Object System.Collections.Generic.List[string]
$script:n = 0

function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host "  PASS  $what" -ForegroundColor Green }
    else { Write-Host "  FAIL  $what" -ForegroundColor Red; $failures.Add($what) }
}

# Runs a console program and returns all it printed, stdout and stderr, as text; $LASTEXITCODE stays its exit code.
# With $ErrorActionPreference = 'Stop', Windows PowerShell turns the first stderr line of a native program run with 2>&1
# (a Python traceback, say) into a terminating NativeCommandError: the whole test then stopped and showed only
# "python.exe : Traceback (most recent call last):" (e2e-resume on PR #270). Here that text is kept and shown instead.
function Run-Native([string]$file, [object[]]$argList) {
    $saved = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { return (& $file @argList 2>&1 | ForEach-Object { "$_" } | Out-String) }
    finally { $ErrorActionPreference = $saved }
}

function Sha([string]$p) { (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant() }

# BUILD-INFO.txt of the package the exe embeds
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($Package)
$info = @{}
try {
    $entry = $zip.Entries | Where-Object { $_.FullName -match '^[^/]+/BUILD-INFO\.txt$' } | Select-Object -First 1
    $reader = New-Object IO.StreamReader($entry.Open())
    foreach ($line in ($reader.ReadToEnd() -split "`r?`n")) { if ($line -match '^\s*([^=#]+?)\s*=\s*(.*?)\s*$') { $info[$Matches[1]] = $Matches[2] } }
    $reader.Dispose()
    $pkgRoot = $entry.FullName.Split('/')[0]
} finally { $zip.Dispose() }
Write-Host "Package $($info['BuildName']) for $($info['BaseRelease']) (root folder $pkgRoot)"

function Setup([string]$name, [string[]]$argList, [switch]$CheckNewest, [string]$With = '') {
    $script:n++
    $setupExe = if ($With) { $With } else { $Exe }
    $log = Join-Path $logs ('{0:00}-{1}.log' -f $script:n, $name)
    $all = @('--silent') + $(if ($CheckNewest) { @() } else { @('--no-update') }) + $argList + @('--log', $log)
    Write-Host ''
    Write-Host "== $name : Setup $($all -join ' ')" -ForegroundColor Cyan
    $start = Get-Date
    $p = Start-Process -FilePath $setupExe -ArgumentList ($all | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -Wait -PassThru -NoNewWindow
    $text = if (Test-Path $log) { Get-Content -LiteralPath $log -Raw } else { '' }
    $tail = ($text -split "`r?`n" | Where-Object { $_ -match 'STEP |RESULT |\[ *\d+%\]|FAILED|NOTHING WAS CHANGED' } | Select-Object -Last 40) -join "`n"
    Write-Host $tail
    Write-Host ("   exit {0} after {1:N0} s" -f $p.ExitCode, ((Get-Date) - $start).TotalSeconds)
    return [pscustomobject]@{ Code = $p.ExitCode; Log = $text }
}

function Start-Setup([string]$name, [string[]]$argList) {
    $script:n++
    $log = Join-Path $logs ('{0:00}-{1}.log' -f $script:n, $name)
    $all = @('--silent', '--no-update') + $argList + @('--log', $log)
    Write-Host ''
    Write-Host "== $name : Setup $($all -join ' ') (in the background)" -ForegroundColor Cyan
    $p = Start-Process -FilePath $Exe -ArgumentList ($all | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -PassThru -NoNewWindow
    return [pscustomobject]@{ Process = $p; Log = $log }
}

# Kills Setup with everything it started (PowerShell, curl, the patcher), like a crash or a power cut.
function Crash($run, [string]$pattern, [int]$timeoutSec = 900) {
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    while ((Get-Date) -lt $deadline -and !$run.Process.HasExited) {
        if ((Test-Path $run.Log) -and ((Get-Content -LiteralPath $run.Log -Raw) -match $pattern)) { break }
        Start-Sleep -Milliseconds 300
    }
    $hit = (Test-Path $run.Log) -and ((Get-Content -LiteralPath $run.Log -Raw) -match $pattern)
    if (!$run.Process.HasExited) { & taskkill.exe /PID $run.Process.Id /T /F | Out-Null }
    Start-Sleep 2
    Write-Host "   killed Setup when its log matched '$pattern': $hit"
    return $hit
}

function Assert-LivingServer([string]$game, [string]$what) {
    foreach ($f in 'runtime\server', 'runtime\server\lib', 'runtime\server\win-x64') {
        $dll = Join-Path $game "$f\GameServer.dll"
        if (Test-Path $dll) { Check ((Sha $dll) -eq $info['GameServer.dll'].ToLowerInvariant()) "$what : $f\GameServer.dll is the Living Server build" }
    }
    # DAoCLivingServer.dll from 1.2.3 (#641), with OfflineDAoC.exe a copy of its apphost; OfflineDAoC.dll before.
    $dll = if ($info['launcher/DAoCLivingServer.dll']) { 'DAoCLivingServer.dll' } else { 'OfflineDAoC.dll' }
    Check ((Sha (Join-Path $game "runtime\$dll")) -eq $info["launcher/$dll"].ToLowerInvariant()) "$what : the launcher has the Living Server tab"
    if ($info['launcher/OfflineDAoC.exe']) {
        Check ((Sha (Join-Path $game 'runtime\OfflineDAoC.exe')) -eq $info['launcher/OfflineDAoC.exe'].ToLowerInvariant()) "$what : OfflineDAoC.exe opens the new launcher"
    }
    if (Test-Path (Join-Path $game "new-client\runtime\$dll")) {
        Check ((Sha (Join-Path $game "new-client\runtime\$dll")) -eq $info["launcher/$dll"].ToLowerInvariant()) "$what : the new client's launcher has the Living Server tab"
    }
    Check (Test-Path (Join-Path $game "$pkgRoot\ROLLBACK.cmd")) "$what : the package folder (with ROLLBACK.cmd) is in the game"
    $rec = Get-ChildItem (Join-Path $game 'runtime\server\deployment-backups') -Directory -Filter 'fork-build-*' | Sort-Object Name | Select-Object -Last 1
    Check ($rec -and (Get-Content (Join-Path $rec.FullName 'install-record.json') -Raw | ConvertFrom-Json).BuildName -eq $info['BuildName']) "$what : the install record names $($info['BuildName'])"
}

# Starts a copy of the installed game's server and logs in like ENTER REALM (smoke_release_037.py); returns its output.
function Smoke-Game([string]$game, [string]$test, [string]$label) {
    Write-Host ''
    Write-Host "== $label : start the installed server and log in ($game)" -ForegroundColor Cyan
    $out = Run-Native 'python' @((Join-Path $PSScriptRoot '..\..\source\tools\smoke_release_037.py'), $game, $test)
    $code = $LASTEXITCODE
    Write-Host $out
    Check ($code -eq 0) "$label : smoke_release_037.py finished (exit $code)"
    Check ($out -match 'PASS: server started') "$label : the installed server starts"
    $fork = Get-ChildItem $test -Recurse -File -Include *.log -ErrorAction SilentlyContinue | Select-String -Pattern "FORK_BUILD name=$([regex]::Escape($info['BuildName']))" -List | Select-Object -First 1
    Check ($null -ne $fork) "$label : its log says FORK_BUILD name=$($info['BuildName'])"
    if ($fork) { Write-Host "   $($fork.Line.Trim())" }
    Check ($out -match 'PASS: ENTER REALM login') "$label : a login like ENTER REALM works"
    return [pscustomobject]@{ Out = $out; Fork = $(if ($fork) { $fork.Line } else { '' }) }
}

# The edition line of make_classoff_copy.py status: "EDITION enable_sluaghbinder=<value> game.dll=<classic|sluaghbinder|...>"
function Edition([string]$game) {
    return (Run-Native 'python' @((Join-Path $PSScriptRoot '..\..\source\tools\make_classoff_copy.py'), 'status', '--game', $game)).Trim()
}

function Latest-InstallRecord([string]$game) {
    $rec = Get-ChildItem (Join-Path $game 'runtime\server\deployment-backups') -Directory -Filter 'fork-build-*' -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -Last 1
    if (!$rec) { return $null }
    return (Get-Content (Join-Path $rec.FullName 'install-record.json') -Raw | ConvertFrom-Json)
}

function Released-ServerHash([string]$game) {
    foreach ($line in Get-Content -LiteralPath (Join-Path $game 'PACKAGE MANIFEST.sha256')) {
        if ($line -match '^([0-9a-fA-F]{64})\s+runtime/server/GameServer\.dll$') { return $Matches[1].ToLowerInvariant() }
    }
}

function Newest-Release([string]$game) {
    $v = Get-Content -LiteralPath (Join-Path $game 'PACKAGE MANIFEST.sha256') | ForEach-Object { if ($_ -match 'docs/RELEASE-(\d+\.\d+)\.md$') { [version]$Matches[1] } } | Sort-Object | Select-Object -Last 1
    return "$v"
}

$base = $info['BaseRelease']
$fresh = Join-Path $root "playable-v$base"
Get-PSDrive -PSProvider FileSystem | Format-Table Name, @{n='FreeGB';e={[math]::Round($_.Free/1GB,1)}}, @{n='UsedGB';e={[math]::Round($_.Used/1GB,1)}} | Out-String | Write-Host

if ($Scenario -contains 'newest') {
    # Beta 1.1.2: Setup asks GitHub for the newest release and installs its package when it is newer than the embedded
    # one, checked against GitHub's SHA-256 digest; anything wrong leaves the embedded package. --info stops after that
    # decision ("WOULD INSTALL <build>"), so no game is needed.
    Write-Host ''
    Write-Host '== newest: which package Setup installs' -ForegroundColor Cyan
    $headers = @{ 'User-Agent' = 'OfflineDAoC-LivingServer-tests' }
    if ($env:GH_TOKEN) { $headers['Authorization'] = "Bearer $env:GH_TOKEN" }
    $latest = Invoke-RestMethod -Uri 'https://api.github.com/repos/chris4aker/OfflineDAoC-LivingServer/releases/latest' -Headers $headers
    function NumberOf([string]$build) {
        $parts = @(($build -replace '^v', '' -replace '-beta.*$', '').Split('.') | ForEach-Object { [int]$_ })
        while ($parts.Count -lt 4) { $parts += 0 }
        return [version]($parts[0..3] -join '.')
    }
    $embedded = $info['BuildName']
    $newestBuild = $latest.tag_name.TrimStart('v')
    $newer = (NumberOf $newestBuild) -gt (NumberOf $embedded)
    Write-Host "   embedded $embedded, GitHub's newest $newestBuild (newer: $newer)"

    $r = Setup 'newest-off' @('--info')
    Check ($r.Code -eq 0 -and $r.Log -match "WOULD INSTALL $([regex]::Escape($embedded)) " -and $r.Log -match 'off \(--no-update\)') 'newest: --no-update installs the embedded package'

    $r = Setup 'newest-on' @('--info') -CheckNewest
    if ($r.Log -match "Couldn't ask GitHub") { Write-Host '   INFO  newest: GitHub did not answer this runner (rate limit?); Setup kept the embedded package as designed' }
    elseif ($newer) {
        Check ($r.Code -eq 0 -and $r.Log -match "WOULD INSTALL $([regex]::Escape($newestBuild)) " -and $r.Log -match 'checked against its SHA-256 digest') "newest: Setup uses GitHub's newer $newestBuild"
    } else {
        Check ($r.Code -eq 0 -and $r.Log -match "WOULD INSTALL $([regex]::Escape($embedded)) " -and $r.Log -match 'it is the newest release') 'newest: the embedded package is the newest, so it stays'
    }

    if ($newer) {
        $asset = @($latest.assets | Where-Object { $_.name -eq "DAoC-LivingServer-$newestBuild.zip" })[0]
        if (!$asset) { $asset = @($latest.assets | Where-Object { $_.name -eq "OfflineDAoC-LivingServer-$newestBuild.zip" })[0] }
        $json = $latest | ConvertTo-Json -Depth 8
        foreach ($case in @(@{ Name = 'wrong'; Digest = '"sha256:' + ('0' * 64) + '"'; Expect = "doesn't match the SHA-256" },
                            @{ Name = 'missing'; Digest = 'null'; Expect = 'no SHA-256 digest' })) {
            $file = Join-Path $Work "release-digest-$($case.Name).json"
            [IO.File]::WriteAllText($file, ($json -replace ('"' + [regex]::Escape($asset.digest) + '"'), $case.Digest))
            $r = Setup "newest-digest-$($case.Name)" @('--info', '--release-json', $file) -CheckNewest
            Check ($r.Code -eq 0 -and $r.Log -match "WOULD INSTALL $([regex]::Escape($embedded)) " -and $r.Log -match [regex]::Escape($case.Expect)) "newest: a $($case.Name) digest is refused and the embedded package is installed"
        }
        # Issue #689 (step 1 of the two-step rule): Setup takes the package from either repository path, in any case,
        # and from nowhere else. GitHub's real redirects serve the accepted ones (the renamed path 301s to the current
        # one), so Setup's download cache is emptied first and each accepted case is a real download through them.
        $cache = Join-Path ([IO.Path]::GetTempPath()) 'LivingServer-Setup-download'
        $current = $asset.browser_download_url
        $tail = $current.Substring($current.IndexOf('/releases/download/'))
        foreach ($case in @(@{ Name = 'renamed'; Repo = 'chris4aker/DAoC-LivingServer'; Accept = $true },
                            @{ Name = 'lowercase'; Repo = 'chris4aker/offlinedaoc-livingserver'; Accept = $true },
                            @{ Name = 'renamed-upper'; Repo = 'CHRIS4AKER/DAOC-LIVINGSERVER'; Accept = $true },
                            @{ Name = 'lookalike'; Repo = 'chris4aker/OfflineDAoC-LivingServer-evil'; Accept = $false },
                            @{ Name = 'renamed-lookalike'; Repo = 'chris4aker/DAoC-LivingServer-evil'; Accept = $false },
                            @{ Name = 'other-owner'; Repo = 'someone-else/DAoC-LivingServer'; Accept = $false },
                            @{ Name = 'other-host'; Url = 'https://objects.githubusercontent.com/chris4aker/DAoC-LivingServer' + $tail; Accept = $false })) {
            $url = if ($case.Url) { $case.Url } else { 'https://github.com/' + $case.Repo + $tail }
            $file = Join-Path $Work "release-repo-$($case.Name).json"
            [IO.File]::WriteAllText($file, $json.Replace('"' + $current + '"', '"' + $url + '"'))
            if ($case.Accept) { Remove-Item -LiteralPath $cache -Recurse -Force -ErrorAction SilentlyContinue }
            $r = Setup "newest-repo-$($case.Name)" @('--info', '--release-json', $file) -CheckNewest
            if ($case.Accept) {
                Check ($r.Code -eq 0 -and $r.Log -match "WOULD INSTALL $([regex]::Escape($newestBuild)) " -and $r.Log -match 'checked against its SHA-256 digest') "newest: a package under $url is downloaded and used (#689)"
            } else {
                Check ($r.Code -eq 0 -and $r.Log -match "WOULD INSTALL $([regex]::Escape($embedded)) " -and $r.Log -match "isn't one of this project's release files") "newest: a package under $url is refused before downloading; the embedded one is installed (#689)"
            }
        }
    } else { Write-Host '   INFO  newest: the embedded package is not older than GitHub''s newest, so the digest and repository path cases were not run' }

    # Issue #684: the navmesh-vN release (CI's navmesh set, zip parts and a manifest, no game package) is never a game
    # update, even published by mistake as a full release and GitHub's newest. Setup keeps the embedded package.
    $navmesh = '{"tag_name":"navmesh-v1","name":"Navmesh set v1","prerelease":false,"draft":false,"html_url":"https://github.com/chris4aker/OfflineDAoC-LivingServer/releases/tag/navmesh-v1","body":"CI only",' +
        '"assets":[{"name":"navmesh-v1.part01.zip","size":1900000,"digest":"sha256:' + ('1' * 64) + '","browser_download_url":"https://github.com/chris4aker/OfflineDAoC-LivingServer/releases/download/navmesh-v1/navmesh-v1.part01.zip"},' +
        '{"name":"navmesh-manifest.json","size":900,"digest":"sha256:' + ('2' * 64) + '","browser_download_url":"https://github.com/chris4aker/OfflineDAoC-LivingServer/releases/download/navmesh-v1/navmesh-manifest.json"}]}'
    $file = Join-Path $Work 'release-navmesh.json'
    [IO.File]::WriteAllText($file, $navmesh)
    $r = Setup 'newest-navmesh-release' @('--info', '--release-json', $file) -CheckNewest
    Check ($r.Code -eq 0 -and $r.Log -match "WOULD INSTALL $([regex]::Escape($embedded)) " -and $r.Log -match 'it is the newest release' -and $r.Log -notmatch 'downloading navmesh') 'newest: the navmesh-v1 release is never a game package; the embedded one is installed'

    # 1.1.3: a busy GitHub download server (429/5xx) is retried by Setup itself; a dropped connection and anything else
    # still go to Try again. The messages are the real forms from Windows PowerShell 5.1, PowerShell 7 and curl.exe.
    $cases = @(
        @{ Msg = 'The remote server returned an error: (503) Server Unavailable.'; Expect = 'busy' },
        @{ Msg = 'Response status code does not indicate success: 503 (Service Unavailable).'; Expect = 'busy' },
        @{ Msg = 'The remote server returned an error: (502) Bad Gateway.'; Expect = 'busy' },
        @{ Msg = 'The remote server returned an error: (429) Too Many Requests.'; Expect = 'busy' },
        @{ Msg = 'curl: (22) The requested URL returned error: 504'; Expect = 'busy' },
        @{ Msg = 'The remote name could not be resolved: ''github.com'''; Expect = 'network' },
        @{ Msg = 'The operation has timed out.'; Expect = 'network' },
        @{ Msg = 'The remote server returned an error: (404) Not Found.'; Expect = 'other' },
        @{ Msg = 'Sluaghbinder patch verification failed.'; Expect = 'other' }
    )
    $i = 0
    foreach ($case in $cases) {
        $i++
        $r = Setup "busy-classify-$i" @('--classify-download-error', $case.Msg)
        Check ($r.Code -eq 0 -and $r.Log -match "DOWNLOAD ERROR CLASS $($case.Expect)\b") "download errors: '$($case.Msg)' is $($case.Expect)"
    }
}

if ($Scenario -contains 'fresh') {
    $r = Setup 'fresh-install' @('--new', '--dest', $fresh)
    Check ($r.Code -eq 0) 'fresh: Setup finished'
    Check ((Newest-Release $fresh) -eq $base) "fresh: the game is Offline DAoC $base"
    Check (Test-Path (Join-Path $fresh 'EDITION.txt')) 'fresh: the original classes (EDITION.txt); the b edition is no longer offered'
    Assert-LivingServer $fresh 'fresh'
    $desk = [Environment]::GetFolderPath('DesktopDirectory')
    Check (Test-Path (Join-Path $desk 'DAoC - Living Server.lnk')) 'fresh: desktop shortcut'
    Check (Test-Path (Join-Path ([Environment]::GetFolderPath('Programs')) 'DAoC - Living Server\DAoC - Living Server.lnk')) 'fresh: Start menu shortcut'
    $lnk = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $desk 'DAoC - Living Server.lnk'))
    Check ($lnk.IconLocation -like '*runtime\living-server.ico*' -and (Test-Path (Join-Path $fresh 'runtime\living-server.ico'))) "fresh: the shortcut has Living Server's icon ($($lnk.IconLocation))"
    $setupDir = Join-Path $root 'Living Server setup files'
    Check (Test-Path (Join-Path $setupDir 'Get-OfflineDAoC.ps1')) 'fresh: the official downloader sits in the setup files folder'
    # Setup's own downloader leaves no unfinished copy of a part beside it, also when it stopped part-way and the original
    # script fetched the parts (#677: about 4.8 GB of pre-sized .partial files stayed, and C: ran out in update036)
    $left = @(Get-ChildItem (Join-Path $setupDir '.downloads') -Recurse -File -Filter '*.partial*' -ErrorAction SilentlyContinue)
    Check ($left.Count -eq 0) "fresh: no unfinished download files are left in the setup files folder ($(($left | ForEach-Object { $_.Name }) -join ', '))"
    if ($r.Log -match "download: Setup's downloader stopped") { Write-Host "   (Setup's downloader stopped and the original one took over in this run)" }
    # the steps were recognised from the downloader's own output, not only marked done at the end
    Check ($r.Log -match '\] Downloading the base game \| [\d.]+ (MB|GB) of ') 'fresh: download progress measured in bytes'
    Check ($r.Log -match '\] Unpacking the game \| [\d.]+ (MB|GB) of ') 'fresh: unpacking progress measured in bytes'
    Check ($r.Log -match '\] Updating the game files') 'fresh: the official update step recognised from its output'
    # A first install turns every Living Server feature on at the suggested settings (owner 2026-10-28).
    # (A package from before Beta 1.1 has a launcher without the settings mode: Setup says so and goes on.)
    Check (($r.Log -match 'Recommended settings: exit 0') -or ($r.Log -match 'Recommended settings: this launcher has no settings mode')) 'fresh: every Living Server feature turned on at the suggested settings (or skipped for an older launcher)'

    $r = Setup 'scan' @('--scan', '--game', $fresh)
    Check ($r.Log -match [regex]::Escape("GAME $fresh | $base | LivingServer=ThisBuild")) 'scan: the game is found as this build'

    $r = Setup 'again' @('--game', $fresh, '--no-shortcuts')
    Check ($r.Code -eq 0 -and $r.Log -match 'Already installed') 'again: a second run changes nothing'

    # a program named like the launcher is running: Setup must refuse before touching anything
    $fake = Join-Path $Work 'OfflineDAoC.exe'
    Copy-Item "$env:SystemRoot\System32\ping.exe" $fake -Force
    $running = Start-Process -FilePath $fake -ArgumentList '-n 120 127.0.0.1' -PassThru -WindowStyle Hidden
    Start-Sleep 2
    $r = Setup 'while-running' @('--game', $fresh, '--no-shortcuts')
    Check ($r.Code -eq 1 -and $r.Log -match 'still running') 'running: Setup refuses while Offline DAoC runs'
    Stop-Process -Id $running.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep 1

    $r = Setup 'remove' @('--game', $fresh, '--remove')
    $released = Released-ServerHash $fresh
    Check ($r.Code -eq 0) 'remove: Setup finished'
    Check ((Sha (Join-Path $fresh 'runtime\server\GameServer.dll')) -eq $released) 'remove: the released server is back'
    $r = Setup 'scan-after-remove' @('--scan', '--game', $fresh)
    Check ($r.Log -match [regex]::Escape("GAME $fresh | $base | LivingServer=None")) 'remove: the game scans as plain Offline DAoC'

    $r = Setup 'reinstall' @('--game', $fresh, '--no-shortcuts')
    Check ($r.Code -eq 0) 'reinstall: Setup finished'
    Assert-LivingServer $fresh 'reinstall'

    # a server file changed by hand: refused, then replaced with --force (backed up)
    $r = Setup 'remove-again' @('--game', $fresh, '--remove')
    $lib = Join-Path $fresh 'runtime\server\lib\GameServer.dll'
    [IO.File]::AppendAllText($lib, ' ')
    $changed = Sha $lib
    $r = Setup 'changed-by-hand' @('--game', $fresh, '--no-shortcuts')
    Check ($r.Code -eq 1 -and $r.Log -match '\[can --force\]') 'changed: Setup refuses a hand-changed server and offers to replace it'
    $r = Setup 'force' @('--game', $fresh, '--no-shortcuts', '--force')
    Check ($r.Code -eq 0) 'force: Setup replaces it'
    Assert-LivingServer $fresh 'force'
    $backup = Get-ChildItem (Join-Path $fresh 'runtime\server\deployment-backups') -Directory -Filter 'fork-build-*' | Sort-Object Name | Select-Object -Last 1
    Check ((Sha (Join-Path $backup.FullName 'runtime_server_lib\GameServer.dll')) -eq $changed) 'force: the hand-changed file was backed up'
}

if ($Scenario -contains 'update036') {
    $old = Join-Path $root 'playable-v0.36b'
    $setupDir = Join-Path $root 'Living Server setup files'
    New-Item -ItemType Directory -Force -Path $setupDir | Out-Null
    $repoDownloader = Join-Path $PSScriptRoot '..\..\Get-OfflineDAoC.ps1'
    Copy-Item $repoDownloader (Join-Path $setupDir 'Get-OfflineDAoC.ps1') -Force
    Write-Host ''
    Write-Host '== update036: shadowofze''s own downloader installs 0.36b (same download cache)' -ForegroundColor Cyan
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $setupDir 'Get-OfflineDAoC.ps1') -ReleaseVersion 0.36b -Destination $old | Select-Object -Last 3
    Check ((Newest-Release $old) -eq '0.36') 'update036: a 0.36b game to start from'

    # the 0.36 Social Expansion build on it, as players had it
    $seZip = Join-Path $Work 'se.zip'
    Invoke-WebRequest -UseBasicParsing 'https://github.com/chris4aker/OfflineDAoC-LivingServer/releases/download/v0.36-se.1/OfflineDAoC-SocialExpansion-0.36-se.1.zip' -OutFile $seZip
    Expand-Archive $seZip -DestinationPath $old -Force
    $seDir = Get-ChildItem $old -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'install-server-build.ps1') } | Select-Object -First 1
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $seDir.FullName 'install-server-build.ps1') -GameFolder $old | Select-Object -Last 3
    $r = Setup 'scan-036' @('--scan', '--game', $old)
    Check ($r.Log -match 'LivingServer=OtherBuild \(0\.36-se\.1\)') 'update036: the Social Expansion build is recognised'

    $r = Setup 'update-036-to-base' @('--game', $old, '--no-shortcuts')
    Check ($r.Code -eq 0) 'update036: Setup finished'
    Check ($r.Log -match 'STEP Done: Put the released server back') 'update036: the released server went back first'
    Check ((Newest-Release $old) -eq $base) "update036: the game is Offline DAoC $base now"
    Assert-LivingServer $old 'update036'
}


if ($Scenario -contains 'client') {
    $game = Join-Path $root "playable-v$($base)c"
    $r = Setup 'new-client-install' @('--new', '--dest', $game, '--new-client', '--no-shortcuts')
    Check ($r.Code -eq 0) 'client: Setup finished'
    Check ((Newest-Release $game) -eq $base) "client: the game is Offline DAoC $base"
    Check ((Sha (Join-Path $game 'new-client\VERSION.txt')) -eq '230e6013e920273c7a399b892b92ab91cfa1381e61e845cb8f89b1692b283244') "client: the new client has its $base update"
    Check (Test-Path (Join-Path $game 'START OFFLINE DAOC - NEW CLIENT.cmd')) 'client: the new client start file'
    Check ($r.Log -match '\] Download and unpack the new client|Downloading the new client, part') 'client: the client step was recognised from the output'
    Assert-LivingServer $game 'client'
    $r = Setup 'scan-client' @('--scan', '--game', $game)
    Check ($r.Log -match [regex]::Escape("GAME $game | $($base)c | LivingServer=ThisBuild")) 'client: scans as this build'
    $script:smokeGame = $game
}

if ($Scenario -contains 'resume') {
    $game = Join-Path $root "playable-resume"
    $r = Setup 'stop-mid-download' @('--new', '--dest', $game, '--no-shortcuts', '--stop-after-seconds', '12')
    Check ($r.Code -eq 2 -and $r.Log -match 'RESULT Cancelled') 'resume: Stop during the download ends as stopped'
    $cache = Join-Path $root 'Living Server setup files\.downloads'
    $partial = (Get-ChildItem $cache -Recurse -File -Filter '*.zip.0*' -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
    Check ($partial -gt 0) ("resume: downloaded parts are kept ({0:N0} MB)" -f ($partial / 1MB))

    $run = Start-Setup 'crash-mid-download' @('--new', '--dest', $game, '--no-shortcuts')
    $hit = Crash $run '\] Downloading the base game \| [\d.]+ GB of'
    Check $hit 'resume: Setup was killed part-way through the download'

    $run = Start-Setup 'crash-mid-unpack' @('--new', '--dest', $game, '--no-shortcuts')
    $hit = Crash $run '\] Unpacking the game \| [\d.]+ (MB|GB) of'
    Check $hit 'resume: Setup was killed part-way through unpacking'

    $r = Setup 'finish-after-crashes' @('--new', '--dest', $game, '--no-shortcuts')
    Check ($r.Code -eq 0) 'resume: the next run finishes'
    Check ($r.Log -match 'NOTE An unfinished copy from an earlier attempt was moved aside') 'resume: the half-unpacked copy was moved aside, not deleted'
    Check (@(Get-ChildItem $root -Directory -Filter 'playable-resume.unfinished-*').Count -ge 1) 'resume: the moved copy is still there'
    Assert-LivingServer $game 'resume'
    $script:smokeGame = $game
}

if ($Scenario -contains 'import') {
    $old = Join-Path $root 'playable-v0.35b'
    $setupDir = Join-Path $root 'Living Server setup files'
    New-Item -ItemType Directory -Force -Path $setupDir | Out-Null
    Copy-Item (Join-Path $PSScriptRoot '..\..\Get-OfflineDAoC.ps1') (Join-Path $setupDir 'Get-OfflineDAoC.ps1') -Force
    Write-Host ''
    Write-Host '== import: shadowofze''s own downloader installs 0.35b' -ForegroundColor Cyan
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $setupDir 'Get-OfflineDAoC.ps1') -ReleaseVersion 0.35b -Destination $old | Select-Object -Last 2
    $oldDb = Join-Path $old 'runtime\data\opendaoc.sqlite3.db'
    $before = Sha $oldDb
    $game = Join-Path $root 'playable-import'
    $r = Setup 'new-with-import' @('--new', '--dest', $game, '--no-shortcuts', '--import-from', $old)
    Check ($r.Code -eq 0) 'import: Setup finished'
    Check ($r.Log -match 'STEP Done: Bring your characters over') 'import: the progress import ran'
    Check (Test-Path (Join-Path $game 'PROGRESS IMPORT REPORT.txt')) 'import: the importer wrote its report'
    Check ((Sha $oldDb) -eq $before) 'import: the old game''s world was only read'
    Assert-LivingServer $game 'import'
}

if ($Scenario -contains 'freshcopy') {
    $old = Join-Path $root 'playable-v0.36b'
    $setupDir = Join-Path $root 'Living Server setup files'
    New-Item -ItemType Directory -Force -Path $setupDir | Out-Null
    Copy-Item (Join-Path $PSScriptRoot '..\..\Get-OfflineDAoC.ps1') (Join-Path $setupDir 'Get-OfflineDAoC.ps1') -Force
    if (!(Test-Path $old)) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $setupDir 'Get-OfflineDAoC.ps1') -ReleaseVersion 0.36b -Destination $old | Select-Object -Last 2
    }
    $quests = Join-Path $old 'runtime\server\classic-quests.json'
    [IO.File]::AppendAllText($quests, ' ')
    $changed = Sha $quests
    $r = Setup 'update-changed-game' @('--game', $old, '--no-shortcuts')
    Check ($r.Code -eq 1 -and $r.Log -match '\[can --fresh-copy\]') 'freshcopy: the update refuses a hand-changed game file and offers a fresh copy'
    Check ($r.Log -match 'RESULT Failed: [^|]*(Nothing was changed|not the|changed)') 'freshcopy: the player sees the downloader''s own message, not a script position'
    $r = Setup 'fresh-copy' @('--game', $old, '--no-shortcuts', '--fresh-copy')
    Check ($r.Code -eq 0) 'freshcopy: Setup finished'
    $copy = if ($r.Log -match 'RESULT Success \| game (.+)') { $Matches[1].Trim() } else { '' }
    Check ($copy -and $copy -ne $old -and (Test-Path $copy)) "freshcopy: the game went to a new folder ($copy)"
    if ($copy -and (Test-Path $copy)) {
        Check ((Newest-Release $copy) -eq $base) "freshcopy: the new folder is Offline DAoC $base"
        Assert-LivingServer $copy 'freshcopy'
    }
    Check ((Sha $quests) -eq $changed) 'freshcopy: the old folder was left as it was'
}

if ($Scenario -contains 'netfx') {
    $game = if ($script:smokeGame) { $script:smokeGame } else { $fresh }
    $state = (& dism.exe /online /get-featureinfo /featurename:NetFx3 /English | Select-String 'State :').ToString()
    Write-Host "   .NET 3.5 before: $state"
    if ($state -match 'Enabled') {
        & dism.exe /online /disable-feature /featurename:NetFx3 /norestart /quiet | Out-Null
        $state = (& dism.exe /online /get-featureinfo /featurename:NetFx3 /English | Select-String 'State :').ToString()
        Write-Host "   after turning it off for the test: $state"
    }
    $r = Setup 'netfx' @('--game', $game, '--no-shortcuts', '--netfx')
    $after = (& dism.exe /online /get-featureinfo /featurename:NetFx3 /English | Select-String 'State :').ToString()
    Write-Host "   .NET 3.5 after Setup: $after"
    Write-Host ("   INFO  netfx: Setup's step: " + (($r.Log -split "`r?`n" | Where-Object { $_ -match 'STEP .*NET Framework' }) -join ' / '))
    if ($state -notmatch 'Enabled') { Check ($after -match 'Enabled' -or $after -match 'Enable Pending') 'netfx: Setup turned .NET Framework 3.5 on' }
    else { Write-Host '   INFO  netfx: the runner kept it on, so turning it on could not be tested here' }
}

if ($Scenario -contains 'smoke') {
    $game = if ($script:smokeGame) { $script:smokeGame } else { $fresh }
    $null = Smoke-Game $game (Join-Path $Work 'smoke') 'smoke'
}

if ($Scenario -contains 'classoff') {
    # 1.2 (owner decision 8, docs/INSTALL-CHECKS-1.2.md): the game a new player gets is the 0.37 edition, class off.
    $game = if ($script:smokeGame) { $script:smokeGame } else { $fresh }
    Write-Host ''
    Write-Host "== classoff: the 0.37 edition with this build ($game)" -ForegroundColor Cyan
    $edition = Edition $game
    Write-Host "   $edition"
    Check ($edition -match 'enable_sluaghbinder=False\b') 'classoff: the new world has classes / enable_sluaghbinder False'
    Check ($edition -match 'game\.dll=classic\b') 'classoff: the client is the 0.37 game.dll (no Sluaghbinder patches)'
    Check ($edition -match 'CUSTOM-CLASS characters=0 gamebots=0') 'classoff: no Sluaghbinder character or gamebot in the new world'
    # #848 (owner decision 2A): the release world check: exactly one enable_sluaghbinder row, False; no Sluaghbinder
    # trainer or wisp; no class-63 character or gamebot rows.
    $editionCheck = Run-Native 'python' @((Join-Path $PSScriptRoot '..\..\source\tools\check_release_edition.py'), '--game', $game)
    $editionCode = $LASTEXITCODE
    Write-Host "   $($editionCheck.Trim())"
    Check ($editionCode -eq 0) "classoff: check_release_edition.py passes on the new world (exit $editionCode)"
    $world = Join-Path $Work 'classoff-world.db'
    $report = Join-Path $Work 'playtest-classoff'
    if (Test-Path $world) { Remove-Item -Force $world }
    # A playtester copy of the installed world: its saves emptied as a release's are, the edition's own switch kept.
    $made = Run-Native 'python' @((Join-Path $PSScriptRoot '..\..\source\tools\make_test_world.py'), 'from-release', '--world', (Join-Path $game 'runtime\data\opendaoc.sqlite3.db'), '--out', $world, '--bots-per-realm', '0')
    Check ($LASTEXITCODE -eq 0 -and $made -match '"enable_sluaghbinder": "off"') 'classoff: a playtester copy of the installed world, switch still off'
    if (!$Playtester -or !(Test-Path $Playtester)) {
        Check $false "classoff: the playtester is built (-Playtester '$Playtester')"
    } else {
        $pt = Run-Native 'dotnet' @($Playtester, 'run', '--world', $world, '--server-dir', (Join-Path $game 'runtime\server'), '--scenarios', 'class-switch,login-save-restart', '--out', $report)
        $code = $LASTEXITCODE
        Write-Host $pt
        Check ($code -eq 0) "classoff: the playtester's class-switch and login-save-restart passed on the installed server (exit $code)"
        Check ($pt -match 'Passed\s+class-switch') 'classoff: character creation offers no Sluaghbinder (62, 63 and 16 refused; a Naturalist made)'
        Check ($pt -match 'edition: class off') 'classoff: the scenario ran the class-off rules'
        $line = Get-ChildItem $report -Filter 'server-console-*.log' -ErrorAction SilentlyContinue | Select-String -Pattern 'FORK_BUILD name=' -List | Select-Object -First 1
        Check ($line -and $line.Line -match 'sluaghbinder=off') "classoff: the server's FORK_BUILD line says sluaghbinder=off"
        if ($line) { Write-Host "   $($line.Line.Trim())" }
    }
}

# An earlier Living Server's own published Setup (-FromSetup) installs a new game of that build, which is seeded, then
# this Setup updates it and everything seeded must be kept (update114 from 1.2, update12 from 1.2.1, update121 from 1.2.2).
function Update-From([string]$label, [string]$fromBuild) {
    $game = Join-Path $root "playable-$label"
    $record = Join-Path $Work "$label-seed.json"
    $seedTool = Join-Path $PSScriptRoot 'seed_progress.py'
    $shown = $fromBuild -replace '-beta$', ''
    if (!$FromSetup -or !(Test-Path $FromSetup)) { Check $false "${label}: $shown's Setup is given (-FromSetup '$FromSetup')"; return }
    $r = Setup "$label-install-$shown" @('--new', '--dest', $game, '--no-shortcuts') -With (Resolve-Path $FromSetup).Path
    Check ($r.Code -eq 0) "${label}: $shown's Setup installed a new game"
    $before = Latest-InstallRecord $game
    Check ($before -and $before.BuildName -eq $fromBuild) "${label}: the game has Living Server $shown ($($before.BuildName))"
    $seeded = Run-Native 'python' @($seedTool, 'seed', '--game', $game, '--record', $record)
    Write-Host "   $($seeded.Trim())"
    Check ($LASTEXITCODE -eq 0) "${label}: a character, a gamebot roster and changed settings seeded"
    $r = Setup "scan-$label" @('--scan', '--game', $game)
    Check ($r.Log -match ('LivingServer=OtherBuild \(' + [regex]::Escape($fromBuild) + '\)')) "${label}: this Setup recognises the $shown build"

    $r = Setup "$label-to-this-build" @('--game', $game, '--no-shortcuts')
    Check ($r.Code -eq 0) "${label}: Setup updated the game"
    Assert-LivingServer $game $label
    Check ($r.Log -notmatch 'Recommended settings: exit') "${label}: the player's own settings were not replaced by the suggested ones"
    $kept = Run-Native 'python' @($seedTool, 'check', '--game', $game, '--record', $record)
    Write-Host $kept
    Check ($LASTEXITCODE -eq 0) "${label}: the character, its item, the roster, the settings and the files were kept"

    $smokeDir = Join-Path $Work "smoke-$label"
    $null = Smoke-Game $game $smokeDir $label
    $kept = Run-Native 'python' @($seedTool, 'check', '--game', $game, '--record', $record, '--db', (Join-Path $smokeDir 'data\opendaoc.sqlite3.db'))
    Write-Host $kept
    Check ($LASTEXITCODE -eq 0) "${label}: kept after the updated server's first start (the smoke copy of the world)"
}

if ($Scenario -contains 'update114') {
    # 1.2: a player with Living Server 1.1.4 (its published Setup) updates to this build through Setup and keeps their
    # characters and settings.
    Update-From 'update114' '1.1.4-beta'
}

if ($Scenario -contains 'update12') {
    # 1.2.1: the same from Living Server 1.2 (LivingServer-Setup-1.2.exe, the v1.2 release).
    Update-From 'update12' '1.2'
}

if ($Scenario -contains 'update121') {
    # 1.2.2: the same from Living Server 1.2.1 (LivingServer-Setup-1.2.1.exe, the v1.2.1 release).
    Update-From 'update121' '1.2.1'
}

if ($Scenario -contains 'ui') {
    $game = Join-Path $root "playable-ui"
    $shotDir = if ($Shots) { $Shots } else { Join-Path $Work 'autopilot' }
    $log = Join-Path $logs 'ui-autopilot.log'
    Write-Host ''
    Write-Host "== ui: the real window, clicked through a new install" -ForegroundColor Cyan
    $p = Start-Process -FilePath $Exe -ArgumentList '--autopilot', ('"' + $game + '"'), '--no-update', '--shots', ('"' + $shotDir + '"'), '--log', ('"' + $log + '"'), '--minutes', '90' -Wait -PassThru
    Get-Content $log | Where-Object { $_ -match 'autopilot|RESULT|FAILED' } | Select-Object -Last 20 | Write-Host
    Check ($p.ExitCode -eq 0) "ui: the window went from Begin to The realm awaits (exit $($p.ExitCode))"
    Check (@(Get-ChildItem $shotDir -Filter *.png).Count -ge 5) 'ui: a picture of every page'
    if ($p.ExitCode -eq 0) { Assert-LivingServer $game 'ui' }
}

Write-Host ''
Get-PSDrive -PSProvider FileSystem | Format-Table Name, @{n='FreeGB';e={[math]::Round($_.Free/1GB,1)}} | Out-String | Write-Host
if ($failures.Count -gt 0) {
    Write-Host "$($failures.Count) check(s) failed:" -ForegroundColor Red
    $failures | ForEach-Object { Write-Host "  - $_" }
    exit 1
}
Write-Host 'All checks passed.' -ForegroundColor Green
exit 0
