#!/usr/bin/env bash
# Полная сборка Linux-пакетов: tar.gz + deb (+ rpm/pacman/appimage, если есть инструменты).
# Использование:
#   VERSION=1.1.0 RID=linux-x64 ./build-all.sh            # cli и gui
#   TARGETS="gui" VERSION=1.1.0 ./build-all.sh            # только GUI
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"

export VERSION="${VERSION:-1.1.0}"
export RID="${RID:-linux-x64}"
TARGETS="${TARGETS:-cli gui}"

echo "== publish + tar.gz + deb (targets: $TARGETS) =="
python3 "$REPO_ROOT/tools/build-linux.py" --version "$VERSION" --rids "$RID" \
  --targets "$(echo "$TARGETS" | tr ' ' ',')"

if command -v rpmbuild >/dev/null 2>&1; then
  echo "== .rpm =="
  TARGETS="$TARGETS" "$SCRIPT_DIR/rpm/build-rpm.sh"
else
  echo "== .rpm пропущен: нет rpmbuild =="
fi

if command -v makepkg >/dev/null 2>&1; then
  echo "== pacman =="
  for TARGET in $TARGETS; do
    TARGET="$TARGET" "$SCRIPT_DIR/arch/build-pacman.sh"
  done
else
  echo "== pacman пропущен: нет makepkg =="
fi

if command -v appimagetool >/dev/null 2>&1 || [[ -n "${APPIMAGETOOL:-}" ]]; then
  echo "== AppImage =="
  for TARGET in $TARGETS; do
    TARGET="$TARGET" "$SCRIPT_DIR/appimage/build-appimage.sh"
  done
else
  echo "== AppImage пропущен: нет appimagetool (APPIMAGETOOL=/путь/к/appimagetool) =="
fi

echo
echo "Артефакты:"
ls -1sh "$REPO_ROOT/dist" | grep -Ev '^total|publish' || true
