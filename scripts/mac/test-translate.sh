#!/usr/bin/env bash
# Checks how recognized text is prepared for translation: lines a page wrapped in the middle of a
# sentence are joined, real line breaks stay. No screen, language pack or permission needed.
#
#   scripts/mac/test-translate.sh [path/to/oddsnap-native]
#
# Without a path it builds the helper from src/OddSnap.Mac/Native first.
#
# OddSnap is free software under GPL-3.0-or-later.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/oddsnap-translate-test.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

HELPER="${1:-}"
if [[ -z "$HELPER" ]]; then
    HELPER="$WORK/oddsnap-native"
    echo "Building the native helper"
    xcrun swiftc -O -parse-as-library -swift-version 5 -o "$HELPER" "$ROOT"/src/OddSnap.Mac/Native/*.swift || exit 1
fi

OUT="$("$HELPER" translate-selftest < /dev/null)"
STATUS=$?
echo "$OUT"
exit $STATUS
