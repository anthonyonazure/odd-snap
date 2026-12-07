# OddSnap for Mac

A menu bar version of OddSnap for macOS 13 or later, on Apple silicon and Intel Macs. It is
written in C# with [Avalonia](https://avaloniaui.net/) and shares the Windows app's file
naming, save folders, history database and upload code. Like the rest of OddSnap it is free
software under GPL-3.0-or-later.

## What it does

- **Menu bar icon** with Capture Area, Capture Window, Capture Full Screen, a Delay submenu
  (off, 3, 5 or 10 seconds), History, Open Captures Folder, Settings and About. There is no
  Dock icon.
- **Global shortcuts**, changeable in Settings:

  | Action | Default |
  | --- | --- |
  | Capture Area | Control Option 4 |
  | Capture Window | Control Option 5 |
  | Capture Full Screen | Control Option 3 |

  They mirror the Mac's own Command Shift 3, 4 and 5, which OddSnap leaves alone. They also
  stay clear of Control Shift 1 to 4 and Control Command S, which other screenshot tools on the
  same Mac may already use. Every shortcut must include Control or Command, so it can never
  swallow a typed character.
- **After each capture**: the image is saved (by default to `~/Pictures/OddSnap`, in monthly
  folders, named by the same template as on Windows), recorded in history, copied to the
  clipboard as PNG, and a card appears in the corner with Copy, Edit, Save As and Show in Finder.
- **Markup editor**: arrow, box, pen, highlighter and redact (a solid box), six colours, three
  line weights, undo and redo. Done writes the marks into the capture and copies it.
- **History** of past captures with thumbnails: copy, edit, show in Finder, copy an upload
  link, or move a capture to the Trash. It uses the same SQLite format as the Windows app.
- **Uploads** to the same destinations as Windows (Imgur, ImgBB, Catbox, S3, SFTP, WebDAV,
  GitHub, a custom HTTP endpoint and more). The link is copied after each upload. Passwords,
  tokens and API keys are kept in the macOS Keychain, never in the settings file.

## Install

1. Download `OddSnap-<version>-macos-arm64.zip` (Apple silicon) or `-x64.zip` (Intel) from the
   build artifacts, and double-click it to unzip.
2. Drag **OddSnap** into **Applications**.
3. The first time, macOS may say it cannot check the app for malicious software, because
   these builds are signed ad hoc rather than by an Apple developer account. Open **System
   Settings, Privacy & Security**, scroll down and click **Open Anyway** next to OddSnap. In
   Terminal, `xattr -dr com.apple.quarantine /Applications/OddSnap.app` does the same.
4. Open OddSnap. Its icon appears in the menu bar.
5. Take a capture. macOS asks for **Screen & System Audio Recording** permission. Turn OddSnap
   on in System Settings (it asks for your password), then choose **Reopen OddSnap** in
   OddSnap's window. macOS also asks from time to time whether OddSnap may keep capturing the
   screen directly; choose **Allow**.

## Build from source

You need the .NET 9 SDK and the Xcode command line tools.

```sh
dotnet test src/OddSnap.Mac.Tests/OddSnap.Mac.Tests.csproj
scripts/mac/build-app.sh --zip            # artifacts/mac/OddSnap.app and a zip
scripts/mac/build-app.sh --arch x64 --zip  # an Intel build
```

`build-app.sh` signs the app ad hoc. An ad hoc signature changes with every build, so macOS
asks for Screen Recording again after each rebuild, and asks before a rebuilt copy may read
its Keychain items. To keep both across rebuilds, sign with a stable identity from your
keychain:

```sh
ODDSNAP_SIGN_IDENTITY="Apple Development" scripts/mac/build-app.sh
```

## For testing without the menu bar

Each window and capture can be opened from the command line. A second launch hands its
request to the running copy:

```sh
OddSnap.app/Contents/MacOS/OddSnap --capture area|window|fullscreen [--delay 5]
OddSnap.app/Contents/MacOS/OddSnap --settings | --history | --about
OddSnap.app/Contents/MacOS/OddSnap --edit picture.png | --card picture.png
OddSnap.app/Contents/MacOS/OddSnap --self-test keychain
```

Logs are in `~/Library/Logs/OddSnap`, settings in `~/Library/Application Support/OddSnap`.

## How it is put together

- `Capture/` takes screenshots through macOS's own `screencapture` tool (which uses
  ScreenCaptureKit) behind an `ICaptureEngine` interface, then runs the capture pipeline.
- `Platform/` holds the small macOS bridges, each made through the system frameworks
  directly: Carbon hotkeys (no Accessibility permission needed), the pasteboard, the Keychain,
  the Screen Recording check and Finder actions.
- `Services/` holds settings, history, paths and image helpers. Shared Windows source files
  are linked in from `src/OddSnap` (see the project file), and `Shared/WindowsShims.cs` stands
  in for the three Windows classes those files reach for.
- `UI/` holds the windows; `Editing/` holds the markup editor's drawing model.

## Not ported yet

OCR, scrolling capture, screen recording (GIF and video), the colour picker and ruler,
stickers and upscaling, AI redirects, translation, the in-app updater, launch at login,
OddSnap's own selection overlay (the Mac uses macOS's selection for now), and localisation.
