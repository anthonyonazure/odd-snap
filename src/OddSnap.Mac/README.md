# OddSnap for Mac

A menu bar version of OddSnap for macOS 14 or later, on Apple silicon and Intel Macs. It is
written in C# with [Avalonia](https://avaloniaui.net/) and shares the Windows app's file
naming, save folders, history database and upload code. Like the rest of OddSnap it is free
software under GPL-3.0-or-later.

## What it does

- **Menu bar icon** in one of three styles, chosen in Settings, General, Menu style, and switched at
  once: **Panel** (the default: a rounded panel with big buttons for Area, Window, Full Screen,
  Scrolling, Record and the capture delay, with the tools below), **Menu** (the standard menu with
  symbols, Capture and Tools sections, and shortcuts on the right) or **Icon bar** (a slim row of
  icons, with each one's name shown under the pointer). All three offer the same things: every
  capture and tool, the capture delay (off, 3, 5 or 10 seconds), History, the captures folder,
  Settings, Check for updates, About and Quit. The capture card follows the same style. There is
  no Dock icon.
- **OddSnap's own overlay**: the screen freezes, then you drag an area or press Space and click a
  window. A dragged area captures the moment you let go of the mouse, every time. To check or
  move the box first, turn on "Press Enter to confirm a selection" (Settings, Capture): the box
  then waits for Return or a click on it. Esc cancels.
- **Global shortcuts**, changeable in Settings:

  | Action | Default |
  | --- | --- |
  | Capture Area | Control Option 4 |
  | Capture Window | Control Option 5 |
  | Capture Full Screen | Control Option 3 |
  | Capture menu | Control Option 2 |

  **Capture menu** opens the menu bar look (Panel, Menu or Icon bar, as set) at the pointer, with
  every kind of capture and every tool, for those who would rather remember one shortcut.
  The other tools start without a shortcut, as most do on Windows; give them one in Settings.
  The defaults mirror the Mac's own Command Shift 3, 4 and 5, which OddSnap leaves alone. They also
  stay clear of Control Shift 1 to 4 and Control Command S, which other screenshot tools on the
  same Mac may already use. Every shortcut must include Control or Command, so it can never
  swallow a typed character.
- **After each capture**: the image is saved (by default to `~/Pictures/OddSnap`, in monthly
  folders, named by the same template as on Windows), recorded in history, copied to the
  clipboard as PNG, and a card appears just under the capture (or in the corner, in Settings)
  with what can be done next: Copy, Save As, Markup, Show in Finder, Copy Text, Translate Text,
  Scan QR Code, Pin to Screen, Sticker, Upscale, Visual Search (Google Lens), Ask AI, Share (the
  Mac's own Share menu), Open In (any app that opens images), Copy as File, Capture Again, Record
  This Area, Move to Trash, and Upload when a destination is set. Click the picture to mark it up,
  or drag it into Finder, Mail, a chat or a document to drop the file there. Settings, Capture, On
  the card hides the ones you don't use. A pinned capture floats above other windows; drag it to move it,
  and Esc or a double-click closes it.
- **Markup editor**: arrow, box, pen, highlighter and redact (a solid box), six colours, three
  line weights, undo and redo. Done writes the marks into the capture and copies it.
- **History** of past captures with thumbnails: copy, edit, show in Finder, copy an upload
  link, or move a capture to the Trash. It uses the same SQLite format as the Windows app.
- **Uploads** to the same destinations as Windows (Imgur, ImgBB, Catbox, S3, SFTP, WebDAV,
  GitHub, a custom HTTP endpoint and more). The link is copied after each upload. Passwords,
  tokens and API keys are kept in the macOS Keychain, never in the settings file. OneDrive signs
  in instead of taking a pasted token: **Sign In** in Settings, Uploads opens Microsoft's page in
  the browser for a personal Microsoft account, and OddSnap stays signed in (the renewable
  sign-in is kept in the Keychain). Each upload gets a link anyone with it can open.
- **Cloud destinations**: any number of named connections to OneDrive, SharePoint, Google Drive,
  Dropbox, Azure Blob, Amazon S3 and compatible services, Google Cloud Storage, WebDAV, SFTP or a
  synced folder such as iCloud Drive, offered by the card's Upload button and optionally sent every
  capture. See `docs/cloud-destinations.md`.
- **Text recognition (OCR)** with Apple's Vision, on the Mac: the text is copied and shown in a
  window where it can be translated with Apple's on-device translation (macOS 26 and later, with
  the language packs from System Settings, General, Language & Region, Translation Languages).
- **QR and barcode scanning**, **colour picker** (with a magnifier) and **ruler**, kept in history.
- **Stickers** (the subject cut out on the Mac, with optional outline and shadow) and **upscaling**
  (Apple's on-device super resolution on macOS 26 and later, high-quality resampling otherwise).
- **Scrolling capture**: click the window, or the part of it that scrolls (it is outlined as the
  pointer moves over it), or drag an area, and OddSnap scrolls it and joins the frames into one
  tall image. Pages that scroll only in the middle (a feed such as X, with menus and side columns
  that stay put) join on the moving part, with the still sides kept once at the top, and playing
  videos do not stop the join. If nothing lines up, OddSnap says so and saves nothing. It needs
  the Accessibility switch for OddSnap.
- **Screen recording** of an area, a window or a whole screen to MP4 (with system audio and the
  microphone as options) or GIF.
- **AI redirects** from the capture card's More menu: ChatGPT, Claude, Gemini or Google Lens, as
  on Windows.
- **Open at login**, **updates** from this fork's Mac releases, and **interface translations**
  from the Windows app's language files.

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
OddSnap.app/Contents/MacOS/OddSnap --tool ocr|scan|picker|ruler|sticker|upscale|scroll|record [--script rect:x,y,w,h]
OddSnap.app/Contents/MacOS/OddSnap --self-test keychain|probe
OddSnap.app/Contents/MacOS/OddSnap --menu                     # open the menu bar look
OddSnap.app/Contents/MacOS/OddSnap --card picture.png --more  # the card, with its More menu open
```

OddSnap leaves its own windows out of its captures. To photograph them (its menus and cards),
start it with `open --env ODDSNAP_CAPTURE_SELF=1 OddSnap.app` and they are included.

Logs are in `~/Library/Logs/OddSnap`, settings in `~/Library/Application Support/OddSnap`.

## How it is put together

- `Native/` is a small Swift helper (built into `Contents/MacOS/oddsnap-native`) for the parts that
  need Apple frameworks: ScreenCaptureKit capture and the overlay, Vision, Translation, video and
  scrolling. OddSnap starts it for one job at a time and reads one JSON answer. One copy runs for as
  long as OddSnap does and owns the menu bar icon (`menubar`): OddSnap sends it the state as a JSON
  line and it sends each choice back. If it cannot run, OddSnap shows a plain menu instead.
- `Capture/` runs captures through an `ICaptureEngine` (the helper, or macOS's `screencapture` as
  a fallback), then the capture pipeline.
- `Platform/` holds the small macOS bridges, each made through the system frameworks
  directly: Carbon hotkeys (no Accessibility permission needed), the pasteboard, the Keychain,
  the Screen Recording check and Finder actions.
- `Services/` holds settings, history, paths and image helpers. Shared Windows source files
  are linked in from `src/OddSnap` (see the project file), and `Shared/WindowsShims.cs` stands
  in for the three Windows classes those files reach for.
- `UI/` holds the windows; `Editing/` holds the markup editor's drawing model.

## Not ported yet

From the Windows app: freeform and centre capture; the overlay's drawing tools (text, step
numbers, emoji, blur and pixelate, curved arrows, circles, lines, magnifier, eraser, cut out);
webcam in recordings; WebM and MKV recordings (they need ffmpeg); screenshot styling (shadow,
border); history search and image indexing; sound packs; Google Translate as a second translation
engine; and Mac-only interface text in other languages (about a third of the Mac interface is
translated from the Windows files today).
