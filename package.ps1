param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
& (Join-Path $PSScriptRoot "build.ps1") -Configuration $Configuration
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$metadata = Get-Content -LiteralPath (Join-Path $PSScriptRoot "modinfo.json") -Raw | ConvertFrom-Json
$source = Join-Path $PSScriptRoot "src/OfflineNoSpoil/bin/$Configuration/Mods/mod"
$dll = Get-Item -LiteralPath (Join-Path $source "VSCNStudio.OfflineNoSpoil.dll")
$version = ($dll.VersionInfo.ProductVersion -split '\+')[0]
if ($version -cne $metadata.version) {
    throw "Assembly version $version does not match modinfo.json version $($metadata.version). Check Directory.Build.props."
}

$artifacts = Join-Path $PSScriptRoot "artifacts"
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
$archive = Join-Path $artifacts "$($metadata.modid)-$version.zip"
$files = $dll.FullName, (Join-Path $PSScriptRoot "modinfo.json"), (Join-Path $PSScriptRoot "assets")
Compress-Archive -LiteralPath $files -DestinationPath $archive -CompressionLevel Optimal -Force
Write-Output $archive
