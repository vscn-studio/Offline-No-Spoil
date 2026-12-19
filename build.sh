#!/usr/bin/env sh
set -eu
cd "$(dirname "$0")"
dotnet build OfflineNoSpoil.slnx --configuration "${1:-Release}"
