#!/usr/bin/env bash
# Upscale, blur faces and plates, ID photo, erase, straighten a page.
#   tools/photo-smoke.sh <path to the convertino executable>
# Nothing is downloaded: without the optional models it checks the plain ways and the refusals. To test the models too, install
# them first (convertino model install upscale|erase|faces|plates) and set PHOTO_MODELS=1. Needs python3 for the samples.
set -euo pipefail
export CONVERTINO_LANG=en
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
cd "$W"
win() { if command -v cygpath > /dev/null; then cygpath -w "$1"; else echo "$1"; fi; }
[ -z "${PHOTO_MODELS:-}" ] || [ -n "${CONVERTINO_APPDATA:-}" ] || { echo "PHOTO_MODELS needs CONVERTINO_APPDATA, the folder with the models"; exit 2; }
if [ -z "${PHOTO_MODELS:-}" ]; then mkdir appdata; CONVERTINO_APPDATA="$(win "$W/appdata")"; export CONVERTINO_APPDATA; fi
fail() { echo "FAIL: $*"; exit 1; }
size() { "$PY" -c "
import struct, sys
b = open(sys.argv[1], 'rb').read(); assert b[:8] == b'\x89PNG\r\n\x1a\n', 'not a PNG'
print('%dx%d %s' % (*struct.unpack('>II', b[16:24]), 'alpha' if b[25] in (4, 6) or b'tRNS' in b else 'opaque'))" "$1"; }

PY="$(command -v python3 || command -v python)"
"$PY" - <<'E2'
import zlib, struct
def png(n, w, h, px, alpha):   # px(x, y) -> bytes
    raw = b''.join(b'\0' + b''.join(px(x, y) for x in range(w)) for y in range(h))
    c = lambda t, d: struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d))
    open(n, 'wb').write(b'\x89PNG\r\n\x1a\n' + c(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 6 if alpha else 2, 0, 0, 0)) + c(b'IDAT', zlib.compress(raw)) + c(b'IEND', b''))
png('small.png', 60, 40, lambda x, y: bytes((x * 4, y * 6, (x // 8 + y // 8) % 2 * 255)), False)
png('clear.png', 60, 40, lambda x, y: bytes((200, 40, 40, 255 if (x - 30) ** 2 + (y - 20) ** 2 < 200 else 0)), True)
png('wide.png', 9000, 3000, lambda x, y: b'\x80\x80\x80', False)
E2

echo "== the windows' work, without the windows"
"$BIN" photo-selftest "$(win "$W/self")" | tee self.log
grep -q "all good" self.log || fail photo-selftest

echo "== petals"
"$BIN" actions small.png > actions.log
for id in scanauto '(idphoto)' '(scan)'; do
  # editors are listed only where the desktop app is there to open them
  grep -qF -- "$id" actions.log && echo "ok   $id offered" || { [ "${id:0:1}" = "(" ] && echo "skip $id (no desktop here)" || fail "$id not offered"; }
done

if grep -q upscale2 actions.log; then
  echo "== upscale"
  "$BIN" run upscale2 small.png; [ "$(size 'small (x2).png')" = "120x80 opaque" ] || fail "x2: $(size 'small (x2).png')"
  "$BIN" run upscale4 clear.png; [ "$(size 'clear (x4).png')" = "240x160 alpha" ] || fail "x4 lost alpha: $(size 'clear (x4).png')"
  if "$BIN" run upscale4 wide.png > big.log 2>&1; then fail "36000 px were made"; fi
  grep -q "megapixels" big.log || fail "no reason given for the refusal"
  [ ! -e 'wide (x4).png' ] || fail "a file was left behind"
  echo "ok   too big is refused"
fi

echo "== straighten without a window"
"$BIN" run scanauto self/page.jpg | grep -q "1 page straightened" || fail "scanauto"
"$BIN" run scanauto small.png > none.log; grep -qi "no page found\|nothing was changed" none.log || { cat none.log; fail "a picture that is no page was straightened"; }
[ ! -e 'small (straight).png' ] || fail "a picture that is no page was changed"
echo "ok   only real pages are touched"

if grep -q blurfaces actions.log; then
  echo "== blur faces"
  if [ -n "${PHOTO_MODELS:-}" ]; then
    "$BIN" run blurfaces small.png > faces.log; grep -qi "no faces\|nothing was blurred" faces.log || { cat faces.log; fail "no plain word that none were found"; }
  elif "$BIN" run blurfaces small.png > faces.log 2>&1; then cat faces.log; fail "blurred without its models"; fi
  [ ! -e 'small (blurred).png' ] || fail "an unblurred copy was made"
  echo "ok   no copy when nothing was blurred"
fi
echo "photo smoke: all good"
