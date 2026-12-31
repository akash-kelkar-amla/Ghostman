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

convert "$REPO_ROOT/src/Ghostman.Desktop/Assets/Ghostman.ico[0]" -resize 256x256 "$APPDIR/ghostman.png"   # ImageMagick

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
