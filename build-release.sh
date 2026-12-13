#!/usr/bin/env bash
set -euo pipefail

version="${1:-1.0.0.2}"
if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    printf 'Usage: %s [major.minor.patch.revision]\n' "$0" >&2
    exit 2
fi

root="$(cd -- "$(dirname -- "$0")" && pwd)"
project="$root/Jellyfin.Plugin.PreTranscode-vaapi/Jellyfin.Plugin.PreTranscode-vaapi.csproj"
dll="$root/Jellyfin.Plugin.PreTranscode-vaapi/bin/Release/net10.0/Jellyfin.Plugin.PreTranscode-vaapi.dll"
artifacts="$root/artifacts"
archive="$artifacts/pre-transcode-$version.zip"

for tool in dotnet zip md5sum; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        printf 'Required tool not found: %s\n' "$tool" >&2
        exit 1
    fi
done

if [[ -e "$archive" ]]; then
    printf 'Refusing to overwrite existing package: %s\n' "$archive" >&2
    exit 1
fi

printf 'Building Pre-Transcode %s...\n' "$version"
dotnet build "$project" --configuration Release \
    "-p:Version=$version" \
    "-p:AssemblyVersion=$version" \
    "-p:FileVersion=$version"

if [[ ! -f "$dll" ]]; then
    printf 'Build succeeded but plugin assembly was not found: %s\n' "$dll" >&2
    exit 1
fi

mkdir -p "$artifacts"
stage="$(mktemp -d "$artifacts/.pretranscode-$version.XXXXXX")"
trap 'rm -rf -- "$stage"' EXIT

cp "$dll" "$stage/"
timestamp="$(date -u +'%Y-%m-%dT%H:%M:%SZ')"
cat > "$stage/meta.json" <<EOF
{
  "category": "General",
  "changelog": "Release $version",
  "description": "Pre-transcode media to an admin-defined compatibility baseline.",
  "guid": "8da245f6-7244-449b-9f32-46043f34b5f0",
  "name": "Pre-Transcode",
  "overview": "Pre-transcode media to an admin-defined compatibility baseline.",
  "owner": "mugurc",
  "targetAbi": "12.0.0.0",
  "timestamp": "$timestamp",
  "version": "$version",
  "status": "Active",
  "autoUpdate": false
}
EOF

(cd "$stage" && zip -q -r "$archive" .)
checksum="$(md5sum "$archive" | cut -d' ' -f1)"

printf '\nPackage: %s\nMD5: %s\nTimestamp: %s\n' "$archive" "$checksum" "$timestamp"
