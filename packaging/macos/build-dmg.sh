#!/usr/bin/env bash
set -euo pipefail

# Builds Ghostman.app and a .dmg for macOS (ADR 0066).
# Usage: build-dmg.sh <version> <rid> <publish_dir> <output_dir>
VERSION="${1:?version required}"
RID="${2:?rid required}"
PUBLISH_DIR="${3:?publish_dir required}"
OUTPUT_DIR="${4:?output_dir required}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
WORK_DIR="$(mktemp -d)"
trap 'rm -rf "$WORK_DIR"' EXIT

APP_DIR="$WORK_DIR/Ghostman.app"
CONTENTS="$APP_DIR/Contents"
MACOS="$CONTENTS/MacOS"
RESOURCES="$CONTENTS/Resources"

mkdir -p "$MACOS" "$RESOURCES" "$OUTPUT_DIR"
cp -R "$PUBLISH_DIR"/. "$MACOS/"
chmod +x "$MACOS/Ghostman.Desktop"

sed "s/{{VERSION}}/$VERSION/g" "$SCRIPT_DIR/Info.plist" > "$CONTENTS/Info.plist"

# Convert Ghostman.ico to Ghostman.icns using sips + iconutil if available
if command -v sips >/dev/null 2>&1 && command -v iconutil >/dev/null 2>&1; then
  ICONSET="$WORK_DIR/Ghostman.iconset"
  mkdir -p "$ICONSET"
  BASE_PNG="$WORK_DIR/icon_1024.png"
  sips -s format png "$REPO_ROOT/src/Ghostman.Desktop/Assets/Ghostman.ico" --out "$BASE_PNG" >/dev/null 2>&1 || true
  if [ -f "$BASE_PNG" ]; then
    for sz in 16 32 128 256 512; do
      sips -z "$sz" "$sz" "$BASE_PNG" --out "$ICONSET/icon_${sz}x${sz}.png" >/dev/null
      sz2=$((sz * 2))
      sips -z "$sz2" "$sz2" "$BASE_PNG" --out "$ICONSET/icon_${sz}x${sz}@2x.png" >/dev/null
    done
    iconutil -c icns "$ICONSET" -o "$RESOURCES/Ghostman.icns"
  fi
fi

# Sign inner binaries and .app bundle when APPLE_SIGNING_IDENTITY is set
if [ -n "${APPLE_SIGNING_IDENTITY:-}" ]; then
  echo "Signing Ghostman.app with identity: $APPLE_SIGNING_IDENTITY"
  find "$MACOS" -type f \( -name "*.dylib" -o -name "*.so" -o -perm +111 \) | while read -r bin; do
    codesign --force --options runtime --timestamp --entitlements "$SCRIPT_DIR/entitlements.plist" --sign "$APPLE_SIGNING_IDENTITY" "$bin"
  done
  codesign --force --options runtime --timestamp --entitlements "$SCRIPT_DIR/entitlements.plist" --sign "$APPLE_SIGNING_IDENTITY" "$APP_DIR"
  codesign --verify --deep --strict "$APP_DIR"
else
  echo "APPLE_SIGNING_IDENTITY not set; building unsigned .app/.dmg"
fi

DMG_PATH="$OUTPUT_DIR/Ghostman-$VERSION-$RID.dmg"
STAGING="$WORK_DIR/dmg-staging"
mkdir -p "$STAGING"
cp -R "$APP_DIR" "$STAGING/"
ln -s /Applications "$STAGING/Applications"
hdiutil create -volname "Ghostman $VERSION" -srcfolder "$STAGING" -ov -format UDZO "$DMG_PATH"

if [ -n "${APPLE_SIGNING_IDENTITY:-}" ]; then
  codesign --force --timestamp --sign "$APPLE_SIGNING_IDENTITY" "$DMG_PATH"
fi

# Notarise and staple when Apple credentials are set
if [ -n "${APPLE_ID:-}" ] && [ -n "${APPLE_TEAM_ID:-}" ] && [ -n "${APPLE_APP_PASSWORD:-}" ]; then
  echo "Submitting $DMG_PATH for notarisation..."
  xcrun notarytool submit "$DMG_PATH" \
    --apple-id "$APPLE_ID" \
    --team-id "$APPLE_TEAM_ID" \
    --password "$APPLE_APP_PASSWORD" \
    --wait
  xcrun stapler staple "$DMG_PATH"
  xcrun stapler validate "$DMG_PATH"
else
  echo "Apple notarisation credentials not set; skipping notarisation"
fi

echo "Created $DMG_PATH"
