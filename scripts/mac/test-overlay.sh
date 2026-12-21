#!/usr/bin/env bash
# Plays mouse and key gestures on the selection screen's pretend display (--test-screen: nothing
# is shown and Screen Recording is not needed) and checks what each gesture does. Every case that
# once left a dragged area waiting for Return is here, so none can come back unnoticed.
#
#   scripts/mac/test-overlay.sh [path/to/oddsnap-native]
#
# Without a path it builds the helper from src/OddSnap.Mac/Native first.
#
# OddSnap is free software under GPL-3.0-or-later.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/oddsnap-overlay-test.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

HELPER="${1:-}"
if [[ -z "$HELPER" ]]; then
    HELPER="$WORK/oddsnap-native"
    echo "Building the native helper"
    xcrun swiftc -O -parse-as-library -swift-version 5 -o "$HELPER" "$ROOT"/src/OddSnap.Mac/Native/*.swift || exit 1
fi

PASSED=0
FAILED=0

# The same controller also selects between synthetic windows, without ScreenCaptureKit.
python3 "$ROOT/scripts/mac/test-window-selection.py" "$HELPER" || exit 1

field() { plutil -extract "$2" raw -o - - <<<"$1" 2>/dev/null; }

# run NAME EXPECT ARGS...
#   EXPECT is status/by (ok/release), status/code (error/waiting), status/kind (ok/ruler) or
#   cancelled. The helper keeps running while its standard input is open, so it gets a pipe that
#   stays open longer than any case.
run() {
    local name="$1" expect="$2"
    shift 2
    local out status detail actual
    out="$("$HELPER" overlay --test-screen 1440x900 --out "$WORK/$name.png" --timeout 30 --script-settle 1200 "$@" < <(sleep 25 2>/dev/null))"
    status="$(field "$out" status)"
    case "$status" in
        ok) detail="$(field "$out" by)"; [[ -z "$detail" ]] && detail="$(field "$out" kind)" ;;
        error) detail="$(field "$out" code)" ;;
        *) detail="" ;;
    esac
    actual="$status${detail:+/$detail}"
    if [[ "$actual" == "$expect" ]]; then
        PASSED=$((PASSED + 1))
        echo "pass  $name ($actual)"
    else
        FAILED=$((FAILED + 1))
        echo "FAIL  $name: expected $expect, got $actual"
        echo "      $out"
    fi
}

DRAG="down:100,100 drag:400,300"

# Captures the moment the mouse comes up, whatever happens next.
run release                 ok/release  --mode area --script "$DRAG up:400,300"
run moved-after-release     ok/release  --mode area --script "$DRAG up:400,300 move:460,330 wait:600"
run key-after-release       ok/release  --mode area --script "$DRAG up:400,300 key:0 wait:600"
run second-click-in-box     ok/release  --mode area --script "$DRAG up:400,300 wait:100 down:250,200 up:250,200 wait:600"
run select-moved            ok/release  --mode select --script "$DRAG up:400,300 move:460,330 wait:600"
run select-recording-moved  ok/release  --mode select --allow-screen --script "$DRAG up:400,300 move:460,330 wait:600"
run scroll-drag-moved       ok/release  --mode select --pick-scroll --script "$DRAG up:400,300 move:460,330 wait:600"
run capture-again-moved     ok/script   --mode area --script "rect:100,100,300,200 move:900,700 wait:600"
run old-delay-ignored       ok/release  --mode area --release-delay 500 --script "$DRAG up:400,300 move:460,330 wait:600"

# A missed mouse-up: the pointer moves with no button down while a drag is still open.
run lost-mouse-up           ok/missed-release  --mode area --script "$DRAG move:420,320"

# A stray click or a sliver is dropped: no hidden box is left for Return to take.
run sliver-leaves-nothing   error/waiting --mode area --script "down:100,100 drag:400,102 up:400,102 key:36"
run click-leaves-nothing    error/waiting --mode area --script "down:100,100 up:100,100 key:36"

# Esc always cancels.
run esc-while-dragging      cancelled   --mode area --script "$DRAG key:53"

# The ruler measures on release, as before.
run ruler                   ok/ruler    --mode ruler --script "down:10,10 drag:110,10 up:110,10"
run ruler-with-confirm      ok/ruler    --mode ruler --confirm-with-return --script "down:10,10 drag:110,10 up:110,10"

# Press Enter to confirm a selection (the setting, off unless chosen): the box waits for Return,
# Enter on the keypad or a click on it, and can be moved first.
run confirm-waits           error/waiting --mode area --confirm-with-return --script "$DRAG up:400,300 move:460,330"
run confirm-return          ok/return   --mode area --confirm-with-return --script "$DRAG up:400,300 move:460,330 key:36"
run confirm-keypad-enter    ok/return   --mode area --confirm-with-return --script "$DRAG up:400,300 key:76"
run confirm-click-box       ok/click    --mode area --confirm-with-return --script "$DRAG up:400,300 down:250,200 up:250,200"
run confirm-move-then-return ok/return  --mode area --confirm-with-return --script "$DRAG up:400,300 down:250,200 drag:350,260 up:350,260 key:36"
run confirm-select-return   ok/return   --mode select --confirm-with-return --script "$DRAG up:400,300 key:36"
run confirm-esc             cancelled   --mode area --confirm-with-return --script "$DRAG up:400,300 key:53"
run confirm-capture-again   ok/script   --mode area --confirm-with-return --script "rect:100,100,300,200 move:900,700"

echo
echo "$PASSED passed, $FAILED failed"
[[ $FAILED -eq 0 ]]
