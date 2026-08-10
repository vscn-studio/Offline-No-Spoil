param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

dotnet build OfflineNoSpoil.slnx --configuration $Configuration
exit $LASTEXITCODE
