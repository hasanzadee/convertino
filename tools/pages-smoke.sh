#!/usr/bin/env bash
# Arranging the pages of PDFs, signing them with a certificate and checking signatures, end to end.
#   tools/pages-smoke.sh <path to the convertino executable>
# Needs python3 (to build the samples and look into the results). qpdf and openssl judge the results too where they are there.
set -euo pipefail
export CONVERTINO_LANG=en CONVERTINO_CERT_PASSWORD=only-for-this-test
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
HERE="$(cd "$(dirname "$0")" && pwd)"; command -v cygpath > /dev/null && HERE="$(cygpath -m "$HERE")"
BINW="$BIN"; command -v cygpath > /dev/null && BINW="$(cygpath -m "$BIN")"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
export CONVERTINO_APPDATA="$W/appdata"; mkdir -p "$CONVERTINO_APPDATA" "$W/w"
command -v cygpath > /dev/null && CONVERTINO_APPDATA="$(cygpath -w "$CONVERTINO_APPDATA")"
cd "$W/w"
exec < /dev/null
fail() { echo "FAIL: $*"; exit 1; }
run() { "$BIN" "$@" > run.log 2>&1 || { cat run.log; fail "$*"; }; }
offers() { local a p; a=" $("$BIN" actions $1 | tr -d '()\r' | tr '\n' ' ') "; case "$a" in *' lock '*|*' pages '*) ;; *) echo "no windows here: petals of $1 skipped"; return 0;; esac; for p in $2; do case "$a" in *" $p "*) ;; *) echo "$a"; fail "$1 isn't offered $p";; esac; done; echo "ok   $1 is offered $2"; }
refused() { if "$BIN" "$@" > out.log 2>&1; then cat out.log; fail "should have been refused: $*"; fi; }
says() { grep -q -- "$1" out.log || { cat out.log; fail "should say: $1"; }; }
PY="$(command -v python3 || command -v python)"
# (PDFsharp, which puts pictures on pages, leaves the checksum off the end of its streams: the one warning that is fine)
sound() {
  [ -s "$1" ] || { ls; fail "no $1"; }
  command -v qpdf > /dev/null || return 0
  qpdf --check "$1" > qpdf.log 2>&1 && return 0
  if grep -E "WARNING|ERROR|rror:" qpdf.log | grep -qv "input stream is complete but output may still be valid"; then cat qpdf.log; fail "qpdf on $1"; fi
}
# the marks "Mark N" of the pages of a PDF, in their order, through the app itself
marks() { rm -f "${1%.*}.txt"; "$BIN" convert "$1" --to txt > text.log 2>&1 || { cat text.log >&2; fail "text of $1" >&2; }; grep -o 'Mark [A-Z]*[0-9]*' "${1%.*}.txt" | sed 's/Mark //' | tr '\n' ' ' | sed 's/ $//'; }
order() { sound "$1"; local got; got="$(marks "$1")"; [ "$got" = "$2" ] || fail "$1 has the pages '$got' instead of '$2'"; echo "ok   $1: $2"; }

"$PY" - <<'E'
import zlib
def pdf(name, mark, n, packed=False, broken=False):
    """n pages with a size inherited from the tree, a link from page 1 to the last one, bookmarks, a form field and page labels."""
    page = lambda i: 20 + 2 * i
    o = {1: f'<</Type/Catalog/Pages 2 0 R/Outlines 5 0 R/AcroForm<</Fields[9 0 R]/DA(/F 12 Tf 0 g)/DR<</Font<</F 3 0 R>>>>>>/PageLabels<</Nums[0<</S/r>>]>>>>',
         2: f'<</Type/Pages/Count {n}/MediaBox[0 0 400 500]/Rotate 0/Resources<</Font<</F 3 0 R>>>>/Kids[{" ".join(f"{page(i)} 0 R" for i in range(n))}]>>',
         3: '<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>',
         5: '<</Type/Outlines/First 6 0 R/Last 7 0 R/Count 2>>', 6: f'<</Title(First)/Parent 5 0 R/Next 7 0 R/Dest[{page(0)} 0 R/Fit]>>', 7: f'<</Title(Final)/Parent 5 0 R/Prev 6 0 R/Dest[{page(n - 1)} 0 R/Fit]>>',
         8: f'<</Type/Annot/Subtype/Link/Rect[50 50 90 70]/Dest[{page(n - 1)} 0 R/Fit]>>', 9: f'<</Type/Annot/Subtype/Widget/FT/Tx/T(name)/V(Ann)/Rect[100 100 200 120]/P {page(0)} 0 R/DA(/F 12 Tf 0 g)/F 4>>'}
    streams = {}
    for i in range(n):
        streams[page(i) + 1] = f'BT /F 24 Tf 60 400 Td (Mark {mark}{i + 1}) Tj /F 11 Tf 0 -40 Td (Enough words that nobody takes page {i + 1} for a scan and reads it with OCR.) Tj ET'.encode()
        o[page(i)] = f'<</Type/Page/Parent 2 0 R/Contents {page(i) + 1} 0 R{"/Annots[8 0 R 9 0 R]" if i == 0 else ""}>>'
    out, at = b'%PDF-1.7\n', {}
    for k, s in streams.items(): at[k] = len(out); out += f'{k} 0 obj\n<</Length {len(s)}>>stream\n'.encode() + s + b'\nendstream\nendobj\n'
    if packed:
        body, head = b'', []
        for k, v in o.items(): head.append(f'{k} {len(body)}'); body += v.encode() + b' '
        first = ' '.join(head).encode() + b' '; z = zlib.compress(first + body); s, x = 500, 501
        at[s] = len(out); out += f'{s} 0 obj\n<</Type/ObjStm/N {len(o)}/First {len(first)}/Filter/FlateDecode/Length {len(z)}>>stream\n'.encode() + z + b'\nendstream\nendobj\n'
        at[x] = len(out); inside = {k: i for i, k in enumerate(o)}
        rows = b''.join(bytes([2]) + s.to_bytes(4, 'big') + bytes([inside[k]]) if k in inside else bytes([1]) + at[k].to_bytes(4, 'big') + b'\0' if k in at else b'\0' * 6 for k in range(x + 1))
        z = zlib.compress(rows)
        out += f'{x} 0 obj\n<</Type/XRef/Size {x + 1}/W[1 4 1]/Root 1 0 R/Filter/FlateDecode/Length {len(z)}>>stream\n'.encode() + z + f'\nendstream\nendobj\nstartxref\n{at[x]}\n%%EOF\n'.encode()
    else:
        for k, v in o.items(): at[k] = len(out); out += f'{k} 0 obj\n{v}\nendobj\n'.encode()
        x = len(out)
        out += b'xref\n0 1\n0000000000 65535 f \n' + b''.join(f'{k} 1\n{at[k]:010} 00000 n \n'.encode() for k in sorted(at))
        out += f'trailer<</Size {max(at) + 1}/Root 1 0 R>>\nstartxref\n{7 if broken else x}\n%%EOF\n'.encode()
    open(name, 'wb').write(out)
pdf('a.pdf', 'A', 9); pdf('b.pdf', 'B', 3, packed=True); pdf('broken.pdf', 'C', 4, broken=True); pdf('long.pdf', 'L', 1000, packed=False)
open('junk.pdf', 'wb').write(b'%PDF-1.7\n' + bytes(range(256)) * 40)
def png(name, w, h):
    import struct
    part = lambda t, d: struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d))
    open(name, 'wb').write(b'\x89PNG\r\n\x1a\n' + part(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 2, 0, 0, 0)) + part(b'IDAT', zlib.compress(b''.join(b'\0' + b''.join(b'\x20\x30\xa0' if abs(y - h / 2 - 12 * ((x // 15) % 2 * 2 - 1)) < 5 else b'\xff\xff\xff' for x in range(w)) for y in range(h)))) + part(b'IEND', b''))
png('pic.png', 120, 60)
E
cp a.pdf before.pdf

echo "== pages"
run pdf pages a.pdf --order "3,1,5-9" --rotate "2:90" --delete 7; order 'a (pages).pdf' 'A3 A1 A5 A6 A8 A9'; rm 'a (pages).pdf'
run pdf pages a.pdf --order last-1; order 'a (pages).pdf' 'A9 A8 A7 A6 A5 A4 A3 A2 A1'
# where the link and the bookmarks lead now, followed through the objects of the file itself
leads() {
  "$PY" - "$1" "$2" <<'E' || fail "$1: links, bookmarks, sizes or the form"
import re, sys, zlib
b = open(sys.argv[1], 'rb').read()
o = {int(m.group(1)): m.group(2) for m in re.finditer(rb'(?<!\d)(\d+) 0 obj\s*(.*?)\s*endobj', b, re.S)}
data = lambda v: re.search(rb'stream\r?\n(.*)\r?\nendstream', v, re.S).group(1)
for v in list(o.values()):
    if b'/ObjStm' not in v: continue
    raw = zlib.decompressobj().decompress(data(v))
    first = int(re.search(rb'/First (\d+)', v).group(1)); n = [int(x) for x in raw[:first].split()]
    for k in range(0, len(n), 2): o[n[k]] = raw[first + n[k + 1]:first + n[k + 3] if k + 3 < len(n) else None]
def mark(page):
    c = o[int(re.search(rb'/Contents ?\[? ?(\d+) 0 R', o[page]).group(1))]; d = data(c)
    if b'/FlateDecode' in c: d = zlib.decompressobj().decompress(d)
    return re.search(rb'Mark (\w+)', d).group(1).decode()
got = []
for v in o.values():
    d = re.search(rb'/Dest ?\[ ?(\d+) 0 R', v); t = re.search(rb'/Title ?\((\w+)\)', v)
    if d and (t or b'/Link' in v): got.append((t.group(1).decode() if t else 'link') + '>' + mark(int(d.group(1))))
got = ' '.join(sorted(got)); assert got == sys.argv[2], got
t = b''.join(o.values())
for want in (b'/AcroForm', b'(Ann)', b'/PageLabels'): assert want in t, want
assert re.search(rb'/MediaBox ?\[ ?0 0 400 500 ?\]', t)
E
  echo "ok   $1 leads to $2"; }
leads 'a (pages).pdf' 'Final>A9 First>A1 link>A9'; rm 'a (pages).pdf'
run pdf pages a.pdf --delete 9; leads 'a (pages).pdf' 'First>A1'; rm 'a (pages).pdf'
run pdf pages a.pdf b.pdf --insert "pic.png@9" --delete 2-8; order 'a (pages).pdf' 'A1 A9 B1 B2 B3'; rm 'a (pages).pdf'
run pdf pages a.pdf --insert "b.pdf[2-3]@3" --order 1-4 --blank 1; order 'a (pages).pdf' 'A1 A2 B2 B3 A3 A4'; rm 'a (pages).pdf'
run pdf pages a.pdf --extract 2-3; order 'a (2-3).pdf' 'A2 A3'
grep -q 'Mark A5' 'a (2-3).pdf' && fail "a page that was left out is still in the file"
run pdf pages broken.pdf --order last-1; order 'broken (pages).pdf' 'C4 C3 C2 C1'
run pdf pages long.pdf --order last-1; sound 'long (pages).pdf'; echo "ok   1000 pages"
refused pdf pages junk.pdf --order 1; refused pdf pages a.pdf --order 12; refused pdf pages a.pdf --delete 1-9
cmp a.pdf before.pdf || fail "the original was changed"
echo "ok   refused: junk, pages that aren't there, no pages left"

echo "== odd pages"
"$PY" "$HERE/pages-forge.py" odd
run pdf pages twice-page.pdf --rotate 1:90; order 'twice-page (pages).pdf' 'T1 T2 T1'
[ "$("$BIN" pdf pages 'twice-page (pages).pdf' | tr -d '\r' | awk '/^[0-9]/{print $2 $3 $4}' | tr '\n' ' ')" = '297x210 210x297 210x297 ' ] || { "$BIN" pdf pages 'twice-page (pages).pdf'; fail "turning one use of a page turned the other"; }
run pdf pages twice-page.pdf --delete 1 --rotate 2:180; order 'twice-page (pages) (2).pdf' 'T2 T1'
for f in no-page:T3,T1 stream-page:T2,T1; do
  run pdf pages ${f%%:*}.pdf --order last-1; order "${f%%:*} (pages).pdf" "$(echo ${f#*:} | tr , ' ')"
  grep -q 'should have 3 pages, but 2 could be read' run.log || { cat run.log; fail "${f%%:*}.pdf: nothing said about the page that is missing"; }
done
run pdf pages loop.pdf --order last-1; order 'loop (pages).pdf' 'T2 T1'
run pdf pages broken.pdf --delete 1; grep -q 'is damaged' run.log || { cat run.log; fail "nothing said about the damage"; }
run pdf pages a.pdf extras.pdf --delete 2-9; for w in 'tags for screen readers' 'scripts of added' 'article threads'; do grep -q "$w" run.log || { cat run.log; fail "nothing said about: $w"; }; done
run pdf pages extras.pdf --order 2,1; grep -q 'article threads' run.log && ! grep -q 'tags for screen' run.log || { cat run.log; fail "what one file loses"; }
rm -f *'(pages)'*.pdf; echo "ok   what is missing, damaged or left out is said"

echo "== petals"
offers a.pdf 'pages certsign'; offers 'a.pdf b.pdf' 'pages'

echo "== a certificate"
run pdf certificate me.p12 --name "Test Signer"; [ -s me.p12 ] || fail "no me.p12"
refused pdf sign a.pdf --cert me.p12 --password secret
if CONVERTINO_CERT_PASSWORD=wrong "$BIN" pdf sign a.pdf --cert me.p12 > out.log 2>&1; then fail "signed with a wrong password"; fi
says 'Wrong password'
echo "ok   made; a wrong password and one among the arguments are refused"

echo "== signatures"
for f in a b; do
  run pdf sign $f.pdf --cert me.p12 --reason "I agree" --place "Baku"
  sound "$f (signed).pdf"
  "$PY" - "$f.pdf" "$f (signed).pdf" <<'E' || fail "$f: not added to the end, or the range is wrong"
import re, sys
a, b = (open(x, 'rb').read() for x in sys.argv[1:])
assert b.startswith(a)
r = [int(x) for x in re.search(rb'/ByteRange ?\[ ?(\d+) (\d+) (\d+) (\d+)', b).groups()]
assert r[0] == 0 and r[2] + r[3] == len(b)
h = b[r[1]:r[2]]; assert h[:1] == b'<' and h[-1:] == b'>'
d = bytes.fromhex(h[1:-1].decode())
n = 2 + (d[1] & 127); d = d[:n + int.from_bytes(d[2:n], 'big')]
open('sig.der', 'wb').write(d); open('content.bin', 'wb').write(b[:r[1]] + b[r[2]:])
E
  if command -v openssl > /dev/null && openssl cms -help > /dev/null 2>&1; then
    openssl cms -verify -binary -inform DER -in sig.der -content content.bin -noverify -out /dev/null > ssl.log 2>&1 || { cat ssl.log; fail "openssl on $f"; }
  fi
  # a self-made certificate is never "valid": that ends with 1, and says why
  refused pdf verify "$f (signed).pdf"; says 'Not changed since it was signed, but who signed it'; says 'self-made'; says 'covers the whole file'; says 'I agree'
  echo "ok   $f (signed).pdf"
done
run pdf sign 'a (signed).pdf' --cert me.p12 --visible --image pic.png --page last; sound 'a (signed) (signed).pdf'
refused pdf verify 'a (signed) (signed).pdf'; [ "$(grep -c 'exactly as it was signed' out.log)" = 2 ] || { cat out.log; fail "two signatures, both whole"; }
echo "ok   a second, visible one leaves the first whole"
cp 'a (signed).pdf' signed.pdf; offers signed.pdf 'pages certsign checksigs'

"$PY" - <<'E'
b = bytearray(open('a (signed).pdf', 'rb').read())
c = bytearray(b); c[c.index(b'Mark A1') + 5] = ord('X'); open('bad-byte.pdf', 'wb').write(c)
open('bad-tail.pdf', 'wb').write(b + b'\nsomething more\n')
import re
m = re.search(rb'/ByteRange ?\[ ?0 (\d+)', b); c = bytearray(b); c[m.end(1) - 1] = ord('1') if c[m.end(1) - 1] != ord('1') else ord('2'); open('bad-range.pdf', 'wb').write(c)
# a new version of page 1 in an update that looks proper
prev = int(re.findall(rb'startxref\s+(\d+)', b)[-1]); at = len(b) + 1; s = b'BT /F 24 Tf 60 400 Td (Forged) Tj ET'
o = b'\n21 0 obj\n<</Length %d>>stream\n' % len(s) + s + b'\nendstream\nendobj\n'; x = len(b) + len(o)
root = re.findall(rb'/Root (\d+ 0 R)', b)[-1]; size = max(int(v) for v in re.findall(rb'/Size (\d+)', b))
open('bad-update.pdf', 'wb').write(b + o + b'xref\n21 1\n%010d 00000 n \ntrailer<</Size %d/Root %s/Prev %d>>\nstartxref\n%d\n%%%%EOF\n' % (at, size, root, prev, x))
E
for f in bad-byte bad-tail bad-range bad-update; do
  refused pdf verify $f.pdf
  if grep -qE 'Valid|Not changed since' out.log; then cat out.log; fail "$f.pdf passed"; fi
  echo "ok   $f.pdf is caught"
done
refused pdf verify a.pdf; says 'no digital signature'

echo "== changed after signing"
# made with a test root and openssl; only on Linux can a program be told to trust that root without touching the system
if command -v openssl > /dev/null; then
  FORGE="$HERE/pages-forge.py"; mkdir forged; cd forged
  "$PY" "$FORGE" certs || fail "the test certificates"
  "$PY" "$FORGE" plain
  for f in sign-*.pdf; do run pdf sign "$f" --cert anna.p12; done
  "$PY" "$FORGE" after || fail "the forged files"
  GOOD='Not changed since'; [ "$(uname)" = Linux ] && { export SSL_CERT_FILE="$PWD/root.pem" SSL_CERT_DIR=/nonexistent; GOOD='Valid: '; }
  # what each signature is worth, the oldest first
  verdicts() { "$BIN" pdf verify "$1" > out.log 2>&1 && code=0 || code=$?; grep -A1 '^[^ ].*\]\r\?$' out.log | grep '^  ' || true; }
  for f in bad-*.pdf; do
    verdicts "$f" > v.log
    # over a signature that isn't confirmed itself, a stranger's visible one is pointed out, no more
    if [ "$f" = bad-second-by-a-stranger.pdf ] && [ "$GOOD" != 'Valid: ' ]; then says 'it can cover what was there'; continue; fi
    if [ "$code" = 0 ] || head -1 v.log | grep -qE 'Valid|Not changed since'; then cat out.log; fail "$f passed"; fi
  done
  echo "ok   $(ls bad-*.pdf | wc -l | tr -d ' ') files changed after signing are caught"
  for f in fine-*.pdf; do
    verdicts "$f" > v.log
    [ -s v.log ] && ! grep -vq "^  $GOOD" v.log || { cat out.log; fail "$f should hold"; }
    case "$f" in fine-second*|fine-clock*|fine-dss-more*|fine-field*) [ "$(wc -l < v.log)" -ge 2 ] || fail "$f has two signatures";; esac
  done
  # three in turn by the app itself
  run pdf sign 'sign-plain (signed).pdf' --cert ben.p12 --visible; run pdf sign 'sign-plain (signed) (signed).pdf' --cert anna.p12
  verdicts 'sign-plain (signed) (signed) (signed).pdf' > v.log; [ "$(grep -c "^  $GOOD" v.log)" = 3 ] || { cat out.log; fail "three signatures in turn"; }
  echo "ok   $(ls fine-*.pdf | wc -l | tr -d ' ') files with only allowed additions hold, and three signatures in turn"
  verdicts withdrawn.pdf > /dev/null; says 'was withdrawn, says a list'
  verdicts who-anna.pdf | grep -q "^  $GOOD" || fail "who-anna.pdf should hold"
  for w in 'shop:meant for signing' 'short:too short' 'old:SHA-1'; do verdicts "who-${w%%:*}.pdf" | grep -q 'Valid' && fail "who-${w%%:*}.pdf counts"; says "${w#*:}"; done
  verdicts who-fake.pdf > /dev/null; says '“Real Name .* + Second Name”'
  if LC_ALL=C tr -d '\r' < out.log | LC_ALL=C grep -qE $'\x1b|\xe2\x80\xae|^ *Valid: not changed since it was signed$'; then cat -v out.log; fail "a name or a reason passes for a line of the report"; fi
  echo "ok   a website's certificate, short keys, SHA-1 in the chain and names like a verdict don't count"
  "$PY" "$FORGE" asks "$BINW" || fail "whom a check of revocation asks"
  unset SSL_CERT_FILE SSL_CERT_DIR; cd ..
else echo "no openssl here: forged files skipped"; fi
run pdf pages 'a (signed).pdf' --order 2-3; grep -q '/ByteRange' 'a (signed) (pages).pdf' && fail "a dead signature was kept"
grep -qi 'signature' run.log || { cat run.log; fail "should say the signature is gone"; }
echo "ok   arranging a signed PDF says that the signature goes"
if grep -rq 'only-for-this-test' "$W/appdata"; then fail "the password was written down"; fi
echo "ALL PASS"
