#!/usr/bin/env bash
# Documents, books, mail, fonts, drawings, 3D, maps and contacts, end to end, with no office suite.
#   tools/formats-smoke.sh <path to the convertino executable>
# Needs python3 (to build the samples) and a Chromium browser (for the PDF petals).
set -euo pipefail
export CONVERTINO_NO_OFFICE=1 CONVERTINO_LANG=en
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
cd "$W"
CONVERTINO_APPDATA="$W/appdata"; mkdir -p "$CONVERTINO_APPDATA"; if command -v cygpath > /dev/null; then CONVERTINO_APPDATA="$(cygpath -w "$CONVERTINO_APPDATA")"; fi; export CONVERTINO_APPDATA # never the real settings
fail() { echo "FAIL: $*"; exit 1; }
conv() { "$BIN" convert "$1" --to "$2" || fail "$1 -> $2"; [ -s "$3" ] || fail "$1 -> $2: no $3"; echo "ok   $1 -> $3"; }
# a Flatpak has no browser to print with
pdf() { if [ -f /.flatpak-info ]; then echo "skip $1 -> pdf (Flatpak)"; return 0; fi; conv "$1" pdf "$2"; [ "$(head -c 5 "$2")" = "%PDF-" ] || fail "$2 isn't a PDF"; }
has() { grep -q -- "$2" "$1" || { echo "--- $1"; head -c 2000 "$1"; fail "$1 lacks: $2"; }; echo "ok   $1 has $2"; }

PY="$(command -v python3 || command -v python)"
"$PY" - <<'E'
import zipfile, struct
def w(n, s): open(n, 'w', encoding='utf-8', newline='').write(s)
for i in (1, 2, 10):
    w(f'page{i}.html', f'<!doctype html><meta charset="utf-8"><title>P{i}</title><h1>Səhifə {i}</h1><p>Привет <b>bold</b></p><ul><li>one<li>two</ul>')
w('book.md', '# Başlıq\n\nText **bold**.\n\n- a\n- b\n\n| x | y |\n|---|---|\n| 1 | 2 |\n')
w('mail.eml', 'From: "Aysel" <a@example.com>\r\nTo: b@example.com\r\nSubject: =?utf-8?b?TcO8cWF2aWzJmQ==?=\r\nDate: Tue, 22 Dec 2026 10:00:00 +0400\r\nMIME-Version: 1.0\r\n'
  'Content-Type: multipart/mixed; boundary=B\r\n\r\n--B\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<p>Salam <b>dünya</b></p><script>document.write("HACKED")</script>\r\n'
  '--B\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename="../../evil.txt"\r\n\r\nhello\r\n--B--\r\n')
w('track.gpx', '<gpx version="1.1" xmlns="http://www.topografix.com/GPX/1/1"><wpt lat="40.4" lon="49.8"><name>Bakı</name></wpt><trk><trkseg><trkpt lat="40.40" lon="49.80"/><trkpt lat="40.41" lon="49.82"/><trkpt lat="40.42" lon="49.81"/></trkseg></trk></gpx>')
w('people.vcf', 'BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Əli Məmmədov\r\nTEL:+994501112233\r\nEND:VCARD\r\nBEGIN:VCARD\r\nVERSION:3.0\r\nFN:=cmd|x\r\nEND:VCARD\r\n')
w('conf.ini', 'top = 1\n[db]\nhost = localhost\nport = 5432\n')
w('nb.ipynb', '{"cells":[{"cell_type":"markdown","source":["# Title"]},{"cell_type":"code","source":["print(1)"],"outputs":[]}],"metadata":{},"nbformat":4,"nbformat_minor":5}')
w('sales.csv', 'Item,Qty\nAlma,10\nПирог,4\n')
w('plan.dxf', '0\nSECTION\n2\nENTITIES\n0\nLINE\n8\n0\n10\n0\n20\n0\n11\n100\n21\n50\n0\nCIRCLE\n8\n0\n10\n50\n20\n25\n40\n10\n0\nTEXT\n8\n0\n10\n5\n20\n40\n40\n5\n1\nКухня\n0\nENDSEC\n0\nEOF\n')
v = [(0, 0, 0), (1, 0, 0), (0, 1, 0), (0, 0, 1)]; f = [(0, 2, 1), (0, 1, 3), (0, 3, 2), (1, 2, 3)]
open('part.stl', 'wb').write(bytes(80) + struct.pack('<I', 4) + b''.join(struct.pack('<12fH', 0, 0, 0, *v[a], *v[b], *v[c], 0) for a, b, c in f))
E

echo "== HTML -> PDF, several -> one"
pdf page1.html page1.pdf
if [ ! -f /.flatpak-info ]; then
"$BIN" run mergepdf page10.html page2.html page1.html || fail mergepdf
ls page*+2.pdf > /dev/null || fail "no merged PDF"
fi
conv page1.html md page1.md; has page1.md '\*\*bold\*\*'

echo "== documents without an office suite"
conv book.md docx book.docx
pdf book.docx book.pdf
conv book.docx txt book.txt; has book.txt 'Başlıq'
conv sales.csv xlsx sales.xlsx; pdf sales.xlsx sales.pdf

echo "== books"
conv book.md epub book.epub
"$PY" -c "
import zipfile; z = zipfile.ZipFile('book.epub'); i = z.infolist()[0]
assert i.filename == 'mimetype' and i.compress_type == 0 and z.read(i) == b'application/epub+zip'"
pdf book.epub 'book (2).pdf'
conv book.epub txt 'book (2).txt'; has 'book (2).txt' 'Başlıq'

echo "== mail"
pdf mail.eml mail.pdf
conv mail.eml txt mail.txt; has mail.txt 'dünya'
if grep -q HACKED mail.txt; then fail "a script in a message ran or was kept"; fi
"$BIN" run attachments mail.eml || fail attachments
[ -f 'mail (attachments)/evil.txt' ] || fail "attachment not saved"
[ ! -e ../evil.txt ] && [ ! -e ../../evil.txt ] || fail "an attachment left its folder"

echo "== drawings, 3D, maps, contacts, settings"
pdf plan.dxf plan.pdf
conv plan.dxf dwg plan.dwg
conv plan.dwg svg plan.svg; has plan.svg 'Кухня'
conv part.stl obj part.obj; conv part.stl 3mf part.3mf; conv part.stl glb part.glb; conv part.stl png part.png
conv track.gpx geojson track.geojson; has track.geojson 'Bakı'
conv track.gpx kml track.kml; pdf track.gpx track.pdf
conv people.vcf csv people.csv; has people.csv "'=cmd|x"
conv conf.ini json conf.json; has conf.json '"port": 5432'
conv nb.ipynb py nb.py; has nb.py 'print(1)'

echo "== fonts"
FONT=""
for c in /usr/share/fonts/truetype/dejavu/DejaVuSans.ttf /usr/share/fonts/truetype/liberation*/LiberationSans-Regular.ttf /System/Library/Fonts/Supplemental/Arial.ttf /c/Windows/Fonts/arial.ttf; do
  [ -f "$c" ] && { FONT="$c"; break; }
done
if [ -n "$FONT" ]; then
  cp "$FONT" f.ttf
  conv f.ttf woff2 f.woff2; mkdir back; cp f.woff2 back/; conv back/f.woff2 ttf back/f.ttf
  pdf f.ttf f.pdf
else echo "no TrueType font on this machine, skipped"; fi
echo "ALL PASS"
