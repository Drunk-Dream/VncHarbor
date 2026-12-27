[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ZipPath
)

$ErrorActionPreference = 'Stop'
$ZipPath = (Resolve-Path -LiteralPath $ZipPath).Path
$isolated = [IO.Directory]::CreateTempSubdirectory('VncHarbor-portable-')
$destination = Join-Path $isolated.FullName 'application'
$cwd = Join-Path $isolated.FullName 'unrelated-working-directory'
New-Item -ItemType Directory -Path $cwd | Out-Null
$exe = Join-Path $destination 'VncHarbor.exe'
$data = Join-Path $destination 'data'
$stderr = Join-Path $isolated.FullName 'stderr.txt'

function Start-Manager([int] $ExpectedExit, [string[]] $RequiredErrors = @()) {
    $process = Start-Process -FilePath $exe -WorkingDirectory $cwd -RedirectStandardError $stderr -PassThru
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        do {
            $process.Refresh()
            if ($process.HasExited) { throw "Portable manager exited before a window appeared: $($process.ExitCode)." }
            if ($process.MainWindowHandle -ne 0) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($process.MainWindowHandle -eq 0) { throw "Portable manager has no window." }
        if ($ExpectedExit -eq 0) {
            if (!(Test-Path -LiteralPath (Join-Path $data '.instance.lock') -PathType Leaf) -or
                (Test-Path -LiteralPath (Join-Path $cwd 'data')) -or
                @(Get-ChildItem -LiteralPath $data -Force -Filter '.write-test-*').Count) {
                throw "Portable data was not initialized beside the running executable."
            }
        } else {
            $errorText = Get-Content -LiteralPath $stderr -Raw
            if (!$errorText -or !($RequiredErrors | Where-Object { $errorText.Contains($_) }) -or !$errorText.Contains($data)) {
                throw "Missing actionable portable data error."
            }
        }
        if (!$process.CloseMainWindow() -or !$process.WaitForExit(15000) -or $process.ExitCode -ne $ExpectedExit) {
            throw "Unexpected manager shutdown (expected $ExpectedExit)."
        }
    } finally {
        try {
            if (!$process.HasExited) {
                # This Process instance is owned by the portable test. Stop
                # its entire tree and use a bounded wait on failure/timeout.
                try { $process.Kill($true) } catch [System.InvalidOperationException] {
                    if (!$process.HasExited) { throw }
                }
                if (!$process.WaitForExit(10000)) { throw "Isolated portable process did not terminate." }
            }
        } finally {
            $process.Dispose()
        }
    }
}

try {
    Expand-Archive -LiteralPath $ZipPath -DestinationPath $destination
    $appHosts = @(Get-ChildItem -LiteralPath $destination -File -Filter '*.exe')
    if ((Test-Path -LiteralPath $data) -or !(Test-Path -LiteralPath $exe -PathType Leaf) -or
        $appHosts.Count -ne 1 -or $appHosts[0].Name -cne 'VncHarbor.exe') {
        throw "Unexpected initial portable layout."
    }
    Start-Manager 0
    $logPath = Join-Path $data 'logs/diagnostics.log'
    if (!(Test-Path -LiteralPath $logPath -PathType Leaf)) { throw "Local diagnostic log missing from portable data." }
    $firstLog = Get-Content -LiteralPath $logPath -Raw
    foreach ($eventName in @('ApplicationStarted','ApplicationInitialization','ConnectionRead','SettingsRead','ApplicationStopped')) {
        if (!$firstLog.Contains(" $eventName ")) { throw "Fresh packaged startup/shutdown missing diagnostic event: $eventName." }
    }
    if ($firstLog.IndexOf($isolated.FullName, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        throw "Fresh packaged startup disclosed its data path."
    }
    # The real, argument-free portable entry point must start in default mode
    # and exit on window close (already checked in Start-Manager 0). If a
    # preference file exists, assert its effective defaults. Absence also
    # means defaults, covered by ApplicationSettings' unit tests.
    $preferencesPath = Join-Path $data 'application.json'
    if (Test-Path -LiteralPath $preferencesPath) {
        $preferences = Get-Content -LiteralPath $preferencesPath -Raw | ConvertFrom-Json
        if ($preferences.theme -cne 'System' -or ($preferences.PSObject.Properties['language'] -and $preferences.language -cne 'System') -or $preferences.minimizeToTray -isnot [bool] -or $preferences.minimizeToTray) {
            throw "Fresh startup changed default language, theme or close behavior."
        }
    }
    foreach ($relative in @('viewer.txt','viewer-managed','connections.json')) {
        if (Test-Path -LiteralPath (Join-Path $data $relative)) {
            throw "Fresh startup unexpectedly configured a Viewer or catalogue: $relative."
        }
    }
    if ($firstLog.Contains(' ViewerLaunch ') -or $firstLog.Contains(' ManagedDownload ')) {
        throw "Fresh startup unexpectedly launched or downloaded a Viewer."
    }

    # Synthetic persistent files only; never interact with actual catalogues or credentials.
    '{"theme":"Dark","minimizeToTray":false}' | Set-Content -LiteralPath (Join-Path $data 'application.json') -Encoding ascii
    '{"Version":1,"Groups":[],"Connections":[{"Id":"8ba0935e-2d09-4a21-a200-0acb0028d209","Name":"Portable sample","Host":"example.invalid","Port":5900}]}' |
        Set-Content -LiteralPath (Join-Path $data 'connections.json') -Encoding ascii
    $persist = @('application.json','connections.json')
    foreach ($folder in @('previews','viewer-managed')) {
        $dir = Join-Path $data $folder
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $file = Join-Path $dir 'upgrade-probe.txt'
        'Synthetic persistence probe' | Set-Content -LiteralPath $file -Encoding ascii
        $persist += "$folder/upgrade-probe.txt"
    }
    $before = @{}
    foreach ($relative in $persist) { $before[$relative] = (Get-FileHash -LiteralPath (Join-Path $data $relative)).Hash }
    Expand-Archive -LiteralPath $ZipPath -DestinationPath $destination -Force
    Start-Manager 0
    $secondLog = Get-Content -LiteralPath $logPath -Raw
    if (!$secondLog.StartsWith($firstLog) -or $secondLog.Length -le $firstLog.Length -or
        $secondLog.Contains('example.invalid') -or $secondLog.Contains('Portable sample') -or
        $secondLog.IndexOf($isolated.FullName, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        throw "Upgrade did not preserve the safe local diagnostic log."
    }
    foreach ($relative in $persist) {
        if ((Get-FileHash -LiteralPath (Join-Path $data $relative)).Hash -ne $before[$relative]) {
            throw "Upgrade changed persisted data: $relative."
        }
    }
    # Existing file occupying the data directory must be left untouched and
    # produce an actionable startup error rather than falling back to AppData.
    Move-Item -LiteralPath $data -Destination (Join-Path $isolated.FullName 'preserved-data')
    'Existing file' | Set-Content -LiteralPath $data -Encoding ascii
    $blockedHash = (Get-FileHash -LiteralPath $data).Hash
    Start-Manager 1 @('Cannot write to the portable data directory','无法写入便携数据目录')
    if ((Get-FileHash -LiteralPath $data).Hash -ne $blockedHash) { throw "Startup overwrote blocked data path." }
    Write-Host "Portable startup smoke: default settings, no automatic Viewer/catalogue creation, actual clean launch from unrelated working directory, safe lifecycle log, package re-extraction preserves data, blocked data path error and normal shutdown passed."
} catch {
    # Keep the failure actionable without emitting raw text (a redaction
    # regression is itself a possible test failure). Only parsed fixed event
    # names, severity and sanitized status/error/code from this fixture.
    foreach ($root in @($data, (Join-Path $isolated.FullName 'preserved-data'))) {
        $diagnostic = Join-Path $root 'logs/diagnostics.log'
        if (!(Test-Path -LiteralPath $diagnostic -PathType Leaf)) { continue }
        Write-Host 'Recent portable fixture diagnostic outcomes:'
        Get-Content -LiteralPath $diagnostic -Tail 24 | ForEach-Object {
            if ($_ -match '^\S+ (Info|Warning|Error) (ApplicationStarted|ApplicationStopped|ApplicationInitialization|SettingsRead|ConnectionRead|SessionRecovery|SessionWrite) session=\d+ run=[0-9a-f]{32} subsystem=(Application|Storage)(?: status=(None|Started|Succeeded|Failed|Canceled|NotFound|Unavailable|Invalid|Rejected|Blocked|Recovered) error=(None|Io|NotFound|Unauthorized|InvalidData|Argument|InvalidOperation|Security|Win32|Network|Timeout|Canceled|Other) hr=(0x[0-9a-fA-F]{8}) code=(-?\d+))?') {
                Write-Host ("{0} {1} subsystem={2} status={3} error={4} hr={5} code={6}" -f $Matches[1],$Matches[2],$Matches[3],$Matches[4],$Matches[5],$Matches[6],$Matches[7])
            }
        }
    }
    throw
} finally {
    $isolated.Delete($true)
}
