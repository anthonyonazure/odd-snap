#!/usr/bin/env bash
# Builds OddSnap.app for macOS and, optionally, a zip of it.
#
#   scripts/mac/build-app.sh [--arch arm64|x64] [--zip] [--output DIR]
#
# Signing: the app is signed ad hoc unless ODDSNAP_SIGN_IDENTITY names a code signing identity
# in the keychain (for example "Apple Development"). Ad hoc signatures change with every build,
# so macOS asks for Screen Recording again after each rebuild; a real identity keeps the grant.
#
# OddSnap is free software under GPL-3.0-or-later.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PROJECT="$ROOT/src/OddSnap.Mac/OddSnap.Mac.csproj"
PACKAGING="$ROOT/src/OddSnap.Mac/Packaging"

ARCH="$(uname -m)"
[[ "$ARCH" == "x86_64" ]] && ARCH="x64"
MAKE_ZIP=0
OUTPUT="$ROOT/artifacts/mac"

while [[ $# -gt 0 ]]; do
    case "$1" in
        --arch) ARCH="$2"; shift 2 ;;
        --zip) MAKE_ZIP=1; shift ;;
        --output) OUTPUT="$2"; shift 2 ;;
        -h|--help) sed -n '2,12p' "$0"; exit 0 ;;
        *) echo "error: unknown option $1" >&2; exit 2 ;;
    esac
done

case "$ARCH" in
    arm64|x64) ;;
    *) echo "error: --arch must be arm64 or x64" >&2; exit 2 ;;
esac

DOTNET="${DOTNET:-dotnet}"
if ! command -v "$DOTNET" >/dev/null 2>&1 && [[ -x "$HOME/.dotnet/dotnet" ]]; then
    DOTNET="$HOME/.dotnet/dotnet"
fi

VERSION="${ODDSNAP_VERSION:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$PROJECT" | head -n 1)}"
BUILD="$(git -C "$ROOT" rev-list --count HEAD 2>/dev/null || echo 1)"
RID="osx-$ARCH"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/oddsnap-build.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

echo "Building OddSnap $VERSION (build $BUILD) for $RID"
"$DOTNET" publish "$PROJECT" -c Release -r "$RID" --self-contained true \
    -p:UseAppHost=true -p:Version="$VERSION" -o "$WORK/publish" -nologo -v quiet

APP="$WORK/OddSnap.app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$WORK/publish/." "$APP/Contents/MacOS/"

# The native helper (ScreenCaptureKit, Vision, Translation, recording) is Swift, built for the
# same chip as the app. It needs the Xcode command line tools.
SWIFT_ARCH="arm64"
[[ "$ARCH" == "x64" ]] && SWIFT_ARCH="x86_64"
echo "Building the native helper for $SWIFT_ARCH"
xcrun swiftc -O -parse-as-library -swift-version 5 -target "$SWIFT_ARCH-apple-macos14.0" \
    -o "$APP/Contents/MacOS/oddsnap-native" "$ROOT"/src/OddSnap.Mac/Native/*.swift
sed -e "s/@VERSION@/$VERSION/" -e "s/@BUILD@/$BUILD/" "$PACKAGING/Info.plist" > "$APP/Contents/Info.plist"
plutil -lint "$APP/Contents/Info.plist" >/dev/null

# App icon: every size macOS asks for, from the 1024 px master.
ICONSET="$WORK/OddSnap.iconset"
mkdir -p "$ICONSET"
for size in 16 32 128 256 512; do
    sips -z "$size" "$size" "$PACKAGING/AppIcon.png" --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
    double=$((size * 2))
    sips -z "$double" "$double" "$PACKAGING/AppIcon.png" --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/OddSnap.icns"

# The menu bar glyph, for the native helper that draws the menu bar icon.
cp "$ROOT/src/OddSnap.Mac/Assets/menubar-template.png" "$APP/Contents/Resources/menubar-template.png"

# Licence travels with the app.
cp "$ROOT/LICENSE" "$APP/Contents/Resources/LICENSE"

IDENTITY="${ODDSNAP_SIGN_IDENTITY:--}"
if [[ "$IDENTITY" != "-" ]]; then
    MATCH="$(security find-identity -v -p codesigning | grep -F "$IDENTITY" | head -n 1 || true)"
    if [[ -z "$MATCH" ]]; then
        echo "error: no code signing identity matching \"$IDENTITY\" in the keychain." >&2
        exit 1
    fi
    IDENTITY="$(awk '{print $2}' <<<"$MATCH")"
    echo "Signing with: $(sed -E 's/^ *[0-9]+\) [0-9A-F]+ //' <<<"$MATCH")"
else
    echo "Signing ad hoc (set ODDSNAP_SIGN_IDENTITY to keep permissions across rebuilds)"
fi

# Sign inside out: every file beside the launcher (.NET keeps its libraries there, and macOS
# treats everything in Contents/MacOS as code), then the bundle. This is the order Avalonia's
# macOS deployment guide uses.
while IFS= read -r -d '' file; do
    [[ "$file" == "$APP/Contents/MacOS/OddSnap" ]] && continue
    codesign --force --sign "$IDENTITY" --timestamp=none "$file" 2>/dev/null
done < <(find "$APP/Contents/MacOS" -type f -print0)
codesign --force --sign "$IDENTITY" --timestamp=none "$APP"
codesign --verify --deep --strict "$APP"
echo "Designated requirement: $(codesign -d -r- "$APP" 2>&1 | sed -n 's/^#* *designated => //p')"

mkdir -p "$OUTPUT"
rm -rf "$OUTPUT/OddSnap.app"
ditto "$APP" "$OUTPUT/OddSnap.app"
echo "Built $OUTPUT/OddSnap.app"

if [[ "$MAKE_ZIP" == 1 ]]; then
    ZIP="$OUTPUT/OddSnap-$VERSION-macos-$ARCH.zip"
    rm -f "$ZIP"
    ditto -c -k --keepParent "$OUTPUT/OddSnap.app" "$ZIP"
    echo "Zipped $ZIP"
fi
