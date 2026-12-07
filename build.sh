#!/usr/bin/env bash
# Builds the plugin with the .NET 10 SDK inside Docker and packages it into dist/.
#   dist/MultipleRemoteSync_<version>/      -> copy this folder into <jellyfin config>/plugins/
#   dist/multiple-remote-sync_<version>.zip  -> flat zip (dll + meta.json) used by the plugin repository
set -euo pipefail
cd "$(dirname "$0")"

VERSION="${VERSION:-1.0.4.0}"
TARGET_ABI="12.0.0.0"
OUT="dist/MultipleRemoteSync_${VERSION}"
ZIP="dist/multiple-remote-sync_${VERSION}.zip"

rm -rf "$OUT" "$ZIP" && mkdir -p "$OUT" "${HOME}/.cache/nuget-docker"

docker run --rm \
  -u "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp \
  -v "$PWD":/src -v "${HOME}/.cache/nuget-docker":/tmp/.nuget \
  -w /src/Jellyfin.Plugin.MultipleRemoteSync \
  mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet publish -c Release -o /src/bin/publish -nologo \
    -p:Version="${VERSION}" -p:AssemblyVersion="${VERSION}" -p:FileVersion="${VERSION}"

cp bin/publish/Jellyfin.Plugin.MultipleRemoteSync.dll "$OUT/"

cat > "$OUT/meta.json" <<JSON
{
  "category": "General",
  "guid": "6f1c2a4e-8b7d-4e5f-9a3b-2c1d0e9f8a71",
  "name": "Multiple Remote Sync",
  "description": "Keep your own Jellyfin servers in sync: compare movies, TV shows and music libraries with another server and download or replace media from it. UI in English and Spanish.",
  "overview": "Sync movies, TV shows and music between your own Jellyfin servers",
  "owner": "manuel-alcocer",
  "targetAbi": "${TARGET_ABI}",
  "timestamp": "$(date -u +%Y-%m-%dT%H:%M:%SZ)",
  "version": "${VERSION}",
  "status": "Active",
  "autoUpdate": false,
  "assemblies": ["Jellyfin.Plugin.MultipleRemoteSync.dll"]
}
JSON

(cd "$OUT" && zip -qj "../$(basename "$ZIP")" Jellyfin.Plugin.MultipleRemoteSync.dll meta.json)
echo "Built $OUT and $ZIP (md5 $(md5sum "$ZIP" | cut -d' ' -f1))"
