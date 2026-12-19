# Mac capture reliability verification

## Scope and proven failures

Build 709's installed assembly declares source revision `639049e`; the Mac source at that revision is identical to main at `9a33f21`.
This identifies the source baseline, not a byte-for-byte reproduction of its signing or installed native helper.

- **Saving could prevent copying.** On the baseline, a file occupying the configured save directory throws before the clipboard call. A file occupying the history-image directory does the same when saving only to history. The regression uses temporary folders and a fake clipboard. The fixed pipeline copies independently, retains the temporary image if necessary, and shows a warning.
- **A window click could capture the previous hovered window.** The real overlay controller, with two synthetic window geometries, captured A after a move over A followed by a click at B without an intervening move event. It also captured on button-down. Four of nine new selection cases failed before the input fix; all pass afterward.
- **Delayed uploads had no clipboard ownership check.** The old unconditional link-write behavior fails six ownership/preference cases in the extracted policy test. This is deterministic policy evidence, not a claim that a live cloud upload caused a particular reported incident.
- **Timer exits were unbalanced.** More-menu actions that keep the card open and fallback-menu cancellation lacked a timer restart; picker exceptions could bypass restart. Upload completion restarted a timer even while hovered. The new interaction-scope tests exercise cancellation, nested interactions, hover, close, and background work with a fake clock. Native UI confirmation remains required.

SQLite persistence failures already log an error and retain an in-memory history entry; they do **not** demonstrate a clipboard miss. Initial suspicion of that path was disproved by the detailed test output.

## Behavior after the change

Copy failures do not prevent saving. Saving failures do not prevent copying. A failed copy is reported as failed rather than inheriting an earlier successful-copy flag. PNG data is prepared before clearing the pasteboard, and a refused commit gets at most one retry while the pasteboard change count still belongs to that commit.

Automatic uploads preserve the capture on the clipboard. Explicit uploads may copy their resulting link only if copying is enabled, no newer capture began, and the pasteboard change count has not changed since the upload was requested. Preview-only suppresses these delayed copies; explicit Copy actions remain available. Native pasteboard change-count checks are best effort: macOS provides no cross-process compare-and-swap, so another process can still change ownership in the very small interval between checking and committing.

The card has one seven-second idle countdown. Hover, a pressed pointer, menus, drag-and-drop, and save pickers suspend it. Finishing an interaction starts a fresh idle countdown only after every interaction has ended. Background upload progress does not keep a card alive forever; uploads continue safely under their existing file-retention scopes if the card closes. Upload results cannot restart a closed card or dismiss one that is hovered or interacting.

Normal Window capture waits for a fresh down/up gesture on the same target, resolves the target from the click coordinates, and always supports Escape. Input predating the overlay and repeated Return events are ignored. Capture Again explicitly passes its repeat selection as a request argument; normal Window capture no longer consumes shared pending tool scripts. Menu and card action IDs, interactive/repeat selection, and completion method are logged without clipboard contents.

## Automated checks

```sh
dotnet test src/OddSnap.Mac.Tests
scripts/mac/test-overlay.sh
dotnet format whitespace OddSnap.Mac.sln --verify-no-changes --no-restore
dotnet format style OddSnap.Mac.sln --verify-no-changes --severity warn --no-restore
dotnet format analyzers OddSnap.Mac.sln --verify-no-changes --severity warn --no-restore
```

The overlay script runs both the existing 23 area gestures and the nine new two-window cases. It uses a blank `--test-screen`, never the real screen or clipboard. The Mac tests use temporary storage and fake clipboard writers. The pipeline regression was also run against an archived baseline source tree to distinguish pre-existing behavior from the fix.

## Required isolated desktop verification (pending)

Use an unlocked, idle test Mac only. Do not launch these checks on the operator's working Mac. Verify the console is unlocked immediately before input and stop if it becomes busy or locked. Leave unrelated apps and installed OddSnap bundles unchanged.

Build baseline and fixed bundles into separate test directories. Give each its own `ODDSNAP_HOME`, disable automatic update checks and every hotkey, set upload destination to `None`, disable automatic uploads, and create an empty destinations file with `LegacyImported: true`. Use only sample content. Launch the executable directly with the isolated home so it cannot forward to the installed instance's socket.

`scripts/mac/CaptureReliabilityFixture.swift` builds a native test app with two differently sized colored sample windows and an editable rich-text paste receiver. Its paste handler calls the actual NSTextView paste implementation and logs received attachment dimensions; it does not manufacture a successful paste. Compile with `swiftc -parse-as-library`, and run only on that test desktop.

1. Reproduce the baseline panel action and inspect the logged action ID. Distinguish Window from Capture Again before attributing the reported immediate selection.
2. From each menu style, select Window, wait without input, select sample A and then B in separate captures, and verify the saved image and real paste dimensions. Press Escape before selecting and ensure neither file nor clipboard changes.
3. Perform rapid alternating captures and Command-V pastes into the fixture's receiver, selecting all before each paste. Verify each paste corresponds to the newest selected window. Repeat with all three after-capture preferences; preview-only must preserve pre-existing text.
4. Open the card's Copy, More menu, fallback flyout, and Save picker; cancel and complete each. Check that hover and an open picker survive beyond seven seconds, and that dismissal occurs approximately seven seconds after the last interaction ends. Check Capture Again separately and confirm its repeat log.
5. Use isolated invalid save/history-folder paths and confirm the real image still pastes. Failed-write and delayed-link races remain injectable tests rather than live uploads; no credentials or cloud destinations are needed.

At the implementation checkpoint the designated Air console was locked, so no remote UI input or clipboard operations were sent. Successful builds and synthetic tests do not substitute for the real-paste and UI checks above. Keep the PR draft until those checks and CI/review are complete.
