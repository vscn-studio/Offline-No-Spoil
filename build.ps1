param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
dotnet build (Join-Path $PSScriptRoot "OfflineNoSpoil.slnx") --configuration $Configuration
exit $LASTEXITCODE
