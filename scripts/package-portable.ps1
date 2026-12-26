[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = [IO.Directory]::CreateTempSubdirectory('VncHarbor-package-')
try {
    Push-Location $root
    try {
        # Exact source snapshot must match the files used for compilation.
        $sourceCommit = (git rev-parse HEAD).Trim()
        if ($LASTEXITCODE -ne 0 -or $sourceCommit -notmatch '\A[0-9a-f]{40,64}\z') { throw "Cannot identify source revision." }
        if (git status --porcelain) { throw "Package from a clean committed working tree so corresponding source is exact." }
        [xml] $props = Get-Content -LiteralPath Directory.Build.props -Raw
        $releaseVersion = [string] $props.Project.PropertyGroup.Version
        if ($releaseVersion -notmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z') { throw "Expected a stable semantic version." }

        # A clean staging directory prevents stale binaries and runtime state.
        dotnet publish src/VncHarbor.App/VncHarbor.App.csproj -c Release -r win-x64 --self-contained false -o $stage.FullName
        if ($LASTEXITCODE -ne 0) { throw "Portable publish failed." }
        $exe = Join-Path $stage.FullName 'VncHarbor.exe'
        $required = @('VncHarbor.exe','VncHarbor.dll','VncHarbor.Core.dll','VncHarbor.runtimeconfig.json','VncHarbor.deps.json')
        foreach ($file in $required) {
            if (!(Test-Path -LiteralPath (Join-Path $stage.FullName $file) -PathType Leaf)) { throw "Portable package is missing $file." }
        }
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
        $assembly = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $stage.FullName 'VncHarbor.dll'))
        $core = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $stage.FullName 'VncHarbor.Core.dll'))
        if ($version.ProductName -ne 'VncHarbor' -or $version.FileVersion -ne "$releaseVersion.0" -or
            $assembly.FileVersion -ne $version.FileVersion -or $core.FileVersion -ne $version.FileVersion) {
            throw "Unexpected packaged product/version."
        }

        # Framework-dependent distribution includes only apphost/app assemblies,
        # and users obtain the Desktop Runtime separately from Microsoft.
        $config = Get-Content -LiteralPath (Join-Path $stage.FullName 'VncHarbor.runtimeconfig.json') -Raw | ConvertFrom-Json
        $declared = @($config.runtimeOptions.frameworks) + @($config.runtimeOptions.framework)
        if (@($declared | Where-Object name -eq 'Microsoft.WindowsDesktop.App').Count -ne 1 -or $config.runtimeOptions.includedFrameworks) {
            throw "Missing framework-dependent desktop runtime declaration."
        }
        $allowed = $required + @('VncHarbor.pdb','VncHarbor.Core.pdb')
        $unexpected = @(Get-ChildItem -LiteralPath $stage.FullName -Force | Where-Object {
            $_.PSIsContainer -or $_.Name -notin $allowed
        })
        if ($unexpected.Count) {
            throw "Unexpected published entries: $($unexpected.Name -join ', ')."
        }

        # Query the actual SDK-resolved apphost, not an unrelated runtime pack.
        $hostId = 'Microsoft.NETCore.App.Host.win-x64'
        $hostSource = (dotnet msbuild src/VncHarbor.App/VncHarbor.App.csproj -t:ResolveFrameworkReferences -p:RuntimeIdentifier=win-x64 -p:SelfContained=false -getProperty:AppHostSourcePath).Trim()
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $hostSource -PathType Leaf)) { throw "Cannot locate resolved apphost." }
        $hostPack = (Get-Item -LiteralPath $hostSource).Directory.Parent.Parent.Parent
        $hostVersion = $hostPack.Name
        if ($hostPack.Parent.Name -ine $hostId) { throw "Unexpected apphost pack." }
        $notices = Join-Path $stage.FullName 'notices'
        New-Item -ItemType Directory -Path $notices | Out-Null
        $hostNoticeFiles = @(Get-ChildItem -LiteralPath $hostPack.FullName -File | Where-Object { $_.Name -match '^(LICENSE|THIRD[-_ ]?PARTY[-_ ]?NOTICES)(\.txt|\.md)?$' })
        if (!($hostNoticeFiles | Where-Object { $_.Name -match '^LICENSE' })) { throw "Missing publisher apphost license." }
        foreach ($notice in $hostNoticeFiles) { Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $notices "$hostId-$hostVersion-$($notice.Name)") }
        @("$hostId $hostVersion", 'Apphost license information: https://github.com/dotnet/core/blob/main/license-information-windows.md',
          'Install .NET 10 Desktop Runtime x64 independently: https://dotnet.microsoft.com/download/dotnet/10.0') |
            Set-Content -LiteralPath (Join-Path $notices 'runtime-sources.txt') -Encoding utf8

        Copy-Item -LiteralPath README.md,LICENSE -Destination $stage.FullName
        $images = Join-Path $stage.FullName 'docs/images'
        New-Item -ItemType Directory -Path $images -Force | Out-Null
        Copy-Item -LiteralPath docs/images/connections.png -Destination $images
        @("VncHarbor v$releaseVersion (framework-dependent)", "Source revision: $sourceCommit",
          "Corresponding source archive: VncHarbor-v$releaseVersion-source.zip",
          "Source: https://github.com/Drunk-Dream/VncHarbor/tree/$sourceCommit",
          'Build instructions: README.md and CONTRIBUTING.md in corresponding source.',
          'VncHarbor source license: GPL-3.0-only; see LICENSE. Third-party notices: notices/.') |
            Set-Content -LiteralPath (Join-Path $stage.FullName 'SOURCE.txt') -Encoding utf8
        if (Test-Path -LiteralPath (Join-Path $stage.FullName 'data')) { throw "Unexpected runtime data in clean package." }
        New-Item -ItemType Directory -Force -Path artifacts | Out-Null
        $base = "VncHarbor-v$releaseVersion-win-x64.zip"
        $zip = Join-Path $root "artifacts/$base"
        Compress-Archive -Path (Join-Path $stage.FullName '*') -DestinationPath $zip -Force
        $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $base" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
        $sourceName = "VncHarbor-v$releaseVersion-source.zip"
        $sourceZip = Join-Path $root "artifacts/$sourceName"
        git archive --format=zip --prefix="VncHarbor-v$releaseVersion/" --output="$sourceZip" $sourceCommit
        if ($LASTEXITCODE -ne 0) { throw "Corresponding source archive failed." }
        $sourceHash = (Get-FileHash -LiteralPath $sourceZip -Algorithm SHA256).Hash.ToLowerInvariant()
        "$sourceHash  $sourceName" | Set-Content -LiteralPath "$sourceZip.sha256" -Encoding ascii
        if ($env:GITHUB_OUTPUT) {
            "zip=$zip" >> $env:GITHUB_OUTPUT
            "source=$sourceZip" >> $env:GITHUB_OUTPUT
        }
        Write-Host "Packaged VncHarbor $($version.FileVersion), Windows x64, framework-dependent."
        Write-Host "SHA-256: $hash"
        Write-Host "Corresponding source SHA-256: $sourceHash"
    }
    finally { Pop-Location }
}
finally {
    $stage.Delete($true)
}
