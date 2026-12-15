#!/bin/sh
# Builds dist/puppytool-<version>.zip - the asset PUPPYTOOL's updater downloads.
# Zip root: PUPPYTOOL/ (Install-PUPPYTOOL.ps1 inside), CRU/, Extras/, Apply-PUPPYTOOL.bat
set -e
cd "$(dirname "$0")"
V=$(tr -d '\r\n ' < PUPPYTOOL/version.txt)
mkdir -p dist; rm -f "dist/puppytool-$V.zip"
zip -q -r "dist/puppytool-$V.zip" PUPPYTOOL CRU Extras Apply-PUPPYTOOL.bat
echo "dist/puppytool-$V.zip"
