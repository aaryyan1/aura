#!/bin/bash
# Packs build/Aura.app into dist/Aura-<version>.dmg with an Applications shortcut and opening instructions.
# Run ./build.sh --universal first.
set -euo pipefail
cd "$(dirname "$0")/.."

APP=build/Aura.app
[ -d "$APP" ] || { echo "Build the app first: ./build.sh --universal"; exit 1; }
VERSION=$(/usr/libexec/PlistBuddy -c "Print CFBundleShortVersionString" "$APP/Contents/Info.plist")
mkdir -p dist
OUT="dist/Aura-$VERSION.dmg"
STAGE="$(mktemp -d)/Aura"
mkdir -p "$STAGE"
cp -R "$APP" "$STAGE/"
ln -s /Applications "$STAGE/Applications"
cp scripts/dmg_readme.txt "$STAGE/How to open Aura.txt"
rm -f "$OUT"
hdiutil create -volname "Aura" -srcfolder "$STAGE" -fs HFS+ -format UDZO -imagekey zlib-level=9 -ov "$OUT" >/dev/null
echo "Made $OUT ($(du -h "$OUT" | cut -f1))"
