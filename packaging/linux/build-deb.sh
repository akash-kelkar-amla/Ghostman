#!/usr/bin/env bash
set -euo pipefail

# Builds ghostman_<version>_amd64.deb (ADR 0066).
# Usage: build-deb.sh <version> <publish_dir> <output_dir>
VERSION="${1:?version required}"
PUBLISH_DIR="${2:?publish_dir required}"
OUTPUT_DIR="${3:?output_dir required}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
WORK_DIR="$(mktemp -d)"
trap 'rm -rf "$WORK_DIR"' EXIT

PKG_ROOT="$WORK_DIR/pkg"
mkdir -p "$PKG_ROOT/DEBIAN" \
         "$PKG_ROOT/opt/ghostman" \
         "$PKG_ROOT/usr/bin" \
         "$PKG_ROOT/usr/share/applications" \
         "$PKG_ROOT/usr/share/icons/hicolor/256x256/apps" \
         "$OUTPUT_DIR"

cp -R "$PUBLISH_DIR"/. "$PKG_ROOT/opt/ghostman/"
chmod +x "$PKG_ROOT/opt/ghostman/Ghostman.Desktop"
ln -s /opt/ghostman/Ghostman.Desktop "$PKG_ROOT/usr/bin/ghostman"
cp "$SCRIPT_DIR/ghostman.desktop" "$PKG_ROOT/usr/share/applications/ghostman.desktop"

# Extract a 256x256 PNG icon from Ghostman.ico if ImageMagick is available
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
if command -v convert >/dev/null 2>&1; then
  convert "$REPO_ROOT/src/Ghostman.Desktop/Assets/Ghostman.ico[0]" -resize 256x256 "$PKG_ROOT/usr/share/icons/hicolor/256x256/apps/ghostman.png" || true
fi

cat > "$PKG_ROOT/DEBIAN/control" <<EOF
Package: ghostman
Version: $VERSION
Section: devel
Priority: optional
Architecture: amd64
Maintainer: Ghostman <noreply@github.com>
Description: Cross-platform HTTP client and API workbench
 Ghostman is a desktop HTTP client with collections, environments,
 scripting, and optional cloud sync.
EOF

OUT_DEB="$OUTPUT_DIR/ghostman_${VERSION}_amd64.deb"
dpkg-deb --build --root-owner-group "$PKG_ROOT" "$OUT_DEB"
echo "Created $OUT_DEB"
