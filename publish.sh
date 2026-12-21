#!/usr/bin/env bash
set -euo pipefail

version=2.5.1.4860
rm -f backend/SmartPlaylist/Configuration/smartplaylist.*.js backend/SmartPlaylist/Configuration/smartplaylist.*.css
cd frontend
yarn install
yarn build
cd ../backend
rm -rf SmartPlaylist/bin/Release
dotnet publish SmartPlaylist/SmartPlaylist.csproj --configuration Release
cd SmartPlaylist/bin/Release/netstandard2.0/publish
rm -f "SmartPlaylist-${version}.zip"
zip "SmartPlaylist-${version}.zip" SmartPlaylist.dll
mkdir -p ../../../../../../Release
rm -f "../../../../../../Release/SmartPlaylist-${version}.zip"
cp "SmartPlaylist-${version}.zip" ../../../../../../Release/
ls -lh .