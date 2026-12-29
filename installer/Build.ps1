#requires -Version 7.2
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Build the Windows installer on Windows.' }
$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root 'dist'
$tools = Join-Path $dist 'tools'
$stage = Join-Path $dist 'package'
$project = Join-Path $root 'DeskHaptics\DeskHaptics.csproj'
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version
$msi = Join-Path $dist 'DeskHaptics-Setup-x64.msi'
$wix = Join-Path $tools 'wix.exe'
$toolVersion = '5.0.2'
$ui = Join-Path $tools ".wix\extensions\WixToolset.UI.wixext\$toolVersion\wixext5\WixToolset.UI.wixext.dll"
New-Item -ItemType Directory -Force -Path $tools, $stage | Out-Null

Push-Location $tools
try {
    if (!(Test-Path $wix)) {
        dotnet tool install wix --version $toolVersion --tool-path $tools
        if ($LASTEXITCODE) { throw 'WiX tool installation failed.' }
    }
    if ((& $wix --version).Split('+')[0] -ne $toolVersion) { throw "Expected WiX $toolVersion under $tools." }
    if (!(Test-Path $ui)) {
        & $wix extension add "WixToolset.UI.wixext/$toolVersion"
        if ($LASTEXITCODE) { throw 'WiX UI extension installation failed.' }
    }
} finally { Pop-Location }

& (Join-Path $PSScriptRoot 'Artwork.ps1') -Output $stage
$publish = @(
    'publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:UseSharedCompilation=false',
    '-p:DebugType=None', '-p:DebugSymbols=false', "-p:ApplicationIcon=$stage\DeskHaptics.ico",
    '-o', $stage
)
dotnet @publish
if ($LASTEXITCODE) { throw 'DeskHaptics publish failed.' }

# Collect notices from the exact runtime packs selected by the SDK.
$assets = Get-Content (Join-Path $root 'DeskHaptics\obj\project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
$notices = Join-Path $stage 'ThirdPartyNotices.txt'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Notices.txt') -Destination $notices -Force
foreach ($name in 'Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64') {
    $package = $assets.project.frameworks.Values.downloadDependencies | Where-Object name -eq $name | Select-Object -First 1
    if (!$package) { throw "No runtime pack found for $name." }
    $v = $package.version.TrimStart('[').Split(',')[0]
    $folder = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ "$name\$v" } |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (!$folder) { throw "Missing $name $v." }
    $licenses = Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -in 'LICENSE', 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT' }
    if (!$licenses) { throw "Missing notices in $name." }
    foreach ($license in $licenses) {
        Add-Content -LiteralPath $notices -Value @('', "$name $v", '', (Get-Content -LiteralPath $license.FullName -Raw))
    }
}
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $stage -Force
Copy-Item -LiteralPath (Join-Path $root 'docs\Calibration.md') -Destination $stage -Force

# The WiX file names each payload explicitly. No recordings, profiles, drivers or symbols.
$build = @('build', (Join-Path $PSScriptRoot 'DeskHaptics.wxs'), '-arch', 'x64',
           '-ext', $ui, '-d', "Stage=$stage", '-d', "Version=$version",
           '-pdbtype', 'none', '-out', $msi)
& $wix @build
if ($LASTEXITCODE) { throw 'MSI build failed.' }
$hash = (Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $(Split-Path $msi -Leaf)" | Set-Content -LiteralPath "$msi.sha256" -Encoding ascii
Write-Host "Built $msi ($version)"
Write-Host "SHA-256 $hash"
