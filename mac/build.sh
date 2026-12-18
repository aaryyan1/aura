#!/bin/bash
# Builds Aura.app into ./build (needs only the Xcode Command Line Tools).
#   ./build.sh               this Mac's architecture (fast, for development)
#   ./build.sh --universal   Apple silicon + Intel in one app (for sharing)
set -euo pipefail
cd "$(dirname "$0")"

if [ "${1:-}" = "--universal" ]; then
  swift build -c release --triple arm64-apple-macosx14.2
  swift build -c release --triple x86_64-apple-macosx14.2
  BIN="$(mktemp -d)/Aura"
  lipo -create -output "$BIN" .build/arm64-apple-macosx/release/Aura .build/x86_64-apple-macosx/release/Aura
else
  swift build -c release
  BIN="$(swift build -c release --show-bin-path)/Aura"
fi

if [ ! -f Resources/AppIcon.icns ]; then
  ICONSET="$(mktemp -d)/AppIcon.iconset"
  swift scripts/make_icon.swift "$ICONSET"
  iconutil -c icns "$ICONSET" -o Resources/AppIcon.icns
fi

APP=build/Aura.app
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN" "$APP/Contents/MacOS/Aura"
cp Resources/Info.plist "$APP/Contents/Info.plist"
cp Resources/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"
codesign --force --sign - "$APP"
echo "Built $APP ($(lipo -archs "$APP/Contents/MacOS/Aura"))"
