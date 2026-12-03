#!/usr/bin/env bash
# Сборка .deb из уже опубликованного бинарника (делегируется в tools/build-linux.py).
# Использование: VERSION=1.1.0 RID=linux-x64 TARGET=cli|gui ./build-deb.sh
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"

VERSION="${VERSION:-1.1.0}"
RID="${RID:-linux-x64}"
TARGET="${TARGET:-cli}"

python3 "$REPO_ROOT/tools/build-linux.py" --version "$VERSION" --rids "$RID" --targets "$TARGET" --no-tar
