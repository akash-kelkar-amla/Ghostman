#!/usr/bin/env bash
set -euo pipefail

# Builds Ghostman-<version>-x86_64.AppImage (ADR 0066).
# Usage: build-appimage.sh <version> <publish_dir> <output_dir>
VERSION="${1:?version required}"
PUBLISH_DIR="${2:?publish_dir required}"
OUTPUT_DIR="${3:?output_dir required}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
WORK_DIR="$(mktemp -d)"
trap 'rm -rf "$WORK_DIR"' EXIT

APPDIR="$WORK_DIR/Ghostman.AppDir"
mkdir -p "$APPDIR/usr/bin" "$OUTPUT_DIR"
cp -R "$PUBLISH_DIR"/. "$APPDIR/usr/bin/"
chmod +x "$APPDIR/usr/bin/Ghostman.Desktop"

cat > "$APPDIR/AppRun" <<'EOF'
#!/usr/bin/env bash
HERE="$(dirname "$(readlink -f "$0")")"
exec "$HERE/usr/bin/Ghostman.Desktop" "$@"
EOF
chmod +x "$APPDIR/AppRun"

sed 's|Exec=/usr/bin/ghostman %U|Exec=Ghostman.Desktop %U|' "$SCRIPT_DIR/ghostman.desktop" > "$APPDIR/ghostman.desktop"

if command -v convert >/dev/null 2>&1; then
  convert "$REPO_ROOT/src/Ghostman.Desktop/Assets/Ghostman.ico[0]" -resize 256x256 "$APPDIR/ghostman.png" || true
fi
if [ ! -f "$APPDIR/ghostman.png" ]; then
  # 1x1 transparent PNG fallback so appimagetool never fails on missing icon
  printf '\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR\x00\x00\x00\x01\x00\x00\x00\x01\x08\x06\x00\x00\x00\x1f\x15\xc4\x89\x00\x00\x00\nIDATx\x9cc\x00\x01\x00\x00\x05\x00\x01\r\n-\xb4\x00\x00\x00\x00IEND\xaeB`\x82' > "$APPDIR/ghostman.png"
fi

APPIMAGETOOL="$WORK_DIR/appimagetool"
if command -v appimagetool >/dev/null 2>&1; then
  APPIMAGETOOL="$(command -v appimagetool)"
else
  curl -fsSL -o "$APPIMAGETOOL" "https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage"
  chmod +x "$APPIMAGETOOL"
fi

OUT_IMG="$OUTPUT_DIR/Ghostman-$VERSION-x86_64.AppImage"
ARCH=x86_64 "$APPIMAGETOOL" --appimage-extract-and-run "$APPDIR" "$OUT_IMG"
echo "Created $OUT_IMG"
