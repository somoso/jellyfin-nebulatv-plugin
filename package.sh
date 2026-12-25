#!/bin/sh
# Builds the plugin into artifacts/nebula_VERSION.zip, in the layout Jellyfin's plugin catalogue expects.
set -eu
cd "$(dirname "$0")"
version=$(sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' Directory.Build.props)
abi=$(sed -n 's|.*<JellyfinVersion>\(.*\)</JellyfinVersion>.*|\1|p' Directory.Build.props)
out=artifacts/Nebula_$version
rm -rf artifacts
dotnet build src/Jellyfin.Plugin.Nebula -c Release
mkdir -p "$out"
cp src/Jellyfin.Plugin.Nebula/bin/Release/net10.0/Jellyfin.Plugin.Nebula.dll "$out/"
cat > "$out/meta.json" <<M
{
  "category": "Channels",
  "description": "Watch nebula.tv with your own Nebula account.",
  "guid": "5b6c4e0e-6a0f-4b53-9c0a-2f7d3a1b8e41",
  "name": "Nebula",
  "overview": "Nebula library, explore pages and watch progress in Jellyfin",
  "owner": "somoso",
  "targetAbi": "$abi.0",
  "version": "$version"
}
M
# Jellyfin unpacks this into a folder it creates, so the files have to be at the top level.
(cd "$out" && python3 -m zipfile -c "../nebula_$version.zip" *)
echo "Created artifacts/nebula_$version.zip"
