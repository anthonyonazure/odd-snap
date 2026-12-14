#!/usr/bin/env bash
# Checks how scrolling capture measures each step and chooses the next one, on made-up pages: no
# screen, no window and no permission needed. The cases include every way it has failed on a real
# Mac (swipes Edge let go by, the bounce past a page's end, a tool turning scrolling around).
#
#   scripts/mac/test-scroll.sh [path/to/oddsnap-native]
#
# Without a path it builds the helper from src/OddSnap.Mac/Native first.
#
# OddSnap is free software under GPL-3.0-or-later.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/oddsnap-scroll-test.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

HELPER="${1:-}"
if [[ -z "$HELPER" ]]; then
    HELPER="$WORK/oddsnap-native"
    echo "Building the native helper"
    xcrun swiftc -O -parse-as-library -swift-version 5 -o "$HELPER" "$ROOT"/src/OddSnap.Mac/Native/*.swift || exit 1
fi

OUT="$("$HELPER" scroll-selftest < /dev/null)"
STATUS=$?
echo "$OUT"
exit $STATUS
