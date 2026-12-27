[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ZipPath,
    [string] $ScreenshotSelection = 'none',
    [switch] $RequireRealViewer
)

$ErrorActionPreference = 'Stop'

# This supervisor owns an unnamed Windows Job Object. Its non-inheritable
# handle has KILL_ON_JOB_CLOSE and does not permit children to break away.
# That also covers a child whose parent crashes before the harness can join it.
if (-not ('VncHarborSmokeJob' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public sealed class VncHarborSmokeJob : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Accounting
    {
        public long TotalUser, TotalKernel, PeriodUser, PeriodKernel;
        public uint PageFaults, TotalProcesses, ActiveProcesses, TerminatedProcesses;
    }

    private readonly SafeFileHandle job;
    public VncHarborSmokeJob()
    {
        job = CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var limits = new ExtendedLimits();
        limits.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()))
        {
            int error = Marshal.GetLastWin32Error();
            job.Dispose();
            throw new Win32Exception(error);
        }
    }

    public void Include(Process process)
    {
        if (!AssignProcessToJobObject(job, process.SafeHandle))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public uint ActiveProcesses
    {
        get
        {
            if (!QueryInformationJobObject(job, 1, out Accounting result,
                (uint)Marshal.SizeOf<Accounting>(), out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return result.ActiveProcesses;
        }
    }

    public void Dispose() => job.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimits limits, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int infoClass, out Accounting result, uint size, out uint returned);
}
'@
}

$ZipPath = (Resolve-Path -LiteralPath $ZipPath).Path
$requested = $ScreenshotSelection.Trim()
if (!$requested) { $requested = 'none' }
$names = @()
if ($requested -cne 'none' -and $requested -cne 'all') {
    $names = @($requested -split ',' | ForEach-Object { $_.Trim() })
    if (@($names | Where-Object { $_ -cnotmatch '\A[a-z0-9][a-z0-9-]*\.png\z' }).Count -ne 0 -or
        @($names | Sort-Object -Unique).Count -ne $names.Count) { throw 'Invalid screenshot selection.' }
    $requested = $names -join ','
}

$isolated = [IO.Directory]::CreateTempSubdirectory('VncHarbor-smoke-run-')
$dir = Join-Path $isolated.FullName 'application'
$shotsRoot = if ($requested -cne 'none') { [IO.Directory]::CreateTempSubdirectory('VncHarbor-screenshots-') } else { $null }
$shots = if ($shotsRoot) { $shotsRoot.FullName } else { Join-Path $isolated.FullName 'no-screenshots' }
$fixtureRoot = [IO.Directory]::CreateTempSubdirectory('VncHarbor-fixtures-')
$rfbRoot = [IO.Directory]::CreateTempSubdirectory('VncHarbor-rfb-run-')
$stdout = Join-Path $isolated.FullName 'manager.stdout.txt'
$stderr = Join-Path $isolated.FullName 'manager.stderr.txt'
$rfbOut = Join-Path $rfbRoot.FullName 'peer.stdout.txt'
$rfbErr = Join-Path $rfbRoot.FullName 'peer.stderr.txt'
$proc = $null
$rfb = $null
$primary = $env:VNCHARBOR_TEST_VIEWER
$legacy = $env:VNCHARBOR_TEST_LEGACY_VIEWER
$previousPorts = $env:VNCHARBOR_TEST_RFB_PORTS
$previousGate = $env:VNCHARBOR_SMOKE_JOB_GATE
$job = $null
$jobGate = $null
$privatePaths = @($isolated.FullName,$shots,$fixtureRoot.FullName,$rfbRoot.FullName,$env:RUNNER_TEMP,
    $env:USERPROFILE,[IO.Path]::GetTempPath(),(Get-Location).Path,$primary,$legacy) |
    Where-Object { $_ } | Sort-Object -Unique | Sort-Object Length -Descending

# Output is from isolated test-created processes. Redact machine-local path
# roots and synthetic credential fields before printing; do not publish raw
# stdout/stderr files or local application logs as CI artifacts.
function Write-SanitizedOutput([string] $label, [string] $path) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { return }
    Write-Host "--- $label (synthetic test output) ---"
    foreach ($line in Get-Content -LiteralPath $path) {
        $safe = $line
        foreach ($privatePath in $privatePaths) {
            $safe = $safe.Replace($privatePath, '<test-path>', [StringComparison]::OrdinalIgnoreCase)
        }
        $safe = $safe -replace 'SmokeA12|SmokeB34|WrongA12', '<fixture-secret>'
        $safe = $safe -replace '(?i)\b(VNC_PASSWORD|VNC_USERNAME|TEST_PASSWORD_DIGEST|TEST_USER_DIGEST)=\S+', '$1=<redacted>'
        Write-Host $safe
    }
}

function Stop-OwnedProcess([Diagnostics.Process] $process) {
    if (!$process) { return }
    try {
        if (!$process.HasExited) {
            # Kill only this test-created process and descendants, never by image name.
            try { $process.Kill($true) }
            catch [InvalidOperationException] { if (!$process.HasExited) { throw } }
            if (!$process.WaitForExit(10000)) { throw 'Owned test process cleanup timed out.' }
        }
    } finally { $process.Dispose() }
}

function Copy-Fixture([string] $path, [string] $version) {
    if (!$path) { return $null }
    $name = "vncviewer64-$version.exe"
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or [IO.Path]::GetFileName($path) -cne $name) {
        throw "Invalid fixed Viewer fixture path ($version)."
    }
    $target = Join-Path $fixtureRoot.FullName $name
    Copy-Item -LiteralPath $path -Destination $target
    # The actual app smoke entry point independently revalidates this private
    # copy against the fixed SHA-256 allowlist before executing any fixture.
    return $target
}

try {
    $job = [VncHarborSmokeJob]::new()
    $expectedHash = (Get-Content "$ZipPath.sha256" -Raw).Split(' ')[0]
    if ((Get-FileHash -LiteralPath $ZipPath -Algorithm SHA256).Hash -ne $expectedHash) { throw 'Portable checksum mismatch.' }
    Expand-Archive -LiteralPath $ZipPath -DestinationPath $dir
    if (!(Test-Path (Join-Path $dir 'LICENSE')) -or !(Test-Path (Join-Path $dir 'SOURCE.txt')) -or
        !(Test-Path (Join-Path $dir 'README.md')) -or @(Get-ChildItem (Join-Path $dir 'notices') -File).Count -lt 2) {
        throw 'Packaged usage or runtime notices missing.'
    }
    $exe = Join-Path $dir 'VncHarbor.exe'
    $arguments = @('--smoke-test')
    if ($requested -cne 'none') {
        $arguments += @('--screenshot-dir', ('"{0}"' -f $shots), '--screenshot-select', ('"{0}"' -f $requested))
    }
    $env:VNCHARBOR_TEST_VIEWER = Copy-Fixture $primary '1.16.2'
    $env:VNCHARBOR_TEST_LEGACY_VIEWER = Copy-Fixture $legacy '1.13.1'
    Remove-Item Env:VNCHARBOR_TEST_RFB_PORTS -ErrorAction SilentlyContinue
    if ($RequireRealViewer -and !$env:VNCHARBOR_TEST_VIEWER) { throw 'Primary official Viewer required for strict acceptance.' }
    if ($env:VNCHARBOR_TEST_VIEWER) {
        $ready = Join-Path $rfbRoot.FullName 'ports.txt'
        $fixture = Join-Path $PSScriptRoot '../tests/VncHarbor.RfbFixture/bin/Release/net10.0/VncHarbor.RfbFixture.dll'
        # The independent executable's path restriction is tested too: even
        # inside its own temp root a wrong output filename must fail closed.
        $badReady = Join-Path $rfbRoot.FullName 'unexpected.txt'
        $guard = Start-Process dotnet -ArgumentList @(('"{0}"' -f $fixture), ('"{0}"' -f $badReady)) -RedirectStandardOutput (Join-Path $rfbRoot.FullName 'guard.stdout.txt') -RedirectStandardError (Join-Path $rfbRoot.FullName 'guard.stderr.txt') -PassThru
        try {
            if (!$guard.WaitForExit(10000) -or $guard.ExitCode -eq 0 -or (Test-Path $badReady)) {
                throw 'RFB fixture did not reject an invalid readiness output path.'
            }
            Write-Host 'RFB readiness guard: wrong output filename rejected.'
        } finally { Stop-OwnedProcess $guard }
        $rfb = Start-Process dotnet -ArgumentList @(('"{0}"' -f $fixture), ('"{0}"' -f $ready)) -RedirectStandardOutput $rfbOut -RedirectStandardError $rfbErr -PassThru
        $job.Include($rfb)
        for ($i = 0; $i -lt 100 -and !(Test-Path $ready); $i++) {
            if ($rfb.HasExited) { throw 'Loopback test peer exited before readiness.' }
            Start-Sleep -Milliseconds 100
        }
        if (!(Test-Path $ready)) { throw 'Loopback test peer did not start.' }
        $env:VNCHARBOR_TEST_RFB_PORTS = (Get-Content $ready -Raw).Trim()
    }
    $gateName = 'Local\VncHarbor.SmokeJob.' + [Guid]::NewGuid().ToString('N')
    $jobGate = [Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$gateName)
    $env:VNCHARBOR_SMOKE_JOB_GATE = $gateName
    $proc = Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $dir -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
    $job.Include($proc)
    $null = $jobGate.Set()
    if (!$proc.WaitForExit(240000)) {
        # The finally block preserves and prints sanitized logs before removing
        # the temp workspace and stops only our owned process tree.
        throw 'Published app smoke test timed out (240 seconds).'
    }
    Write-Host "Published app smoke exit code: $($proc.ExitCode)"
    if ($proc.ExitCode -ne 0) { throw "App smoke test failed (exit code $($proc.ExitCode))." }

    $suiteNames = @('TestPaths','Icon','SettingsTheme','Shell','Viewer','PreviewStorageCapture',
        'LocalDiagnostics','SingleInstance','Lifecycle','PreviewUi','RealViewer','ScreenshotInventory')
    $results = @{}
    foreach ($line in Get-Content -LiteralPath $stdout) {
        if ($line -cmatch '^SMOKE_SUITE (\w+) (PASS|FAIL|SKIP) duration_ms=(\d+)(?: reason=\w[\w-]*)?$') {
            $name = $Matches[1]
            if ($results.ContainsKey($name)) { throw "Duplicate smoke outcome: $name." }
            $results[$name] = @{ Status = $Matches[2]; Milliseconds = [long]$Matches[3] }
        }
    }
    if ($results.Count -ne $suiteNames.Count) { throw 'Missing or unexpected named smoke outcomes.' }
    $summary = @('### Named Windows smoke suites', '', '| Suite | Result | Duration (ms) |','|---|---|---:|')
    foreach ($name in $suiteNames) {
        $expected = if ($name -eq 'RealViewer' -and !$rfb) { 'SKIP' } else { 'PASS' }
        $result = $results[$name]
        if (!$result -or $result.Status -cne $expected) { throw "Unexpected smoke result for $name (expected $expected)." }
        $summary += "| $name | $($result.Status) | $($result.Milliseconds) |"
    }
    if ($rfb) {
        $peerExitedEarly = $rfb.HasExited
        if (!$peerExitedEarly) { $rfb.Kill($true); if (!$rfb.WaitForExit(10000)) { throw 'Loopback peer did not exit.' } }
        $auth = @(Get-Content -LiteralPath $rfbOut)
        if (![string]::IsNullOrWhiteSpace((Get-Content -LiteralPath $rfbErr -Raw))) { throw 'Independent loopback peer reported a protocol failure.' }
        $expectedEvents = @{
            'AUTH_CHALLENGE A'=4; 'AUTH_OK A'=2; 'FRAME_OK A'=2; 'AUTH_REJECTED A'=1; 'AUTH_ABORTED A'=1
            'AUTH_CHALLENGE B'=1; 'AUTH_OK B'=1; 'FRAME_OK B'=1; 'AUTH_REJECTED B'=0; 'AUTH_ABORTED B'=0
            'FRAME_COLOR A RED'=1; 'FRAME_COLOR A GREEN'=1; 'FRAME_COLOR B BLUE'=1
        }
        foreach ($event in $expectedEvents.Keys) {
            if (@($auth | Where-Object { $_ -ceq $event }).Count -ne $expectedEvents[$event]) {
                throw "Independent peer event count mismatch: $event."
            }
        }
        if (@($auth | Where-Object { $_ -ceq 'STATIC_IDLE B' }).Count -lt 1 -or $peerExitedEarly) {
            throw 'Independent peer did not exercise the static larger desktop or exited unexpectedly.'
        }
        $passed = Select-String -LiteralPath $stdout -SimpleMatch 'Real Viewer smoke: two loopback VncAuth desktops, reuse, isolated close, recovery, reconnect and deletion passed.' -Quiet
        $authPassed = Select-String -LiteralPath $stdout -SimpleMatch 'Real Viewer smoke: authentication rejection, manual cancellation and successful retry passed.' -Quiet
        $captured = Select-String -LiteralPath $stdout -SimpleMatch 'Real Viewer smoke: WGC captured distinct authenticated desktops.' -Quiet
        $unavailable = Select-String -LiteralPath $stdout -SimpleMatch 'Real Viewer smoke: WGC unavailable in this desktop environment.' -Quiet
        $previewRetained = Select-String -LiteralPath $stdout -SimpleMatch 'Real Viewer smoke: unauthenticated windows preserved prior preview bytes; retry captured changed framebuffer.' -Quiet
        $previewSkipped = Select-String -LiteralPath $stdout -SimpleMatch 'Real Viewer smoke: unauthenticated preview retention not exercised (WGC unavailable).' -Quiet
        if (!$passed -or !$authPassed -or ($captured -eq $unavailable) -or ($previewRetained -eq $previewSkipped) -or
            $captured -ne $previewRetained) { throw 'Missing or conflicting genuine loopback/preview/authentication result.' }
        if ($unavailable -and $RequireRealViewer) { throw 'Strict acceptance requires real loopback desktop capture and preview retention.' }
        $summary += if ($unavailable) { '| Real authenticated WGC and auth rejection preview | SKIP (WGC unavailable) | — |' }
                    else { '| Real authenticated WGC and auth rejection preview | PASS | — |' }
        if (!$legacy) {
            if (!(Select-String -LiteralPath $stdout -SimpleMatch 'Real Viewer smoke: legacy 1.13.1 fixture unavailable; B uses primary Viewer.' -Quiet)) {
                throw 'Missing explicit legacy fixture skip result.'
            }
            $summary += '| Legacy official Viewer 1.13.1 | SKIP (fixture unavailable) | — |'
        } else {
            if (!(Select-String -LiteralPath $stdout -SimpleMatch 'Real Viewer smoke: B uses official legacy 1.13.1 Viewer.' -Quiet)) {
                throw 'Legacy Viewer supplied but not exercised.'
            }
            $summary += '| Legacy official Viewer 1.13.1 | PASS | — |'
        }
    }
    # Normal smoke completion must not leave any descendant alive. The job
    # will still terminate residual members on exceptional completion.
    for ($i = 0; $i -lt 20 -and $job.ActiveProcesses -ne 0; $i++) { Start-Sleep -Milliseconds 100 }
    if ($job.ActiveProcesses -ne 0) { throw 'Owned test process group still contains a descendant after completion.' }
    Write-Host 'Owned smoke process group: no remaining descendants.'
    $previewStorage = Select-String -LiteralPath $stdout -SimpleMatch 'Preview smoke: storage and window-identity checks passed.' -Quiet
    $previewCaptured = Select-String -LiteralPath $stdout -SimpleMatch 'Preview smoke: WGC synthetic HWND captured.' -Quiet
    $previewUnavailable = Select-String -LiteralPath $stdout -SimpleMatch 'Preview smoke: WGC unavailable in this desktop environment.' -Quiet
    if (!$previewStorage -or ($previewCaptured -eq $previewUnavailable)) { throw 'Missing or conflicting preview smoke result.' }
    if ($previewUnavailable -and $RequireRealViewer) { throw 'Strict acceptance requires native WGC capture regression.' }
    $summary += if ($previewUnavailable) { '| Synthetic HWND WGC | SKIP (WGC unavailable) | — |' }
                else { '| Synthetic HWND WGC | PASS | — |' }
    if ($env:GITHUB_STEP_SUMMARY) { $summary | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
    # The app inventories all smoke scenes independently of screenshot encoding.
    # Explicit requests are checked against both that inventory and the actual files.
    $choiceLines = @(Select-String -LiteralPath $stdout -Pattern '^Smoke screenshot choices: ')
    $exportLines = @(Select-String -LiteralPath $stdout -Pattern '^Smoke screenshot exports: ')
    if ($choiceLines.Count -ne 1 -or $exportLines.Count -ne 1) { throw "Missing screenshot inventory." }
    $choices = @($choiceLines[0].Line.Substring('Smoke screenshot choices: '.Length) -split ',')
    $exports = $exportLines[0].Line.Substring('Smoke screenshot exports: '.Length)
    $expected = if ($requested -ceq 'all') { $choices } elseif ($requested -ceq 'none') { @() } else { $names }
    $expectedList = (@($expected | Sort-Object) -join ',')
    $expectedReport = if ($expectedList) { $expectedList } else { 'none' }
    
    $files = @(if (Test-Path -LiteralPath $shots) { Get-ChildItem -LiteralPath $shots -File -Recurse })
    $actualList = (@($files | ForEach-Object Name | Sort-Object) -join ',')
    if ($expectedReport -cne $exports -or $expectedList -cne $actualList -or
        @($files | Where-Object { $_.DirectoryName -ne $shots }).Count) {
      throw "Screenshot export mismatch. Expected: $expectedReport; reported: $exports; actual: $actualList."
    }
    $hashes = [System.Collections.Generic.HashSet[string]]::new()
    $summary = @('### App-rendered synthetic UI snapshots', '', '| Screenshot | Pixels |', '|---|---:|')
    foreach ($shot in ($files | Sort-Object Name)) {
      [byte[]] $header = Get-Content -LiteralPath $shot.FullName -AsByteStream -TotalCount 24
      if ($header.Length -ne 24 -or ($header[0..7] -join ',') -ne '137,80,78,71,13,10,26,10' -or [Text.Encoding]::ASCII.GetString($header, 12, 4) -ne 'IHDR') {
        throw "Invalid PNG header: $($shot.Name)"
      }
      $width = $header[16] * 16777216 + $header[17] * 65536 + $header[18] * 256 + $header[19]
      $height = $header[20] * 16777216 + $header[21] * 65536 + $header[22] * 256 + $header[23]
      if ($width -le 0 -or $height -le 0) { throw "Invalid PNG dimensions: $($shot.Name)" }
      if (!$hashes.Add((Get-FileHash -LiteralPath $shot.FullName -Algorithm SHA256).Hash)) {
        throw "Duplicate snapshot: $($shot.Name)"
      }
      Write-Host "$($shot.Name): ${width}x${height} px"
      $summary += "| $($shot.Name) | ${width}x${height} |"
    }
    if ($files.Count) {
      $target = Join-Path (Get-Location) 'artifacts/shell-preview'
      New-Item -ItemType Directory -Path $target | Out-Null
      foreach ($shot in $files) { Copy-Item -LiteralPath $shot.FullName -Destination $target }
      if ($env:GITHUB_STEP_SUMMARY) { $summary | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
      if ($env:GITHUB_OUTPUT) { 'screenshots_produced=true' >> $env:GITHUB_OUTPUT }
    } else {
      Write-Host "No screenshot exports requested or produced."
    }
    
} finally {
    # Preserve available output even on readiness failure, timeout or assertion
    # failure. Process handles are our own; never terminate other Viewer sessions.
    try {
        try { Stop-OwnedProcess $proc }
        finally { Stop-OwnedProcess $rfb }
    } finally {
        if ($job) { $job.Dispose() }
        if ($jobGate) { $jobGate.Dispose() }
        Write-SanitizedOutput 'manager stdout' $stdout
        Write-SanitizedOutput 'manager stderr' $stderr
        Write-SanitizedOutput 'RFB peer stdout' $rfbOut
        Write-SanitizedOutput 'RFB peer stderr' $rfbErr
        $env:VNCHARBOR_TEST_VIEWER = $primary
        $env:VNCHARBOR_TEST_LEGACY_VIEWER = $legacy
        $env:VNCHARBOR_TEST_RFB_PORTS = $previousPorts
        $env:VNCHARBOR_SMOKE_JOB_GATE = $previousGate
        foreach ($folder in @($shotsRoot,$fixtureRoot,$rfbRoot,$isolated)) {
            if ($folder -and $folder.Exists) { $folder.Delete($true) }
        }
    }
}
