# Windows clipboard candidate and Cloud PC handoff

Candidate: **0.9.2-clipboard.2**, from merged [PR 13](https://github.com/anthonyonazure/odd-snap/pull/13). This is a CI candidate, not a public release. The confirmed target is **vortexwgsqhj** (W365 DEV, last reported Tailscale address 100.101.110.118). `testing01` is not this Cloud PC.

## Findings and scope

Mac PR 12 separates capture persistence from copying and prevents delayed upload links from replacing newer clipboard data. Windows had the same ordering problem: `PersistCaptureAsync` threw and disposed the output bitmap before the clipboard payload was prepared. A real file occupying the requested save-directory path reproduces this for ordinary captures and stickers.

The Windows fix retains the output after file/history errors, reports the failure, and opens a pinned recovery preview even for copy-only mode. Cancelling the save dialog still cancels that result. Preview-only still avoids automatic image copying. A successful requested save remains available even if history fails. Automatic uploads leave the clipboard alone and offer a clickable upload notice. The notice stays pinned when History is disabled, so the link is not lost; with History enabled the link is also retained there. Explicit cloud links check the Windows clipboard sequence and capture generation, and do not retry a delayed link over a newer copy.

Windows already uses `Clipboard.SetDataObject(..., true)` on its UI thread, with retries for a busy clipboard. This persists the data beyond the source object's lifetime. No change to remote-desktop clipboard redirection, corporate policy, or security settings is involved. See Microsoft's [SetDataObject contract](https://learn.microsoft.com/en-us/dotnet/api/system.windows.forms.clipboard.setdataobject) and [clipboard sequence contract](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getclipboardsequencenumber). The sequence check is best effort, not atomic across processes; zero fails closed.

## Evidence

- Baseline commit `099de702af949db39bbd8a29e7746f20c61871ae`, [run 50843461853](https://github.com/anthonyonazure/odd-snap/actions/runs/50843461853): 544 Windows tests, 542 passed and the two new save-obstruction cases failed with `IOException`. Tests use generated 2×2 images and temporary files, with no screenshot, application window, or real user clipboard.
- Modified Windows-targeted app and tests compile on macOS with warnings as errors. This is compilation, not Windows runtime evidence.
- The Windows CI suite includes a deliberately opt-in, disposable-runner-only native clipboard test: 20 generated image round trips after disposing the source bitmap, PNG and bitmap pixel checks, and stale-link rejection after both another copy and a new capture. It cannot run on the CPC or a normal workstation, even if the clipboard opt-in variable is set.
- Candidate Windows test and packaging results must be checked against the final PR revision before installation. Do not install baseline artifacts.
- History failure isolation is implemented but the reproduced baseline defect is specifically file-save obstruction. Do not describe the test as a reproduced database failure.
- The independent website audit failure is addressed with the same Vite 6.4.6 manifest/lockfile-only fix as PR 12.

## Local installation handoff

No approved management route was available at dispatch: the coordinator reported the confirmed CPC offline for six days. No remote login, screen takeover, software installation, clipboard access, or settings changes were made on it.

1. During a convenient break, connect normally to **W365 DEV** and confirm Windows reports computer name **vortexwgsqhj**. Check its processor architecture. Use only that architecture's candidate package from the successful PR build. Transfer/download through an already approved corporate route; do not enable cross-device clipboard or change access controls.
2. Before changing anything, note the existing OddSnap version and executable location (Task Manager → OddSnap → Open file location). Obtain/retain the current installer for rollback. Exit OddSnap normally from its tray menu. Do not force-close it while work is in progress.
3. Make a dated backup of the existing application folder and its data. For an installed copy, preserve `%APPDATA%\OddSnap`, the actual Pictures `OddSnap History` folder, and the configured screenshot folder. Pictures may be redirected to OneDrive; use its actual location. For portable mode, preserve the whole portable root, including `OddSnap`, `History`, and `Screenshots` as applicable. Keep the backups on the CPC or approved company storage. Never overwrite a portable copy with Setup without deciding to migrate it.
4. Verify the supplied installer hash. Install **App-OddSnap-Setup-x64.exe** only if the CPC is x64 and the current version is older than this candidate; otherwise stop for a matching package/update plan. If Windows or corporate management blocks it, stop and use the normal IT approval process. Do not bypass signing, SmartScreen, or execution-policy controls.
5. Open the installed app normally. Confirm the existing hotkeys, capture destination, after-capture choice, and history remain intact. Use `scripts/windows/Verify-ClipboardCandidate.ps1` with the expected **OddSnap.exe** SHA256 from the candidate manifest to verify the actual running executable and product version; the installer hash is different. The script is read-only and will refuse a different computer. If local script policy disallows it, IT can verify the same process path, ProductVersion, and SHA256 with approved tooling.
6. Test wholly inside the CPC: capture a harmless generated sample, paste into Paint, then into the actual target application. Repeat five times, including a capture after another application copies text. Check copy-only and preview-and-copy; preview-only must leave the prior clipboard untouched until explicit Copy. If automatic uploads are already configured, verify their completion does not replace the image. Do not upload test images to new services. Do not use a CPC-to-Mac paste as the acceptance test: redirection is intentionally blocked.
7. Report the running path, product version, hash, local paste result, and settings/history checks. Installation is not verified until those checks are complete.

## Rollback

Exit the candidate normally. Restore the prior approved version using its retained installer, or restore the complete prior portable root for a portable installation. Preserve the current data separately before restoring the dated settings/history backup; this avoids losing captures made after the upgrade. Verify the restored executable version and the previous settings. If the installer does not support a downgrade or the existing installation layout is unclear, use the approved IT path instead of deleting folders or registry entries manually.

## Remaining acceptance work

Anthony has reported local clipboard testing with 0.9.2-clipboard.1; acceptance of the newer 0.9.2-clipboard.2 OCR follow-up remains outstanding. Runner clipboard tests are useful Windows API evidence but cannot prove that a corporate target application accepts the image or that the CPC's local policy permits the operation. PR 13 is merged; that does not establish acceptance of the newer candidate on the CPC.
