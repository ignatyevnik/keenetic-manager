#!/usr/bin/env bash
# Сборка RPM из опубликованных бинарников (нужен rpmbuild).
# Использование: VERSION=1.1.0 RID=linux-x64 TARGETS="cli gui" ./build-rpm.sh
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"

VERSION="${VERSION:-1.1.0}"
RID="${RID:-linux-x64}"
TARGETS="${TARGETS:-cli gui}"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
mkdir -p "$WORK"/{BUILD,RPMS,SOURCES,SPECS,SRPMS}

[[ -f "$REPO_ROOT/README.md" ]] && cp "$REPO_ROOT/README.md" "$WORK/SOURCES/README.md"

for TARGET in $TARGETS; do
  case "$TARGET" in
    cli)
      PACKAGE=keenetic-cli
      BINARY=keenetic-cli
      SPEC="$SCRIPT_DIR/keenetic-cli.spec"
      PUBLISH_DIR="$REPO_ROOT/dist/publish/cli/$RID"
      ;;
    gui)
      PACKAGE=keenetic-gui
      BINARY=keenetic-gui
      SPEC="$SCRIPT_DIR/keenetic-gui.spec"
      PUBLISH_DIR="$REPO_ROOT/dist/publish/gui/$RID"
      cp "$REPO_ROOT/packaging/linux/gui/keenetic-gui.desktop" "$WORK/SOURCES/"
      cp "$REPO_ROOT/packaging/linux/gui/keenetic-gui.png" "$WORK/SOURCES/"
      ;;
    *) echo "неизвестный TARGET: $TARGET" >&2; exit 1 ;;
  esac

  if [[ ! -x "$PUBLISH_DIR/$BINARY" ]]; then
    echo "нет бинарника $PUBLISH_DIR/$BINARY — сначала: python3 tools/build-linux.py" >&2
    exit 1
  fi

  cp "$PUBLISH_DIR/$BINARY" "$WORK/SOURCES/$BINARY"
  sed "s/^Version:.*/Version:        $VERSION/" "$SPEC" > "$WORK/SPECS/$PACKAGE.spec"

  rpmbuild -bb --define "_topdir $WORK" "$WORK/SPECS/$PACKAGE.spec"
done

mkdir -p "$REPO_ROOT/dist"
find "$WORK/RPMS" -name '*.rpm' -exec cp {} "$REPO_ROOT/dist/" \;
ls -1 "$REPO_ROOT/dist"/*.rpm
