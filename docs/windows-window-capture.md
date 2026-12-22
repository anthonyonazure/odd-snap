# Independent window capture

PR: https://github.com/anthonyonazure/odd-snap/pull/14

A window capture should ask the operating system for that window's picture. Cropping a desktop screenshot cannot recover hidden pixels. This is separation of concerns: picking a window and obtaining its picture are different operations.

## What other tools establish

Research checked on 2026-12-22. These are documentation/source findings, not hands-on tests of those products. Advertising “window capture” does not establish occlusion support. Scrolling capture is a different feature.

| Tool | Covered-window result and evidence |
| --- | --- |
| macOS Screenshot | Apple's [window/menu instructions](https://support.apple.com/en-bh/102646) describe separate window capture with optional shadow. The article does not explicitly promise covered-pixel recovery, so that exact behavior was not independently confirmed here. Apple's [desktop-independent filter](https://developer.apple.com/documentation/screencapturekit/sccontentfilter/init(desktopindependentwindow:)) supplies the API for independent capture. |
| CleanShot X | [Official features](https://cleanshot.com/features) document window capture and backgrounds. **Covered-window recovery unconfirmed**: no primary source inspected explicitly guarantees it. |
| Windows Snipping Tool | [Microsoft's instructions](https://support.microsoft.com/en-us/windows/apps/use-snipping-tool-to-capture-screenshots.) describe window snips but do not specify covered-pixel recovery. **Current-version occlusion behavior unconfirmed** from primary sources. |
| ShareX | **Desktop crop in the inspected ordinary window path.** [`Screenshot.CaptureWindow`](https://github.com/ShareX/ShareX/blob/706503d26ebbbfc9d3b5a1130693c9c2733eaad5/ShareX.ScreenCaptureLib/Screenshot.cs) obtains window bounds and calls desktop rectangle capture. This does not establish every optional/transparent mode's behavior. |
| Greenshot | **Depends on mode/application.** [CaptureHelper](https://github.com/greenshot/greenshot/blob/a771a8c7c19a6d13121ab22b94cd7bc192e59810/src/Greenshot/Helpers/CaptureHelper.cs) selects GDI/PrintWindow on Windows 11, has Aero paths, and can fall back to Screen. Its [desktop path](https://github.com/greenshot/greenshot/blob/a771a8c7c19a6d13121ab22b94cd7bc192e59810/src/Greenshot.Base/Core/WindowCapture.cs) uses desktop BitBlt. GDI can recover covered content when the target renders it; it is not an unconditional guarantee. |
| Snagit | [TechSmith's features](https://www.techsmith.com/snagit/features/) document window/menu selection and scrolling. **Covered-window recovery unconfirmed** for current Windows/macOS releases; the inspected help does not promise it. |

The defensible standard is independent acquisition with honest failure when unavailable. It is not a claim that every competing tool already does this.

## Existing code and new behavior

Previously, `WindowDetector` remembered rectangles but not window identities. A click emitted `RegionSelected`, which cropped the frozen desktop. Active-window capture called `ScreenCapture.CaptureRegion`. Neither WGC nor PrintWindow acquisition existed.

The z-order snapshot now remembers HWND, process/thread and physical DWM bounds. Hover and click use the same snapshot. The first window occupying the pointer wins; menus, tooltips and shell windows block selection underneath. `IGraphicsCaptureItemInterop.CreateForWindow`, a free-threaded frame pool and hardware D3D acquire the window; WARP software rendering is the retry. There is no desktop-crop fallback, target activation or focus change by the acquisition code.

Window clicks use live pixels at click time, which can differ from the frozen preview. Dragged areas retain the frozen screenshot. Screenshot, OCR, scan, sticker and upscale callbacks consume the acquired window only while the preview is pristine; editor, history and clipboard handlers remain shared. After any annotation or Cut Out, live-window highlighting is disabled and clicking or dragging captures the edited frozen pixels. The overlay labels this as an edited screenshot. Removing or covering pixels must never be undone by acquiring fresh window content.

Mac code already uses `SCContentFilter(desktopIndependentWindow:)` in `Native/Capture.swift`. Its window path retains a window ID and calls independent acquisition. It does not share this Windows acquisition defect. This was code inspection only; no Mac code or screen was changed.

## Decisions and limits

- **PrintWindow evaluated, not enabled:** `PW_RENDERFULLCONTENT` is a compatibility option, but owner-dependent rendering lacks a reliable completeness signal. Microsoft's [contract](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-printwindow) describes synchronous, potentially blocking owner execution. A thread timeout cannot safely cancel it. WARP then explicit failure avoids misleading output and stranded native calls.
- **Frozen versus live:** only dragged regions promise the frozen moment. Window clicks capture at acquisition time. Menus/tooltips are separate windows and are not assembled into their owner; drag an area to include them as seen.
- **Bounds/scaling/monitors:** DWM physical bounds must agree with WGC content size. No monitor clipping or logical scaling is applied. Partly off-screen windows are requested in full; mismatched dimensions refuse rather than truncate. Moving, resizing or minimizing during acquisition refuses. Mixed-DPI and multiple-monitor hardware need acceptance testing.
- **Shadows/rounded corners:** use the DWM visual frame, not invisible resize margins. No synthetic shadow is added. Preserve compositor premultiplied alpha; never fill corners from the desktop. Exact decorated-window geometry and corners need Windows acceptance.
- **Indicator/builds:** retain Windows' brief capture border. [Borderless capture](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.graphicscapturesession.isborderrequired) requires newer APIs and consent, neither requested here. HWND capture begins at [build 18362](https://learn.microsoft.com/en-us/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createforwindow); the app already targets 19041. Unsupported sessions fail explicitly.
- **Remote/Cloud PC:** [WARP](https://learn.microsoft.com/en-us/windows/win32/direct3darticles/directx-warp) removes the hardware GPU requirement, but cannot guarantee capture in locked/disconnected or policy-restricted sessions. Those fail explicitly. No Cloud PC access was performed.
- **Elevated/protected:** no elevation or policy change. Windows enforces access; readable nonzero affinity refuses. Unreadable affinity is not a permission override. API errors and fully transparent output refuse. Successful opaque single-color frames, including black, are accepted. RGB uniformity cannot distinguish a blank document from an acquisition failure; known display affinity and WGC access errors enforce protection instead. If Windows returns opaque black without an error and affinity cannot identify protection, it is indistinguishable from a legitimate black window: retry once with WARP, then return the black picture with a plain-language notice if it stays black. Normal save/copy handling continues. The notice stays visible until dismissed so the result toast cannot replace it. A successful non-black retry has no notice, and other solid colors need no retry or notice. Protected sub-content may also remain black.
- **Closing/resources:** recheck handle, process/thread, visibility and geometry before/after acquisition. Close/resize failure returns no image. Frames, sessions, pools, devices and staging textures are disposed. Frame waiting is two seconds per backend; native driver calls themselves are not interruptible by that deadline.
- **Fallback:** explain independent capture is unavailable and offer an explicit dragged-area capture of visible pixels. Do not save, copy or open a substitute crop.

## Verification

The regression-first CI test creates generated green/blue and red overlapping windows. It checks hidden pixels, dimensions and unchanged foreground HWND, with normal device selection and forced software rendering. It requires `ODDSNAP_IT_WINDOW_CAPTURE=1`, `GITHUB_ACTIONS=true` and `RUNNER_ENVIRONMENT=github-hosted`; it cannot run on a workstation or Cloud PC and never invokes clipboard APIs.

Tests cover popup blocking, geometry mismatch, transparent output, valid solid-color output, hardware/software retry, explicit total failure and invalid handles. Native regression gestures cover Cut Out, erasure baked into Cut Out, Eraser, Blur, undo, redo, annotation deletion and several cuts followed by switching to Rectangle, OCR, Scan, Sticker or Upscale and clicking a window; returned pixels must match the edited preview even after the underlying app changes. Native black and white windows are also captured on the disposable runner. Unit cases cover black then real content, black twice with one notice, and other solid colors without notices. Existing route/persistence tests remain. Local Windows-targeted app/test compilation succeeds on macOS with warnings as errors; that is not runtime proof.

The first implementation run [51032936439](https://github.com/anthonyonazure/odd-snap/actions/runs/51032936439), revision `ef2f701`, passed all 607 Windows tests, including both real overlap tests (normal device selection and forced WARP), with no skips. Later revisions add decorated/off-screen/protected-window and annotation checks; their final results are tracked in the PR. Mixed scaling, multiple monitors, decorated/rounded windows, partly off-screen apps, GPU apps, elevation and the actual Cloud PC session still require real acceptance. No installation or Cloud PC access is performed; the separately authorized installer handoff is described below.

Baseline evidence: [run 51032080127](https://github.com/anthonyonazure/odd-snap/actions/runs/51032080127), revision `95d7b61`: 599 tests, 597 passed and both overlap cases failed. Hidden target pixels expected green (`-16711936`) but were red (`-65536`), the covering window's color. This is a reproduced native acquisition defect, not just a source assertion.

## Review corrections and installer candidate

The review of `81cdf60` found two blockers: Cut Out baked edits into the screenshot then cleared the annotation stack, allowing a later window click to restore live content; and RGB-uniformity rejected valid solid-color windows. The follow-up uses the frozen edited screenshot as the source of truth whenever either annotations or baked Cut Out history remain, with a renderer guard as well as a selection guard. Undoing all edits can restore pristine window capture; undoing a cut that restores an annotation still keeps frozen capture.

Audit of screenshot writes found construction, Cut Out, Cut Out undo, and the former temporary live annotation canvas. That temporary replacement was removed. Blur, Eraser, filled shapes and other annotation tools use the annotation stack and therefore all disable live acquisition while present. Editor crops already use the frozen editor canvas, and dragged/freeform captures remain frozen.

The distinct delivery candidate is `0.9.2-clipboard.6`, above clipboard versions 1 through 5. The Settings sidebar shows the full prerelease version; the legacy About label still shows `v0.9.2`. Final head, regression evidence and installer hash/upload confirmation are recorded in the PR and coordinator handoff. No merge or release is part of delivery.
