#!/usr/bin/env bash
# An AppImage of an already published Convertino: one file, nothing to install.
#   packaging/linux/make-appimage.sh out/app out [x64|arm64]
# Needs mksquashfs (squashfs-tools), patchelf and curl. The small program in front (AppImage's own static runtime, which mounts
# the rest) is downloaded once, pinned by its SHA-256; RUNTIME=<file> takes one from disk instead.
# It runs from glibc 2.29 on (Debian 11, Ubuntu 20.04); speech to text needs glibc 2.34 (Debian 12, Ubuntu 22.04).
. "$(dirname "$0")/common.sh"
command -v mksquashfs >/dev/null || { echo "needs mksquashfs (squashfs-tools)" >&2; exit 1; }
RUNTIME_TAG=20251108
case "$ARCH" in
  x64)   M=x86_64;  SUM=2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d ;;
  arm64) M=aarch64; SUM=00cbdfcf917cc6c0ff6d3347d59e0ca1f7f45a6df1a428a0d6d8a78664d87444 ;;
esac
R="$T/AppDir"
stage "$R"
sed 's/\r$//' "$HERE/AppRun" > "$R/AppRun"
chmod 755 "$R/AppRun"
cp "$R/usr/share/applications/convertino.desktop" "$R/convertino.desktop"
printf 'X-AppImage-Version=%s\n' "$VERSION" >> "$R/convertino.desktop"
cp "$R/usr/share/icons/hicolor/256x256/apps/convertino.png" "$R/convertino.png"
ln -s convertino.png "$R/.DirIcon"
# the name AppImage's tools look the AppStream file up by
ln -s "$ID.metainfo.xml" "$R/usr/share/metainfo/convertino.appdata.xml"
mkdir -p "$R/usr/share/doc/convertino"
sed 's/\r$//' "$ROOT/LICENSE" > "$R/usr/share/doc/convertino/LICENSE"
notices appimage.md > "$R/usr/share/doc/convertino/THIRD-PARTY-NOTICES.md"
sed 's/\r$//' "$HERE/notices/AppImage-runtime.txt" > "$R/usr/share/doc/convertino/AppImage-runtime.txt"

if [ -n "${RUNTIME:-}" ]; then cp "$RUNTIME" "$T/runtime"
else curl -fsSL --retry 3 -o "$T/runtime" "https://github.com/AppImage/type2-runtime/releases/download/$RUNTIME_TAG/runtime-$M"; fi
echo "$SUM  $T/runtime" | sha256sum -c --quiet || { echo "the AppImage runtime isn't the pinned one" >&2; exit 1; }

# SOURCE_DATE_EPOCH (exported) gives every file and the image one date
mksquashfs "$R" "$T/fs" -root-owned -noappend -comp zstd -Xcompression-level 19 -b 512K -no-xattrs -quiet -no-progress
F="$OUT/Convertino-$VERSION-$M.AppImage"
cat "$T/runtime" "$T/fs" > "$F"
chmod 755 "$F"
echo "$F ($(du -h "$F" | cut -f1))"
