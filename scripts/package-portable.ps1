[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = [IO.Directory]::CreateTempSubdirectory('VncHarbor-package-')
try {
    Push-Location $root
    try {
        # A new directory for every package prevents stale binaries or runtime
        # data from previous runs from entering a user-facing archive.
        dotnet publish src/VncHarbor.App/VncHarbor.App.csproj -c Release -r win-x64 --self-contained true -o $stage.FullName
        if ($LASTEXITCODE -ne 0) { throw "Self-contained publish failed." }
        $exe = Join-Path $stage.FullName 'VncHarbor.App.exe'
        foreach ($file in 'VncHarbor.App.exe', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'PresentationFramework.dll') {
            if (!(Test-Path -LiteralPath (Join-Path $stage.FullName $file) -PathType Leaf)) {
                throw "Self-contained package is missing $file."
            }
        }
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
        if ($version.ProductName -ne 'VncHarbor' -or $version.FileVersion -ne '0.1.0.0') {
            throw "Unexpected packaged product/version."
        }

        # Copy the notices from the actual resolved runtime packs, rather than
        # downloading or pinning an unrelated .NET version's notice files.
        $config = Get-Content -LiteralPath (Join-Path $stage.FullName 'VncHarbor.App.runtimeconfig.json') -Raw | ConvertFrom-Json
        $frameworks = @($config.runtimeOptions.includedFrameworks)
        if (@($frameworks | Where-Object name -eq 'Microsoft.NETCore.App').Count -ne 1 -or
            @($frameworks | Where-Object name -eq 'Microsoft.WindowsDesktop.App').Count -ne 1) {
            throw "The package has no self-contained .NET desktop runtime declaration."
        }
        $assets = Get-Content -LiteralPath src/VncHarbor.App/obj/project.assets.json -Raw | ConvertFrom-Json
        $packageFolders = @($assets.packageFolders.PSObject.Properties.Name)
        $dotnetRoot = Split-Path -Parent (Get-Command dotnet).Source
        $notices = Join-Path $stage.FullName 'notices'
        New-Item -ItemType Directory -Path $notices | Out-Null
        foreach ($framework in $frameworks) {
            $id = "$($framework.name).Runtime.win-x64"
            $ver = $framework.version
            $candidates = @($packageFolders | ForEach-Object {
                Join-Path $_ "$($id.ToLowerInvariant())/$ver"
            }) + @(Join-Path $dotnetRoot "packs/$id/$ver")
            $pack = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
            if (!$pack) { throw "Cannot locate resolved runtime pack $id $ver." }
            foreach ($file in 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT') {
                $source = Join-Path $pack $file
                if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing runtime notice: $id/$file." }
                Copy-Item -LiteralPath $source -Destination (Join-Path $notices "$id-$ver-$file")
            }
        }

        Copy-Item -LiteralPath README.md -Destination (Join-Path $stage.FullName 'README.md')
        $forbidden = @(Get-ChildItem -LiteralPath $stage.FullName -Recurse -File | Where-Object {
            $_.Name -match '^(vncviewer.*\.exe|connections\.json.*|viewer\.txt|sessions\.json|application\.json|.*\.preview|VncHarbor\.RfbFixture.*)$'
        })
        if ($forbidden.Count) { throw "Unexpected runtime data or third-party Viewer in package." }
        New-Item -ItemType Directory -Force -Path artifacts | Out-Null
        $zip = Join-Path $root 'artifacts/VncHarbor-win-x64.zip'
        Compress-Archive -Path (Join-Path $stage.FullName '*') -DestinationPath $zip -Force
        $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  VncHarbor-win-x64.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
        Write-Host "Packaged VncHarbor $($version.FileVersion), Windows x64, self-contained."
        Write-Host "SHA-256: $hash"
    }
    finally { Pop-Location }
}
finally {
    # Only the unique staging directory created by this invocation.
    $stage.Delete($true)
}
