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

function Start-Manager([int] $ExpectedExit, [string] $RequiredError = '') {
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
            if (!$errorText -or !$errorText.Contains($RequiredError) -or !$errorText.Contains($data)) {
                throw "Missing actionable portable data error."
            }
        }
        if (!$process.CloseMainWindow() -or !$process.WaitForExit(15000) -or $process.ExitCode -ne $ExpectedExit) {
            throw "Unexpected manager shutdown (expected $ExpectedExit)."
        }
    } finally {
        if (!$process.HasExited) { Stop-Process -Id $process.Id -Force; $process.WaitForExit() }
        $process.Dispose()
    }
}

try {
    Expand-Archive -LiteralPath $ZipPath -DestinationPath $destination
    if ((Test-Path -LiteralPath $data) -or !(Test-Path -LiteralPath $exe -PathType Leaf) -or
        (Test-Path -LiteralPath (Join-Path $destination 'VncHarbor.App.exe'))) {
        throw "Unexpected initial portable layout."
    }
    Start-Manager 0
    $logPath = Join-Path $data 'logs/diagnostics.log'
    if (!(Test-Path -LiteralPath $logPath -PathType Leaf)) { throw "Local diagnostic log missing from portable data." }
    $firstLog = Get-Content -LiteralPath $logPath -Raw
    if (!$firstLog.Contains('ApplicationStarted') -or !$firstLog.Contains('ApplicationStopped')) {
        throw "Normal packaged startup/shutdown did not record local diagnostic lifecycle."
    }
    if (Test-Path -LiteralPath (Join-Path $data 'viewer-managed')) {
        throw "First startup automatically configured third-party software."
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
        $secondLog.Contains('example.invalid') -or $secondLog.Contains('Portable sample')) {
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
    Start-Manager 1 'Cannot write to the portable data directory'
    if ((Get-FileHash -LiteralPath $data).Hash -ne $blockedHash) { throw "Startup overwrote blocked data path." }
    Write-Host "Portable startup smoke: actual clean launch from unrelated working directory, package re-extraction preserves data, blocked data path error and normal shutdown passed."
} finally {
    $isolated.Delete($true)
}
