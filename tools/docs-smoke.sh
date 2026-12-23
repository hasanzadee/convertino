#!/usr/bin/env bash
# Searchable PDF, signature, password, watermark, tables, comparing, charts and forms, end to end.
#   tools/docs-smoke.sh <path to the convertino executable>
# Needs python3 (to build the samples); the charts need a Chromium browser, the searchable PDF needs OCR: skipped without.
set -euo pipefail
export CONVERTINO_NO_OFFICE=1 CONVERTINO_LANG=en
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
export CONVERTINO_APPDATA="$W/appdata"; mkdir -p "$CONVERTINO_APPDATA" "$W/w"
command -v cygpath > /dev/null && CONVERTINO_APPDATA="$(cygpath -w "$CONVERTINO_APPDATA")"
cd "$W/w"
fail() { echo "FAIL: $*"; exit 1; }
run() { "$BIN" "$@" || fail "$*"; }
refused() { if "$BIN" "$@" > out.log 2>&1; then cat out.log; fail "should have been refused: $*"; fi; echo "ok   refused: $*"; }
there() { [ -s "$1" ] || { ls -la; fail "no $1"; }; echo "ok   $1"; }
# the text of a document, through the app itself
text() { rm -f "${1%.*}.txt"; "$BIN" convert "$1" --to txt > text.log 2>&1 || { cat text.log >&2; fail "text of $1" >&2; }; cat "${1%.*}.txt"; }
says() { text "$1" > said.log; grep -q -- "$2" said.log || { cat said.log; fail "$1 lacks: $2"; }; echo "ok   $1 says $2"; }
offers() { "$BIN" actions "$1" | tr ' ' '\n' | tr -d '()' | grep -qx "$2"; }

PY="$(command -v python3 || command -v python)"
"$PY" - <<'E'
import struct, zipfile, zlib
def pdf(name, pages, extra=(), catalog='', annots=''):
    """Pages of (x, y, size, text), Helvetica; extra objects start at number 10."""
    objs = {1: f'<</Type/Catalog/Pages 2 0 R{catalog}>>', 3: '<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>'}
    kids = []
    for i, page in enumerate(pages):
        s = ''.join(f'BT /F {z} Tf {x} {y} Td ({t}) Tj ET\n' if isinstance(t, str) else t[0] for x, y, z, t in page)
        c, p = 100 + 2 * i, 101 + 2 * i
        objs[c] = f'<</Length {len(s)}>>stream\n{s}\nendstream'
        objs[p] = f'<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {c} 0 R/Resources<</Font<</F 3 0 R>>>>{annots if i == 0 else ""}>>'
        kids.append(f'{p} 0 R')
    objs[2] = f'<</Type/Pages/Count {len(kids)}/Kids[{" ".join(kids)}]>>'
    objs.update({10 + i: o for i, o in enumerate(extra)})
    out, at = b'%PDF-1.7\n', {}
    for n in sorted(objs):
        at[n] = len(out)
        out += f'{n} 0 obj\n{objs[n]}\nendobj\n'.encode('latin-1')
    x = len(out)
    out += b'xref\n0 1\n0000000000 65535 f \n' + b''.join(f'{n} 1\n{at[n]:010} 00000 n \n'.encode() for n in sorted(at))
    out += f'trailer<</Size {max(at) + 1}/Root 1 0 R>>\nstartxref\n{x}\n%%EOF\n'.encode()
    open(name, 'wb').write(out)

pdf('text.pdf', [[(60, 760, 28, 'Invoice number 48213')], [(60, 760, 28, 'Second page here')], [(60, 760, 28, 'Third page here')]])
rows = [('Item', 'Qty', 'Price'), ('Apple', '10', '1.50'), ('Pear juice', '4', '22.75'), ('Total', '14', '1,024.25')]
cells = [(60 + 150 * c, 700 - 24 * r, 12, t) for r, row in enumerate(rows) for c, t in enumerate(row)]
lines = ''.join(f'55 {716 - 24 * r} m 505 {716 - 24 * r} l S\n' for r in range(5)) + ''.join(f'{55 + 150 * c} 716 m {55 + 150 * c} 620 l S\n' for c in range(4))
pdf('table.pdf', [cells + [(0, 0, 0, (lines,))]])
box = '/Type/Annot/Subtype/Widget/P 101 0 R/F 4'
on = '<</Type/XObject/Subtype/Form/BBox[0 0 16 16]/Length 24>>stream\n2 2 m 14 14 l S 2 14 m  \nendstream'
pdf('form.pdf', [[(60, 760, 14, 'Name'), (60, 720, 14, 'Agree'), (60, 680, 14, 'Size')]], catalog='/AcroForm<</Fields[10 0 R 11 0 R 13 0 R]/DA(/F 12 Tf 0 g)/DR<</Font<</F 3 0 R>>>>>>',
    annots='/Annots[10 0 R 11 0 R 13 0 R]', extra=[
    f'<<{box}/FT/Tx/T(name)/Rect[140 752 400 776]/DA(/F 12 Tf 0 g)>>', f'<<{box}/FT/Btn/T(agree)/Rect[140 716 156 732]/V/Off/AS/Off/AP<</N<</Yes 12 0 R>>>>>>', on,
    f'<<{box}/FT/Ch/Ff 131072/T(size)/Opt[(S)(M)(Large)]/Rect[140 672 260 696]/DA(/F 12 Tf 0 g)>>'])

def png(name, w, h, px):
    raw = b''.join(b'\0' + b''.join(bytes(px(x, y)) for x in range(w)) for y in range(h))
    part = lambda t, d: struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d))
    open(name, 'wb').write(b'\x89PNG\r\n\x1a\n' + part(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 2, 0, 0, 0)) + part(b'IDAT', zlib.compress(raw)) + part(b'IEND', b''))
png('sig.png', 240, 80, lambda x, y: (20, 30, 140) if abs(y - 40 - 25 * ((x % 60) / 30 - 1)) < 4 and 10 < x < 230 else (246, 245, 240))
png('photo.png', 300, 200, lambda x, y: (200, 220, 240))

def w(n, s): open(n, 'w', encoding='utf-8', newline='').write(s)
w('old.md', '# Contract\n\nThe price is 1,250.50 dollars, paid on Friday.\n\nMüqavilə Bakı şəhərində bağlanıb.\n')
w('new.html', '<h1>Contract</h1><p>The price is 1,350.50 dollars, paid on Friday.</p><p>Müqavilə Gəncə şəhərində bağlanıb və imzalanıb.</p>')

C = 'http://schemas.openxmlformats.org/drawingml/2006/chart'; A = 'http://schemas.openxmlformats.org/drawingml/2006/main'
R = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'
def pts(v): return f'<c:ptCount val="{len(v)}"/>' + ''.join(f'<c:pt idx="{i}"><c:v>{x}</c:v></c:pt>' for i, x in enumerate(v))
def ser(i, name, v): return (f'<c:ser><c:idx val="{i}"/><c:order val="{i}"/><c:tx><c:strRef><c:strCache>{pts([name])}</c:strCache></c:strRef></c:tx><c:cat><c:strRef><c:strCache>{pts(["Yanvar", "Fevral", "Mart"])}</c:strCache></c:strRef></c:cat>'
    f'<c:val><c:numRef><c:numCache><c:formatCode>General</c:formatCode>{pts(v)}</c:numCache></c:numRef></c:val></c:ser>')
def chart(kind, title, head=''): return (f'<c:chartSpace xmlns:c="{C}" xmlns:a="{A}"><c:chart><c:title><c:tx><c:rich><a:p><a:r><a:t>{title}</a:t></a:r></a:p></c:rich></c:tx></c:title><c:plotArea><c:{kind}>{head}{ser(0, "Gəlir", [3, 7, 5])}{ser(1, "Xərc", [2, 4, 6])}'
    '<c:axId val="1"/><c:axId val="2"/></c:' + kind + '><c:catAx><c:axId val="1"/><c:delete val="0"/><c:axPos val="b"/></c:catAx><c:valAx><c:axId val="2"/><c:delete val="0"/><c:axPos val="l"/><c:majorGridlines/></c:valAx></c:plotArea><c:legend><c:legendPos val="r"/></c:legend></c:chart></c:chartSpace>')
def rels(*r): return '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' + ''.join(f'<Relationship Id="{i}" Type="{R}/{t}" Target="{x}"/>' for i, t, x in r) + '</Relationships>'
with zipfile.ZipFile('charts.docx', 'w') as z:
    kinds = [('barChart', 'Columns', '<c:barDir val="col"/><c:grouping val="stacked"/>'), ('lineChart', 'Lines', ''), ('areaChart', 'Areas', ''), ('pieChart', 'Slices', '<c:varyColors val="1"/>'), ('radarChart', 'Web', '')]
    z.writestr('_rels/.rels', rels(('r', 'officeDocument', 'word/document.xml')))
    z.writestr('word/_rels/document.xml.rels', rels(*[(f'c{i}', 'chart', f'charts/chart{i}.xml') for i in range(5)]))
    z.writestr('word/document.xml', '<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>' + ''.join(f'<w:p><w:r><w:drawing><i:inline xmlns:i="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"><i:extent cx="4000000" cy="2400000"/>'
        f'<a:graphic xmlns:a="{A}"><a:graphicData><c:chart xmlns:c="{C}" xmlns:r="{R}" r:id="c{i}"/></a:graphicData></a:graphic></i:inline></w:drawing></w:r></w:p>' for i in range(5)) + '</w:body></w:document>')
    for i, (k, t, h) in enumerate(kinds): z.writestr(f'word/charts/chart{i}.xml', chart(k, t, h))
E

echo "== password"
CONVERTINO_PDF_PASSWORD='gizli Ə1' run pdf lock text.pdf; there 'text (locked).pdf'
grep -aq '/V 5' 'text (locked).pdf' || fail "not AES-256"
if grep -aq 'Invoice' 'text (locked).pdf'; then fail "the text is still readable"; fi
CONVERTINO_PDF_PASSWORD='wrong' refused pdf unlock 'text (locked).pdf'
refused pdf unlock 'text (locked).pdf' --password x
printf 'gizli Ə1\n' | "$BIN" pdf unlock 'text (locked).pdf' || fail "unlock"
says 'text (locked) (unlocked).pdf' 'Invoice number 48213'
# on Linux and macOS the command line doesn't list what opens a window
WINDOWS=; if offers text.pdf sign; then WINDOWS=1; fi
[ -z "$WINDOWS" ] || offers 'text (locked).pdf' unlock || fail "unlock isn't offered"
if offers text.pdf unlock || offers text.pdf fillform; then fail "offered for a plain PDF"; fi

echo "== signature"
run pdf sign text.pdf --image sig.png --page all; there 'text (signed).pdf'
says 'text (signed).pdf' 'Invoice number 48213'
refused pdf sign text.pdf --image sig.png --page 9

echo "== watermark"
run pdf watermark text.pdf --text 'QARALAMA Ə' --place tiled; says 'text (watermark).pdf' 'QARALAMA'
run pdf watermark photo.png sig.png --text DRAFT --place br; there 'photo (watermark).png'; there 'sig (watermark).png'
if cmp -s photo.png 'photo (watermark).png'; then fail "nothing was drawn"; fi
run pdf watermark photo.png --logo sig.png --place center; there 'photo (watermark) (2).png'

echo "== form"
[ -z "$WINDOWS" ] || offers form.pdf fillform || fail "the form isn't offered"
"$BIN" pdf form form.pdf | tee fields.log; grep -q '^agree' fields.log || fail "fields"
run pdf form form.pdf --set 'name=Əli Пример' --set agree=yes --set size=Large; there 'form (filled).pdf'
"$BIN" pdf form 'form (filled).pdf' > fields.log; grep -q 'Əli Пример' fields.log || fail "the value isn't in the file"
run pdf form form.pdf --set 'name=Əli Пример' --set agree=yes --flatten; says 'form (filled) (2).pdf' 'Əli Пример'
if offers 'form (filled) (2).pdf' fillform; then fail "still a form"; fi
refused pdf form form.pdf --set size=Tiny

echo "== tables"
run run to-xlsx table.pdf; there table.xlsx
"$PY" - <<'E'
import re, zipfile
z = zipfile.ZipFile('table.xlsx')
s = z.read('xl/worksheets/sheet1.xml').decode()
for v in ('10', '1.5', '22.75', '1024.25'): assert re.search(rf'<(x:)?v>{re.escape(v)}</', s), (v, s[:2000])
assert any('Pear juice' in z.read(n).decode('utf-8', 'ignore') for n in z.namelist() if n.endswith('.xml'))
E
refused run to-xlsx text.pdf

echo "== compare"
"$BIN" run comparedocs old.md new.html | tee cmp.log; grep -q '4 words added · 2 words removed' cmp.log || fail "counts"
grep -q '<del>1,250.50</del>' 'old - new (compared).html' || fail "report"
cp old.md same.txt; cp old.md same2.txt
"$BIN" run comparedocs same.txt same2.txt | tee cmp.log; grep -q 'No differences' cmp.log || fail "same"

echo "== charts"
run convert charts.docx --to html
[ "$(grep -o '<svg' charts.html | wc -l | tr -d ' ')" = 4 ] || fail "four charts drawn, one kept as a table"
grep -q '<table class="ch">' charts.html || fail "the radar's table"
if offers charts.docx to-pdf; then run convert charts.docx --to pdf; says charts.pdf 'Fevral'
else echo "no browser on this machine, skipped"; fi

echo "== searchable PDF"
if ! "$BIN" convert text.pdf --to png > png.log 2>&1; then echo "nothing here renders PDF pages, skipped"
else
  SCAN="$(ls text*/*1*.png | head -1)"; cp "$SCAN" scan.png
  if offers scan.png searchable; then run run searchable scan.png; says 'scan (searchable).pdf' '48213'
  else echo "no OCR on this machine, skipped"; fi
fi
echo "ALL PASS"
