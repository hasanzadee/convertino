#!/usr/bin/env bash
# What Linux needs around the app: the package scripts and their files, how each kind of copy says it is updated,
# PDF pages without poppler, second starts. The files are checked on every system, the rest only on Linux.
#   tools/linux-smoke.sh <path to the convertino executable>
# Needs python3. Packages are built and opened (not installed) when dpkg-deb, patchelf and mksquashfs are there.
set -euo pipefail
export CONVERTINO_LANG=en CI=true
unset CONVERTINO_OCR_LANGS || true
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
P="$ROOT/packaging/linux"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
export CONVERTINO_APPDATA="$W/appdata"; mkdir -p "$CONVERTINO_APPDATA" "$W/w"
fail() { echo "FAIL: $*"; exit 1; }
ok() { echo "ok   $*"; }
skip() { echo "skip $*"; }
if command -v cygpath > /dev/null; then CONVERTINO_APPDATA="$(cygpath -w "$CONVERTINO_APPDATA")"; ROOT_PY="$(cygpath -w "$ROOT")"; else ROOT_PY="$ROOT"; fi
PY="$(command -v python3 || command -v python)"
cd "$W/w"

for s in common.sh make-deb.sh make-appimage.sh make-flatpak.sh install.sh; do tr -d '\r' < "$P/$s" > s.sh; bash -n s.sh || fail "$s"; done
for s in AppRun flatpak/share.sh; do tr -d '\r' < "$P/$s" > s.sh; sh -n s.sh || fail "$s"; done
ok "package scripts parse"
for s in make-deb.sh make-appimage.sh; do
  if bash "$P/$s" "$W/none" "$W/out" x64 > out.log 2>&1; then fail "$s took a folder without the app"; fi
  grep -q "no published Convertino" out.log || { cat out.log; fail "$s: wrong refusal"; }
  mkdir -p wrong; printf 'MZ not an ELF file at all, not at all' > wrong/convertino; : > wrong/convertino.dll
  if bash "$P/$s" wrong "$W/out" x64 > out.log 2>&1; then fail "$s took a program of another system"; fi
  grep -q "is built for" out.log || { cat out.log; fail "$s: wrong refusal"; }
done
ok "packages refuse a missing or wrong program"

"$PY" - "$ROOT_PY" <<'E'
import ast, configparser, json, pathlib, re, sys, xml.etree.ElementTree as X
root = pathlib.Path(sys.argv[1]); linux = root / 'packaging' / 'linux'; ID = 'io.github.hasanzadee.Convertino'
def need(yes, what):
    if not yes: sys.exit('FAIL: ' + what)
    print('ok   ' + what)
meta = X.parse(linux / f'{ID}.metainfo.xml').getroot()
need(meta.findtext('id') == ID and meta.findtext('launchable') == 'convertino.desktop', 'AppStream names the app and its menu entry')
for f in (linux / 'convertino.desktop', *(linux / 'actions').glob('*.desktop'), linux / 'actions' / 'convertino.nemo_action'):
    c = configparser.RawConfigParser(strict=True, delimiters=('=',)); c.optionxform = str
    c.read_string(f.read_text(encoding='utf-8'))
    runs = [c[s]['Exec'] for s in c.sections() if 'Exec' in c[s]]
    need(runs and all(r.split()[0].endswith('convertino') and '%f' in r.lower() for r in runs), f'{f.name} hands over the files')
ast.parse((linux / 'actions' / 'convertino-nautilus.py').read_text(encoding='utf-8'))
have = {s['dest-filename'] for s in json.loads((linux / 'flatpak' / 'nuget-sources.json').read_text())}
want = {f'{n}.{v}.nupkg'.lower() for p in ('Core/Convertino.Core', 'Linux/Convertino.Linux')
        for n, v in re.findall(r'PackageReference Include="([^"]+)" Version="([^"]+)"', (root / 'src' / f'Convertino.{p}.csproj').read_text(encoding='utf-8'))}
need(want <= have, 'the Flatpak has every package offline' + (f' (missing {sorted(want - have)}: run packaging/linux/flatpak/nuget-sources.py)' if want - have else ''))
yml = (linux / 'flatpak' / f'{ID}.yml').read_text(encoding='utf-8')
need('--filesystem=host' not in yml and '--filesystem=home' not in yml and '=org.freedesktop.Flatpak' not in yml, 'the Flatpak asks for neither the whole disk nor the host\'s programs')
E

"$BIN" update --help | tr -d '\r' > out.log; grep -q "^usage: convertino update" out.log || fail "update --help"
if [ "$(uname -s)" != Linux ]; then
  # Git for Windows and macOS get here
  [ "$(grep -c . out.log)" = 1 ] || fail "no packages here, but update speaks of one"
  ok "update speaks of no package here"
  skip "packages, PDF without poppler (Linux only)"
  echo "all good"; exit 0
fi

# PDF pages with nothing of poppler in reach
"$PY" - <<'E'
def pdf(name, n):
    o = [b'<</Type/Catalog/Pages 2 0 R>>', b'<</Type/Pages/Count %d/Kids[%s]>>' % (n, b' '.join(b'%d 0 R' % (4 + 2 * i) for i in range(n))), b'<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>']
    for i in range(n):
        s = b'1 0 0 rg 0 0 300 200 re f 0 g BT /F 40 Tf 60 300 Td (Page %d) Tj ET' % (i + 1)
        o += [b'<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 400]/Contents %d 0 R/Resources<</Font<</F 3 0 R>>>>>>' % (5 + 2 * i), b'<</Length %d>>stream\n%s\nendstream' % (len(s), s)]
    b, at = b'%PDF-1.4\n', []
    for i, x in enumerate(o):
        at.append(len(b)); b += b'%d 0 obj\n%s\nendobj\n' % (i + 1, x)
    x = len(b)
    b += b'xref\n0 %d\n0000000000 65535 f \n' % (len(o) + 1) + b''.join(b'%010d 00000 n \n' % a for a in at) + b'trailer<</Size %d/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF\n' % (len(o) + 1, x)
    open(name, 'wb').write(b)
pdf('one.pdf', 1); pdf('three.pdf', 3)
open('cut.pdf', 'wb').write(open('three.pdf', 'rb').read()[:180])
open('junk.pdf', 'wb').write(b'%PDF-1.7\n' + bytes(range(256)) * 40)
open('empty.pdf', 'wb').close()
E
mkdir -p "$W/bin"
for t in fc-match ffmpeg ffprobe tesseract dirname readlink sed env sh bash; do p="$(command -v $t || true)"; [ -z "$p" ] || ln -sf "$p" "$W/bin/$t"; done
bare() { PATH="$W/bin" "$BIN" "$@"; }
bare convert one.pdf --to png > out.log 2>&1 || { cat out.log; fail "a page without poppler"; }
"$PY" -c "import struct; b = open('one.png', 'rb').read(); w, h = struct.unpack('>II', b[16:24]); assert b[:4] == b'\x89PNG' and abs(w * 4 - h * 3) < 5 and w >= 300, (w, h)" || fail "one.png has the wrong shape"
ok "a PDF page as a picture without poppler"
bare convert three.pdf --to jpg > out.log 2>&1 || { cat out.log; fail "three pages"; }
[ "$(find . -name '*.jpg' | wc -l)" = 3 ] || { cat out.log; find .; fail "three pages should make three pictures"; }
ok "three pages, three pictures"
for f in cut junk empty; do
  if bare convert $f.pdf --to png > out.log 2>&1; then
    [ $f = cut ] || fail "$f.pdf should have been refused" # PDFium mends what it can
  elif grep -q 'Unhandled\|^   at ' out.log; then cat out.log; fail "$f.pdf: a crash instead of a sentence"; fi
done
ok "damaged PDFs end in a sentence"

# every kind of copy says how it gets a new version
OWN="$(dirname "$(readlink -f "$BIN")")"
if [ ! -f "$OWN/convertino.dll" ] || [ ! -d "$OWN/runtimes" ]; then skip "packages: $BIN isn't a published folder"
elif ! command -v patchelf > /dev/null || ! command -v dpkg-deb > /dev/null; then skip ".deb (needs dpkg-deb and patchelf)"
else
  case "$(uname -m)" in aarch64|arm64) A=arm64;; *) A=x64;; esac
  bash "$P/make-deb.sh" "$OWN" "$W/out" $A > out.log 2>&1 || { cat out.log; fail "make-deb.sh"; }
  D="$(ls "$W"/out/*.deb)"; dpkg-deb -x "$D" "$W/deb"
  [ "$(dpkg-deb -f "$D" Package)" = convertino ] || fail "deb name"
  [ -z "$(dpkg-deb --ctrl-tarfile "$D" | tar t | grep -E 'inst$|rm$' || true)" ] || fail "the deb has scripts that run as root"
  "$W/deb/usr/bin/convertino" --version | grep -q Convertino || fail "the program in the deb doesn't run"
  "$W/deb/usr/bin/convertino" update --help > out.log; grep -q '\.deb package' out.log || fail "the deb's copy doesn't say how it is updated"
  ok "$(basename "$D"): runs, and is updated as a package"
  rm -rf "$W/deb" "$W/out"
  if command -v mksquashfs > /dev/null && [ -n "${RUNTIME:-}" ]; then # no downloads in a smoke: RUNTIME=<the pinned runtime file>
    bash "$P/make-appimage.sh" "$OWN" "$W/out" $A > out.log 2>&1 || { cat out.log; fail "make-appimage.sh"; }
    I="$(ls "$W"/out/*.AppImage)"
    APPIMAGE_EXTRACT_AND_RUN=1 "$I" update --help > out.log; grep -q AppImage out.log || fail "the AppImage's copy doesn't say how it is updated"
    ok "$(basename "$I"): runs without FUSE"
  else skip "AppImage (needs mksquashfs and RUNTIME=<runtime file>)"; fi
fi
echo "all good"
