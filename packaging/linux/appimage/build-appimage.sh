#!/usr/bin/env bash
# Сборка AppImage (нужен appimagetool; при отсутствии — скачивается в .tools/).
# Использование: VERSION=1.1.0 RID=linux-x64 TARGET=cli|gui ./build-appimage.sh
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"

VERSION="${VERSION:-1.1.0}"
RID="${RID:-linux-x64}"
TARGET="${TARGET:-cli}"

case "$RID" in
  linux-x64)   APPIMAGE_ARCH=x86_64 ;;
  linux-arm64) APPIMAGE_ARCH=aarch64 ;;
  *) echo "неизвестный RID: $RID" >&2; exit 1 ;;
esac

case "$TARGET" in
  cli)
    BINARY=keenetic-cli
    DESKTOP="$SCRIPT_DIR/keenetic-cli.desktop"
    ICON=""
    DESKTOP_NAME=keenetic-cli
    ;;
  gui)
    BINARY=keenetic-gui
    DESKTOP="$REPO_ROOT/packaging/linux/gui/keenetic-gui.desktop"
    ICON="$REPO_ROOT/packaging/linux/gui/keenetic-gui.png"
    DESKTOP_NAME=keenetic-gui
    ;;
  *) echo "неизвестный TARGET: $TARGET" >&2; exit 1 ;;
esac

PUBLISH_DIR="$REPO_ROOT/dist/publish/$TARGET/$RID"
if [[ ! -x "$PUBLISH_DIR/$BINARY" ]]; then
  echo "нет бинарника $PUBLISH_DIR/$BINARY — сначала: python3 tools/build-linux.py" >&2
  exit 1
fi

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

APPDIR="$WORK/AppDir"
install -Dm755 "$PUBLISH_DIR/$BINARY" "$APPDIR/usr/bin/$BINARY"
install -Dm644 "$DESKTOP" "$APPDIR/$DESKTOP_NAME.desktop"
install -Dm644 "$DESKTOP" "$APPDIR/usr/share/applications/$DESKTOP_NAME.desktop"

if [[ -n "$ICON" && -f "$ICON" ]]; then
  install -Dm644 "$ICON" "$APPDIR/$DESKTOP_NAME.png"
  install -Dm644 "$ICON" "$APPDIR/.DirIcon"
fi

cat > "$APPDIR/AppRun" <<EOF
#!/bin/sh
HERE="\$(dirname "\$(readlink -f "\$0")")"
exec "\$HERE/usr/bin/$BINARY" "\$@"
EOF
chmod +x "$APPDIR/AppRun"

TOOL="${APPIMAGETOOL:-}"
if [[ -z "$TOOL" ]]; then
  TOOL="$REPO_ROOT/.tools/appimagetool-$APPIMAGE_ARCH.AppImage"
  if [[ ! -x "$TOOL" ]]; then
    mkdir -p "$REPO_ROOT/.tools"
    echo "скачиваем appimagetool..." >&2
    curl -fsSL -o "$TOOL" \
      "https://github.com/AppImage/AppImageKit/releases/download/continuous/appimagetool-$APPIMAGE_ARCH.AppImage"
    chmod +x "$TOOL"
  fi
fi

mkdir -p "$REPO_ROOT/dist"
OUT="$REPO_ROOT/dist/$BINARY-$VERSION-$APPIMAGE_ARCH.AppImage"
ARCH="$APPIMAGE_ARCH" "$TOOL" --appimage-extract-and-run "$APPDIR" "$OUT" 2>/dev/null \
  || ARCH="$APPIMAGE_ARCH" "$TOOL" "$APPDIR" "$OUT"

echo "готово: ${OUT#$REPO_ROOT/}"
