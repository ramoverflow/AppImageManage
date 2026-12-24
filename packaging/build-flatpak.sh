#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP_ID="io.github.ramoverflow.AppImageManage"
VERSION="0.1-beta"
ARCH="x86_64"
WORK="${TMPDIR:-/tmp}/appimagemanage-flatpak-build"
OUT_DIR="$ROOT/publish"
BUNDLE="$OUT_DIR/AppImageManage-${VERSION}-${ARCH}.flatpak"
TOOLS="${FLATPAK_TOOL_CACHE:-${XDG_CACHE_HOME:-$HOME/.cache}/appimagemanage-flatpak-tools}"
mkdir -p "$TOOLS"

SEVEN_ZIP_NAME="7z2600-linux-x64.tar.xz"
SEVEN_ZIP_URL="https://github.com/ip7z/7zip/releases/download/26.00/7z2600-linux-x64.tar.xz"
SEVEN_ZIP_SHA256="c74dc4a48492cde43f5fec10d53fb2a66f520e4a62a69d630c44cb22c477edc6"
DWARFS_NAME="dwarfs-0.15.3-Linux-x86_64.tar.xz"
DWARFS_URL="https://github.com/mhx/dwarfs/releases/download/v0.15.3/dwarfs-0.15.3-Linux-x86_64.tar.xz"
DWARFS_SHA256="2dba61946786ec563c96783f719316199eeb55a4cbde1436e1b5796f28494fa8"

fetch_tool() {
  local name="$1" url="$2" sha="$3"
  local path="$TOOLS/$name"
  if [ ! -f "$path" ]; then
    echo "Downloading $name ..."
    curl -fsSL -o "$path.part" "$url"
    mv "$path.part" "$path"
  fi
  echo "$sha  $path" | sha256sum -c -
}

echo "== Publishing NativeAOT app (embedded native libraries) =="
dotnet publish "$ROOT/src/AppImageManage.App/AppImageManage.App.csproj" \
  -c Release -r linux-x64 -o "$OUT_DIR" --nologo

fetch_tool "$SEVEN_ZIP_NAME" "$SEVEN_ZIP_URL" "$SEVEN_ZIP_SHA256"
fetch_tool "$DWARFS_NAME" "$DWARFS_URL" "$DWARFS_SHA256"

rm -rf "$WORK"
mkdir -p "$WORK/appdir/files/bin" \
         "$WORK/appdir/files/share/applications" \
         "$WORK/appdir/files/share/icons/hicolor/scalable/apps" \
         "$WORK/appdir/files/share/icons/hicolor/256x256/apps" \
         "$WORK/appdir/files/share/metainfo" \
         "$WORK/appdir/files/share/licenses/$APP_ID" \
         "$WORK/appdir/files/share/doc/$APP_ID"

# Single executable application: libSkiaSharp/libHarfBuzzSharp are embedded in the binary.
install -Dm755 "$OUT_DIR/AppImageManage" "$WORK/appdir/files/bin/AppImageManage"

# Bundled extraction helpers (no external host tools required inside the sandbox).
mkdir -p "$WORK/tools/7z" "$WORK/tools/dwarfs"
tar -xJf "$TOOLS/$SEVEN_ZIP_NAME" -C "$WORK/tools/7z"
tar -xJf "$TOOLS/$DWARFS_NAME" -C "$WORK/tools/dwarfs"
install -Dm755 "$WORK/tools/7z/7zz" "$WORK/appdir/files/bin/7zz"
DWARFS_BIN="$WORK/tools/dwarfs/dwarfs-0.15.3-Linux-x86_64/bin"
install -Dm755 "$DWARFS_BIN/dwarfsextract" "$WORK/appdir/files/bin/dwarfsextract"
install -Dm755 "$DWARFS_BIN/dwarfsck" "$WORK/appdir/files/bin/dwarfsck"

cp "$ROOT/packaging/flatpak/$APP_ID.desktop" "$WORK/appdir/files/share/applications/$APP_ID.desktop"
cp "$ROOT/src/AppImageManage.App/Assets/appimagemanage.svg" "$WORK/appdir/files/share/icons/hicolor/scalable/apps/$APP_ID.svg"
cp "$ROOT/src/AppImageManage.App/Assets/appimagemanage.png" "$WORK/appdir/files/share/icons/hicolor/256x256/apps/$APP_ID.png"
cp "$ROOT/packaging/flatpak/$APP_ID.metainfo.xml" "$WORK/appdir/files/share/metainfo/$APP_ID.metainfo.xml"
cp "$ROOT/LICENSE" "$WORK/appdir/files/share/licenses/$APP_ID/LICENSE"
cp "$WORK/tools/7z/License.txt" "$WORK/appdir/files/share/doc/$APP_ID/7zip-License.txt"

cat > "$WORK/appdir/metadata" <<META
[Application]
name=$APP_ID
runtime=org.freedesktop.Platform/x86_64/26.08
sdk=org.freedesktop.Sdk/x86_64/26.08
command=AppImageManage

[Context]
shared=ipc;network;
sockets=fallback-x11;wayland;
devices=dri;
filesystems=/tmp;host;
META

flatpak build-finish \
  --command=AppImageManage \
  --share=ipc \
  --share=network \
  --socket=wayland \
  --socket=x11 \
  --device=dri \
  --filesystem=host \
  --filesystem=/tmp \
  --talk-name=org.freedesktop.Flatpak \
  "$WORK/appdir"

rm -rf "$WORK/repo"
flatpak build-export --arch="$ARCH" --disable-sandbox "$WORK/repo" "$WORK/appdir" main
flatpak build-bundle --arch="$ARCH" "$WORK/repo" "$BUNDLE" "$APP_ID" main

echo "Built: $BUNDLE"
sha256sum "$BUNDLE"
