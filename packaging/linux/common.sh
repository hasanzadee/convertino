# Shared by make-deb.sh and make-appimage.sh: checks the arguments and lays out the files both packages have. Sourced, not run.
#   <published folder> <output folder> [x64|arm64]
set -euo pipefail
export LC_ALL=C
umask 022
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
ID=io.github.hasanzadee.Convertino
APP="${1:?usage: $(basename "$0") <published folder> <output folder> [x64|arm64]}"
OUT="${2:?output folder}"
ARCH="${3:-x64}"
case "$ARCH" in x64|arm64) ;; *) echo "x64 or arm64, not $ARCH" >&2; exit 2;; esac
[ -f "$APP/convertino" ] && [ -f "$APP/convertino.dll" ] || { echo "no published Convertino in $APP (dotnet publish src/Convertino.Linux -c Release -r linux-$ARCH --self-contained -o $APP)" >&2; exit 1; }
# the machine of an ELF file, bytes 18-19: a package for the wrong one would install and never start
case "$(od -An -tx1 -j18 -N2 "$APP/convertino" | tr -d ' \n')" in 3e00) IS=x64;; b700) IS=arm64;; *) IS=unknown;; esac
[ "$IS" = "$ARCH" ] || { echo "$APP is built for $IS, not $ARCH" >&2; exit 1; }
VERSION="${VERSION:-$(sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' "$ROOT/src/Directory.Build.props")}"
EPOCH="${SOURCE_DATE_EPOCH:-$(git -C "$ROOT" log -1 --format=%ct 2>/dev/null || date +%s)}"
export SOURCE_DATE_EPOCH="$EPOCH"
mkdir -p "$OUT"; OUT="$(cd "$OUT" && pwd)"
# never on a mounted Windows disk: there every file is executable and belongs to one user
T="$(mktemp -d "${TMPDIR:-/tmp}/convertino-package.XXXXXX")"
trap 'rm -rf "$T"' EXIT

# the shared list of what Convertino is built from, and what only these packages bring: notices [appimage.md]
notices() { cat "$ROOT/THIRD-PARTY-NOTICES.md" "$HERE/notices/linux.md" ${1:+"$HERE/notices/$1"} | sed 's/\r$//'; }

# stage <root>: usr/lib/convertino, desktop entries, icons, AppStream
stage() {
  local r="$1" s
  mkdir -p "$r/usr/lib" "$r/usr/bin" "$r/usr/share/applications" "$r/usr/share/metainfo"
  cp -r "$APP" "$r/usr/lib/convertino"
  # debug symbols and the tracing provider (needs a library most systems lack) are of no use here
  find "$r/usr/lib/convertino" \( -name '*.pdb' -o -name 'libcoreclrtraceptprovider.so' -o -name '*.dll.config' \) -delete
  find "$r/usr/lib/convertino" -type d -exec chmod 755 {} +
  find "$r/usr/lib/convertino" -type f -exec chmod 644 {} +
  chmod 755 "$r/usr/lib/convertino/convertino"
  [ -f "$r/usr/lib/convertino/licenses/PDFium.txt" ] || { echo "no licenses/PDFium.txt in $APP: publish it again" >&2; return 1; }
  [ ! -f "$r/usr/lib/convertino/createdump" ] || chmod 755 "$r/usr/lib/convertino/createdump"
  # whisper.cpp's libraries look for each other in the folder they were built in, on somebody's machine; here they are neighbours
  command -v patchelf >/dev/null || { echo "needs patchelf" >&2; return 1; }
  for s in "$r"/usr/lib/convertino/runtimes/*/*.so; do patchelf --set-rpath '$ORIGIN' "$s"; done
  ln -s ../lib/convertino/convertino "$r/usr/bin/convertino"
  sed 's/\r$//' "$HERE/convertino.desktop" > "$r/usr/share/applications/convertino.desktop"
  for s in 64 128 256 512; do
    mkdir -p "$r/usr/share/icons/hicolor/${s}x$s/apps"
    cp "$HERE/icons/convertino-$s.png" "$r/usr/share/icons/hicolor/${s}x$s/apps/convertino.png"
    chmod 644 "$r/usr/share/icons/hicolor/${s}x$s/apps/convertino.png"
  done
  sed "s/\r\$//; s/@VERSION@/$VERSION/g; s/@DATE@/$(date -u -d "@$EPOCH" +%F)/" "$HERE/$ID.metainfo.xml" > "$r/usr/share/metainfo/$ID.metainfo.xml"
}
