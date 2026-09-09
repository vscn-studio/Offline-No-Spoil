param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
dotnet build OfflineNoSpoil.slnx --configuration $Configuration
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$source = Join-Path $PSScriptRoot "OfflineNoSpoil\bin\$Configuration\Mods\mod"
$artifactDirectory = Join-Path $PSScriptRoot "artifacts"
$artifact = Join-Path $artifactDirectory "offlinenospoil-1.6.1-pre.3.zip"
New-Item -ItemType Directory -Path $artifactDirectory -Force | Out-Null
if (Test-Path -LiteralPath $artifact) { Remove-Item -LiteralPath $artifact -Force }
Compress-Archive -Path (Join-Path $source "*") -DestinationPath $artifact -CompressionLevel Optimal
Write-Output $artifact
