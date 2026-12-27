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
        $required = @('VncHarbor.exe','VncHarbor.dll','VncHarbor.Core.dll','zh-Hans/VncHarbor.resources.dll','VncHarbor.runtimeconfig.json','VncHarbor.deps.json','Microsoft.Windows.SDK.NET.dll','WinRT.Runtime.dll')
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
        # The resource satellite is application code, not a runtime pack.
        # Allow exactly its one culture directory and listed assembly; retain
        # strict rejection of other directories/files or reparse points.
        $unexpected = @(Get-ChildItem -LiteralPath $stage.FullName -Force -Recurse | Where-Object {
            $relative = [IO.Path]::GetRelativePath($stage.FullName, $_.FullName).Replace('\','/')
            ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            ($_.PSIsContainer -and $relative -cne 'zh-Hans') -or
            (!$_.PSIsContainer -and $relative -cnotin $allowed)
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
        # SDK-local installations can omit notices. Obtain the matching
        # official NuGet pack only when necessary, verify the apphost bytes
        # against the actual build input, and copy its publisher documents.
        $license = @($hostNoticeFiles | Where-Object { $_.Name -match '^LICENSE' })
        $thirdParty = @($hostNoticeFiles | Where-Object { $_.Name -match '^THIRD' })
        if ($license.Count -eq 0 -or $thirdParty.Count -eq 0) {
            $noticeTemp = [IO.Directory]::CreateTempSubdirectory('VncHarbor-apphost-notices-')
            try {
                $id = $hostId.ToLowerInvariant()
                $officialUrl = "https://api.nuget.org/v3-flatcontainer/$id/$hostVersion/$id.$hostVersion.nupkg"
                $noticePackage = Join-Path $noticeTemp.FullName 'publisher.zip'
                Invoke-WebRequest -Uri $officialUrl -OutFile $noticePackage -TimeoutSec 60
                $extract = Join-Path $noticeTemp.FullName 'publisher'
                Expand-Archive -LiteralPath $noticePackage -DestinationPath $extract
                $sameAppHost = Join-Path $extract 'runtimes/win-x64/native/apphost.exe'
                if (!(Test-Path -LiteralPath $sameAppHost -PathType Leaf) -or
                    (Get-FileHash -LiteralPath $sameAppHost).Hash -ne (Get-FileHash -LiteralPath $hostSource).Hash) {
                    throw "Official apphost package does not match resolved SDK binary."
                }
                $hostNoticeFiles = @(Get-ChildItem -LiteralPath $extract -File | Where-Object { $_.Name -match '^(LICENSE|THIRD[-_ ]?PARTY[-_ ]?NOTICES)(\.txt|\.md)?$' })
                if (!(($hostNoticeFiles | Where-Object { $_.Name -match '^LICENSE' }) -and
                    ($hostNoticeFiles | Where-Object { $_.Name -match '^THIRD' }))) { throw "Missing official apphost notices." }
                foreach ($notice in $hostNoticeFiles) {
                    Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $notices "$hostId-$hostVersion-$($notice.Name)")
                }
            } finally { $noticeTemp.Delete($true) }
        } else {
            foreach ($notice in $hostNoticeFiles) {
                Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $notices "$hostId-$hostVersion-$($notice.Name)")
            }
        }
        @("$hostId $hostVersion", "Official package: https://www.nuget.org/packages/$hostId/$hostVersion",
          "Source: https://github.com/dotnet/runtime/tree/v$hostVersion",
          "Third-party notices: https://github.com/dotnet/runtime/blob/v$hostVersion/THIRD-PARTY-NOTICES.TXT",
          'Publisher MIT license text: https://github.com/dotnet/core/blob/main/LICENSE.TXT',
          'Apphost license information: https://github.com/dotnet/core/blob/main/license-information-windows.md',
          'Install .NET 10 Desktop Runtime x64 independently: https://dotnet.microsoft.com/download/dotnet/10.0') |
            Set-Content -LiteralPath (Join-Path $notices 'runtime-sources.txt') -Encoding utf8

        # WinRT projection assemblies are an application dependency, not the
        # Desktop Runtime. Verify the exact SDK pack used by the build and
        # retain its licensing reference and the C#/WinRT MIT notice.
        $deps = Get-Content -LiteralPath (Join-Path $stage.FullName 'VncHarbor.deps.json') -Raw | ConvertFrom-Json
        $projection = @($deps.libraries.PSObject.Properties.Name | Where-Object { $_ -match '^runtimepack\.Microsoft\.Windows\.SDK\.NET\.Ref/' })
        if ($projection.Count -ne 1) { throw "Cannot identify the resolved Windows SDK projection pack." }
        $sdkId = 'Microsoft.Windows.SDK.NET.Ref'
        $sdkVersion = $projection[0].Split('/')[1]
        $assets = Get-Content -LiteralPath src/VncHarbor.App/obj/project.assets.json -Raw | ConvertFrom-Json
        $sdkPack = @($assets.packageFolders.PSObject.Properties.Name | ForEach-Object {
            Join-Path $_ "$($sdkId.ToLowerInvariant())/$sdkVersion"
        }) | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
        if (!$sdkPack) { throw "Cannot locate Windows SDK projection pack $sdkVersion." }
        $spec = @(Get-ChildItem -LiteralPath $sdkPack -File -Filter '*.nuspec')
        if ($spec.Count -ne 1) { throw "Missing resolved Windows SDK package metadata." }
        [xml] $sdkMetadata = Get-Content -LiteralPath $spec[0].FullName -Raw
        if ([string]$sdkMetadata.package.metadata.version -ne $sdkVersion -or
            [string]$sdkMetadata.package.metadata.licenseUrl -ne 'https://aka.ms/WinSDKLicenseURL') {
            throw "Windows SDK package license metadata changed; review before packaging."
        }
        $sdkProvenance = @("$sdkId $sdkVersion", "Official package: https://www.nuget.org/packages/$sdkId/$sdkVersion",
            'Package license: https://aka.ms/WinSDKLicenseURL',
            'Windows SDK terms: https://learn.microsoft.com/en-us/legal/windows-sdk/license',
            'Windows SDK redistributable list: https://learn.microsoft.com/en-us/legal/windows-sdk/redist',
            'Microsoft.Windows.SDK.NET.dll: projection of Windows system APIs.',
            'WinRT.Runtime.dll: C#/WinRT runtime; see CsWinRT-MIT.txt.',
            'Microsoft guidance: https://github.com/microsoft/WindowsAppSDK/discussions/4368',
            'C#/WinRT source and license: https://github.com/microsoft/CsWinRT')
        foreach ($dll in @('Microsoft.Windows.SDK.NET.dll','WinRT.Runtime.dll')) {
            $binaryHash = (Get-FileHash -LiteralPath (Join-Path $stage.FullName $dll)).Hash
            $original = @(Get-ChildItem -LiteralPath $sdkPack -Filter $dll -File -Recurse | Where-Object {
                (Get-FileHash -LiteralPath $_.FullName).Hash -eq $binaryHash
            })
            if (!$original.Count) { throw "Published Windows SDK binary does not match resolved package: $dll." }
            $sdkProvenance += "$dll SHA-256: $binaryHash"
        }
        $sdkProvenance | Set-Content -LiteralPath (Join-Path $notices 'windows-sdk-projection.txt') -Encoding utf8
        Copy-Item -LiteralPath docs/licenses/CsWinRT-MIT.txt -Destination $notices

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
