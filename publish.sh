#!/usr/bin/env bash
set -euo pipefail

version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' backend/SmartPlaylist/SmartPlaylist.csproj | head -n 1 | tr -d '[:space:]')
if [[ -z "$version" ]]; then
  echo "Failed to read <Version> from backend/SmartPlaylist/SmartPlaylist.csproj" >&2
  exit 1
fi

rm -f backend/SmartPlaylist/Configuration/smartplaylist.*.js backend/SmartPlaylist/Configuration/smartplaylist.*.css
(
  cd frontend
  NODE_OPTIONS=--openssl-legacy-provider yarn install --frozen-lockfile --ignore-engines
  NODE_OPTIONS=--openssl-legacy-provider yarn build
)

dotnet test backend/SmartPlaylist.Tests/SmartPlaylist.Tests.csproj --configuration Release --verbosity minimal
rm -rf backend/SmartPlaylist/bin/Release
dotnet publish backend/SmartPlaylist/SmartPlaylist.csproj --configuration Release

mkdir -p Release
(
  cd backend/SmartPlaylist/bin/Release/netstandard2.0/publish
  rm -f "SmartPlaylist-${version}.zip"
  zip -9 -X "SmartPlaylist-${version}.zip" SmartPlaylist.dll
  cp "SmartPlaylist-${version}.zip" ../../../../../../Release/
  ls -lh SmartPlaylist.dll "SmartPlaylist-${version}.zip"
)
