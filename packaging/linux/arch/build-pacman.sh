#!/usr/bin/env bash
# Сборка pacman-пакета (Arch) из опубликованного бинарника. Нужен makepkg.
# Использование: VERSION=1.1.0 RID=linux-x64 TARGET=cli|gui ./build-pacman.sh
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"

VERSION="${VERSION:-1.1.0}"
RID="${RID:-linux-x64}"
TARGET="${TARGET:-cli}"

case "$TARGET" in
  cli)
    BINARY=keenetic-cli
    PKGBUILD_FILE="$SCRIPT_DIR/PKGBUILD"
    PUBLISH_DIR="$REPO_ROOT/dist/publish/cli/$RID"
    ;;
  gui)
    BINARY=keenetic-gui
    PKGBUILD_FILE="$SCRIPT_DIR/PKGBUILD.gui"
    PUBLISH_DIR="$REPO_ROOT/dist/publish/gui/$RID"
    ;;
  *) echo "неизвестный TARGET: $TARGET" >&2; exit 1 ;;
esac

if [[ ! -x "$PUBLISH_DIR/$BINARY" ]]; then
  echo "нет бинарника $PUBLISH_DIR/$BINARY — сначала: python3 tools/build-linux.py" >&2
  exit 1
fi

if [[ $EUID -eq 0 ]]; then
  echo "makepkg нельзя запускать от root" >&2
  exit 1
fi

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

cp "$PKGBUILD_FILE" "$WORK/PKGBUILD"
cp "$PUBLISH_DIR/$BINARY" "$WORK/$BINARY"
[[ -f "$REPO_ROOT/README.md" ]] && cp "$REPO_ROOT/README.md" "$WORK/README.md"

if [[ "$TARGET" == "gui" ]]; then
  cp "$REPO_ROOT/packaging/linux/gui/keenetic-gui.desktop" "$WORK/"
  cp "$REPO_ROOT/packaging/linux/gui/keenetic-gui.png" "$WORK/"
fi

sed -i "s/^pkgver=.*/pkgver=$VERSION/" "$WORK/PKGBUILD"

pushd "$WORK" >/dev/null
makepkg -Cf --noconfirm
popd >/dev/null

mkdir -p "$REPO_ROOT/dist"
cp "$WORK"/*.pkg.tar.* "$REPO_ROOT/dist/"
ls -1 "$REPO_ROOT/dist"/*.pkg.tar.*
