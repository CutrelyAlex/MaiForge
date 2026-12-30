#!/bin/bash
# SPDX-License-Identifier: GPL-3.0-only
# Run from a clean checkout on a Mac matching the requested architecture.
set -euo pipefail
cd "$(dirname "$0")/.."
arch="${1:-$(uname -m)}"
case "$arch:$(uname -s):$(uname -m)" in
  arm64:Darwin:arm64) cpu=arm64 ;;
  x64:Darwin:x86_64|x86_64:Darwin:x86_64) arch=x64; cpu=x86_64 ;;
  *) echo "Build on a matching Mac (arm64 or x64)" >&2; exit 1 ;;
esac
version=$(dotnet msbuild src/MaiForge.Desktop -nologo -getProperty:Version)
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]
if [[ "${GITHUB_REF_TYPE:-}" == tag ]]; then test "$GITHUB_REF_NAME" = "v$version"; fi
out="$PWD/artifacts/macos"
mkdir -p "$out"
work=$(mktemp -d "${TMPDIR:-/tmp}/maiforge.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
app="$work/MaiForge.app"
bin="$app/Contents/MacOS"
resources="$app/Contents/Resources"
icons="$work/MaiForge.iconset"
mkdir -p "$resources" "$icons"
dotnet publish src/MaiForge.Desktop -c Release -r "osx-$arch" --self-contained true \
  -p:DebugSymbols=false -p:DebugType=None -p:PublishTrimmed=false -p:PublishSingleFile=true -o "$bin"
# ONNX Runtime's NuGet props also copy Windows DLLs for x64 and arm64.
# The macOS runtime is supplied separately by the selected RID.
test -s "$bin/libonnxruntime.dylib"
rm -f "$bin/onnxruntime.dll" "$bin/onnxruntime_providers_shared.dll"
mv "$bin/Assets" "$bin/Example" "$bin/AvaloniaEdit.LICENSE.txt" "$resources/"
cp LICENSE README*.md "$resources/"
for size in 16 32 128 256 512; do
  for scale in 1 2; do
    pixels=$((size * scale))
    suffix=""
    if [[ "$scale" == 2 ]]; then suffix="@2x"; fi
    sips -z "$pixels" "$pixels" src/MaiForge.Desktop/Brand/App.png \
      --out "$icons/icon_${size}x${size}${suffix}.png" >/dev/null
  done
done
iconutil -c icns "$icons" -o "$resources/MaiForge.icns"
cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleIdentifier</key><string>io.github.cutrelyalex.maiforge</string>
  <key>CFBundleName</key><string>MaiForge</string>
  <key>CFBundleDisplayName</key><string>MaiForge</string>
  <key>CFBundleExecutable</key><string>MaiForge.Desktop</string>
  <key>CFBundleIconFile</key><string>MaiForge.icns</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>LSMinimumSystemVersion</key><string>15.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSPrincipalClass</key><string>NSApplication</string>
</dict></plist>
PLIST
plutil -lint "$app/Contents/Info.plist"
# Ad-hoc only. These builds do not carry Developer ID or Apple notarization.
lipo "$bin/MaiForge.Desktop" -verify_arch "$cpu"
for f in "$bin"/*.dylib "$bin"/createdump; do
  [[ -f "$f" ]] || continue
  lipo "$f" -verify_arch "$cpu"
  if ! codesign --verify --strict "$f" 2>/dev/null; then
    codesign --timestamp=none --force --sign - "$f"
  fi
done
codesign --timestamp=none --force --sign - "$app"
codesign --verify --strict --deep "$app"
archive="$out/MaiForge-$version-macos-$arch.zip"
ditto -c -k --keepParent --norsrc "$app" "$archive"
ditto -x -k "$archive" "$work/verify"
installed="$work/verify/MaiForge.app"
codesign --verify --deep --strict "$installed"
test -s "$installed/Contents/Resources/AvaloniaEdit.LICENSE.txt"
test -f "$installed/Contents/Resources/Example/maidata.txt"
test -s "$installed/Contents/Resources/Example/无理谱/maidata.txt"
test -s "$installed/Contents/Resources/Assets/Audio/answer.wav"
test -s "$installed/Contents/Resources/Assets/Outlines/14.CiRCLE.png"
test -s "$installed/Contents/Resources/Assets/Outlines/16.Gamble.png"
test -s "$installed/Contents/Resources/Assets/Outlines/说明.txt"
test -s "$installed/Contents/Resources/Assets/Transitions/FESTiVAL.zip"
test -s "$installed/Contents/Resources/Assets/Transitions/MAGiCAL.zip"
test -s "$installed/Contents/Resources/Assets/Transitions/UPSTREAM.md"
test -s "$installed/Contents/Resources/Assets/BeatThis/beat-this-small0.onnx"
test ! -e "$installed/Contents/Resources/Assets/BeatThis/beat-this-final0.onnx"
test -s "$installed/Contents/Resources/Assets/BeatThis/LICENSE.txt"
test -s "$installed/Contents/Resources/Assets/BeatThis/OnnxRuntime.LICENSE.txt"
test -s "$installed/Contents/Resources/Assets/BeatThis/OnnxRuntime.ThirdPartyNotices.txt"
test -s "$installed/Contents/MacOS/libonnxruntime.dylib"
MAIFORGE_SETTINGS="$work/profile" "$installed/Contents/MacOS/MaiForge.Desktop" &
pid=$!
sleep 7
kill -0 "$pid"
kill -TERM "$pid"
wait "$pid" || test "$?" = 143
dotnet run --project tools/MaiForge.Smoke -- --platform
dotnet run --project tools/MaiForge.Smoke --no-build -- --rhythm small0
shasum -a 256 "$archive"
