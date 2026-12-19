#!/usr/bin/env python3
"""Exercise the real overlay controller on two synthetic windows; never access a display."""
import json
import selectors
import subprocess
import sys

helper = sys.argv[1]
cases = [
    ("waits-for-choice", "move:50,50 wait:50", "waiting", None, []),
    ("press-alone-does-not-capture", "move:50,50 down:50,50 wait:50", "waiting", None, []),
    ("clicked-window-not-stale-hover", "move:50,50 down:500,50 up:500,50", "ok", 2, []),
    ("choose-first-window", "click:50,50", "ok", 1, []),
    ("different-release-cancels-click", "move:50,50 down:50,50 up:500,50", "waiting", None, []),
    ("opening-release-is-not-choice", "move:50,50 up:50,50 wait:50", "waiting", None, ["--test-button-held"]),
    ("fresh-choice-after-opening-release", "up:50,50 down:500,50 up:500,50", "ok", 2, ["--test-button-held"]),
    ("escape", "move:50,50 key:53", "cancelled", None, []),
    ("repeat-is-explicit", "window:500,50", "ok", 2, []),
]
failed = 0
for name, script, expected, window_id, extra in cases:
    args = [helper, "overlay", "--test-screen", "900x600", "--test-windows", "--report-only",
            "--mode", "window", "--timeout", "5", "--script-settle", "50", "--script", script, *extra]
    with subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE) as process:
        with selectors.DefaultSelector() as selector:
            selector.register(process.stdout, selectors.EVENT_READ)
            if not selector.select(10):
                process.kill()
                raise RuntimeError(f"{name}: helper timed out")
            line = process.stdout.readline()
        result = json.loads(line)
        process.wait(timeout=5)
    actual = result.get("code") if result.get("status") == "error" else result.get("status")
    passed = actual == expected and (window_id is None or result.get("windowId") == window_id)
    print(f"{'PASS' if passed else 'FAIL'} {name}: {result}")
    failed += not passed
sys.exit(1 if failed else 0)
