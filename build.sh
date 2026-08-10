#!/usr/bin/env sh
set -eu
dotnet build OfflineNoSpoil.slnx --configuration "${1:-Release}"
