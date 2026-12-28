#!/usr/bin/env bash
# Arranging the pages of PDFs, signing them with a certificate, end to end.
#   tools/pages-smoke.sh <path to the convertino executable>
# Needs python3 (to build the samples and look into the results). Other programs judge the signatures: openssl, and pdfsig and
# pyHanko (for that python3) where they are there. qpdf looks at every file. The app itself never says that a signature is valid.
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
run pdf pages more-pages.pdf --order last-1; order 'more-pages (pages).pdf' 'T3 T2 T1'
grep -q 'is 1, but 3 were found' run.log || { cat run.log; fail "more-pages.pdf: nothing said about the wrong number"; }
run pdf pages loop.pdf --order last-1; order 'loop (pages).pdf' 'T2 T1'
run pdf pages broken.pdf --delete 1; grep -q 'is damaged' run.log || { cat run.log; fail "nothing said about the damage"; }
run pdf pages a.pdf extras.pdf --delete 2-9; for w in 'tags for screen readers' 'scripts of added' 'article threads'; do grep -q "$w" run.log || { cat run.log; fail "nothing said about: $w"; }; done
run pdf pages extras.pdf --order 2,1; grep -q 'article threads' run.log && ! grep -q 'tags for screen' run.log || { cat run.log; fail "what one file loses"; }
rm -f *'(pages)'*.pdf; echo "ok   what is missing, damaged or left out is said"

# the older windows need a proper list of pages, and say so
for a in "sign no-page.pdf --image pic.png" "watermark no-page.pdf --text X" "lock no-page.pdf"; do
  if CONVERTINO_PDF_PASSWORD=x "$BIN" pdf $a > out.log 2>&1; then fail "pdf $a went through"; fi; says 'The list of pages in this PDF is damaged'
done
run pdf pages no-page.pdf --rotate 1:90; run pdf watermark 'no-page (pages).pdf' --text X; rm -f no-page*'(pages)'*.pdf
echo "ok   a damaged list of pages is named, and a copy from Pages works"

echo "== nothing of yours is overwritten"
run pdf certificate mine.p12 --name Me
for n in 'a (pages)' 'a (signed)'; do
  if [ "$n" = 'a (pages)' ]; then set -- pages a.pdf --delete 1; else set -- sign a.pdf --cert mine.p12; fi
  echo mine > "$n.pdf.part"; echo mine > "$n.pdf"; run pdf "$@"
  [ "$(cat "$n.pdf.part")$(cat "$n.pdf")" = minemine ] || fail "$n.pdf or its .part was overwritten"
  sound "$n (2).pdf"; rm "$n.pdf" "$n (2).pdf" "$n.pdf.part"
  if [ "$(uname)" = Linux ]; then
    echo precious > target; ln -s target "$n.pdf.part"; run pdf "$@"; [ "$(cat target)" = precious ] && [ -L "$n.pdf.part" ] || fail "a link called $n.pdf.part was followed"; rm "$n.pdf.part" "$n.pdf"
    # a link that leads nowhere is somebody's, too
    ln -s nowhere "$n.pdf"; run pdf "$@"; sound "$n (2).pdf"; [ -L "$n.pdf" ] && [ ! -e nowhere ] || fail "a link called $n.pdf was followed or replaced"; rm -f "$n"*.pdf
  fi
done
[ -z "$(find . -name '*.part')" ] || { find . -name '*.part'; fail "half a file was left"; }
echo "ok   files and links with the names of the results stay as they are"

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
  grep -q 'Signed by Test Signer' run.log || { cat run.log; fail "should say by whom"; }
  if grep -qiE 'valid|trusted|confirmed' run.log; then cat run.log; fail "that sounds like a verdict"; fi
  echo "ok   $f (signed).pdf"
done
cp 'a (signed).pdf' signed.pdf; offers signed.pdf 'pages certsign'
"$BIN" pdf nonsense signed.pdf > other.log 2>&1 && fail "an unknown command went through"
for v in verify checksigs; do
  "$BIN" pdf $v signed.pdf > out.log 2>&1 && code=0 || code=$?
  [ "$code" = 2 ] && cmp -s out.log other.log || { cat out.log; fail "pdf $v isn't refused like any unknown command"; }
done
"$BIN" --help > help.log 2>&1; "$BIN" actions signed.pdf > actions.log 2>&1
if grep -qiE 'verify|revocation' out.log || grep -qi 'pdf.*verify' help.log || grep -qi checksigs actions.log; then fail "checking signatures is offered somewhere"; fi
echo "ok   checking signatures isn't offered"

# the one that comes with macOS is LibreSSL, which lacks some of it
for d in /opt/homebrew/opt/openssl@3/bin /usr/local/opt/openssl@3/bin; do [ ! -x $d/openssl ] || PATH="$d:$PATH"; done
if command -v openssl > /dev/null; then
  FORGE="$HERE/pages-forge.py"; mkdir signing; cd signing; cp ../a.pdf ../b.pdf ../pic.png .
  "$PY" "$FORGE" certs || fail "the test certificates"; "$PY" "$FORGE" form
  hanko=; if "$PY" -c 'import pyhanko.sign.validation' 2> /dev/null; then hanko=1; else echo "no pyHanko here"; fi
  sigs=; if command -v pdfsig > /dev/null; then sigs=1; else echo "no pdfsig here"; fi
  judged() {
    sound "$1"; "$PY" "$FORGE" holds "$1" $2 || fail "$1: openssl"
    [ -z "$hanko" ] || "$PY" "$FORGE" hanko "$1" root.pem > hanko.log 2>&1 || { tail -5 hanko.log; fail "$1: pyHanko"; }
    [ -z "$sigs" ] || { pdfsig -nocert "$1" > sig.log 2>&1 || true; [ "$(grep -c 'Signature is Valid' sig.log)" = "$2" ] || { cat sig.log; fail "$1: pdfsig"; }; }
  }
  # one after the other: unseen, with a picture, and once more; every earlier one must stay whole
  for f in a b form shared; do
    run pdf sign $f.pdf --cert anna.p12 --reason "I agree"; judged "$f (signed).pdf" 1
    run pdf sign "$f (signed).pdf" --cert ben.p12 --visible --image pic.png --page last; judged "$f (signed) (signed).pdf" 2
    run pdf sign "$f (signed) (signed).pdf" --cert anna.p12 --visible --page 1; judged "$f (signed) (signed) (signed).pdf" 3
    "$PY" -c 'import sys; a, b, c = (open(sys.argv[1] + " (signed)" * n + ".pdf", "rb").read() for n in (1, 2, 3)); assert b.startswith(a) and c.startswith(b)' $f || fail "$f: something was changed instead of added"
  done
  run pdf sign form.pdf --cert ben.p12 --field Later; judged 'form (signed) (2).pdf' 1
  run pdf sign shared.pdf --cert ben.p12 --field Later --image pic.png; judged 'shared (signed) (2).pdf' 1
  echo "ok   up to three signatures in turn, each still whole by ${hanko:+pyHanko, }${sigs:+pdfsig, }openssl"
  # the judges are awake: a changed letter is noticed, and so is something at the end
  "$PY" - <<'E'
b = open('a (signed) (signed).pdf', 'rb').read(); c = bytearray(b); c[c.index(b'Mark A1') + 5] = ord('X')
open('bad-byte.pdf', 'wb').write(c); open('bad-tail.pdf', 'wb').write(b + b'\nsomething more\n')
E
  for f in bad-byte bad-tail; do
    if "$PY" "$FORGE" holds $f.pdf 2 > /dev/null 2>&1; then fail "$f.pdf passed openssl and the range"; fi
    if [ -n "$hanko" ] && [ $f = bad-byte ] && "$PY" "$FORGE" hanko $f.pdf root.pem > /dev/null 2>&1; then fail "$f.pdf passed pyHanko"; fi
    echo "ok   $f.pdf is noticed"
  done
  refused pdf sign a.pdf --cert shop.p12; says 'meant for signing'
  "$PY" "$FORGE" servers "$BINW" || fail "whom signing asks"
  echo "ok   signing asks nobody but the time server that was named, and odd addresses are refused"
  cd ..
else echo "no openssl here: signatures not judged"; fi
run pdf pages 'a (signed).pdf' --order 2-3; grep -q '/ByteRange' 'a (signed) (pages).pdf' && fail "a dead signature was kept"
grep -qi 'signature' run.log || { cat run.log; fail "should say the signature is gone"; }
echo "ok   arranging a signed PDF says that the signature goes"
if grep -rq 'only-for-this-test' "$W/appdata"; then fail "the password was written down"; fi
echo "ALL PASS"
