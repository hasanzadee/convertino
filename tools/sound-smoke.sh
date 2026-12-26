#!/usr/bin/env bash
# Read aloud and the screen recorder, end to end. The recorder films made-up pictures: nothing on the screen is read.
#   tools/sound-smoke.sh <path to the convertino executable>
# Needs python3 (to build the samples). The sound files need a voice (Linux: espeak-ng), most formats ffmpeg: skipped without.
set -euo pipefail
export CONVERTINO_LANG=en CONVERTINO_MUTE=1 CONVERTINO_NO_OFFICE=1 PYTHONIOENCODING=utf-8 PYTHONUTF8=1
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"; HERE="$(cd "$(dirname "$0")" && pwd)"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
export CONVERTINO_APPDATA="$W/appdata" CONVERTINO_VIDEOS="$W/videos" TMPDIR="$W/tmp"; mkdir -p "$CONVERTINO_APPDATA" "$CONVERTINO_VIDEOS" "$W/w" "$W/tmp"
if command -v cygpath > /dev/null; then CONVERTINO_APPDATA="$(cygpath -w "$CONVERTINO_APPDATA")"; CONVERTINO_VIDEOS="$(cygpath -w "$CONVERTINO_VIDEOS")"; fi
cd "$W/w"
fail() { echo "FAIL: $*"; exit 1; }
run() { "$BIN" "$@" > run.log 2>&1 || { cat run.log; fail "$*"; }; }
refused() { if "$BIN" "$@" > out.log 2>&1; then cat out.log; fail "should have been refused: $*"; fi; grep -qi "unhandled\|   at Convertino" out.log && { cat out.log; fail "crashed: $*"; }; echo "ok   refused: $* ($(tail -1 out.log | cut -c1-90))"; }
there() { [ -s "$1" ] || { ls -la; fail "no $1"; }; echo "ok   $1"; }
reads() { "$BIN" speak --text "$1" > "$1.said" 2> "$1.left" || { cat "$1.said" "$1.left"; fail "text of $1"; }; }
# the whole text, word for word, and all of what was left out
same() { reads "$1"; "$PY" - "$1" "$2" <<'E' || fail "$1 isn't read word for word"
import sys
got = ' '.join(l for l in open(sys.argv[1] + '.said', encoding='utf-8').read().splitlines() if not l.startswith('== ')).split(); want = sys.argv[2].split()
if got == want: print('ok   %s word for word, %d words' % (sys.argv[1], len(got)))
else: print('want:', ' '.join(want)); print('got: ', ' '.join(got)); sys.exit(1)
E
}
left() { local got; got="$(tr -d '\r' < "$1.left" | sed "s/^$1: //")"; [ "$got" = "$2" ] || fail "$1 should say '$2' but says '$got'"; echo "ok   $1 says: ${2:-nothing left out}"; }
has() { grep -qF -- "$2" "$1.said" || { cat "$1.said"; fail "$1 should read: $2"; }; echo "ok   $1 reads: $2"; }
hasnt() { if grep -qF -- "$2" "$1.said"; then cat "$1.said"; fail "$1 should not read: $2"; fi; echo "ok   $1 leaves out: $2"; }
PY="$(command -v python3 || command -v python)"

echo "== samples"
"$PY" - <<'E'
import zipfile, random
def pdf(name, pages):
    objs = {1: '<</Type/Catalog/Pages 2 0 R>>', 3: '<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>'}
    kids = []
    for i, page in enumerate(pages):
        s = ''.join(f'BT /F {z} Tf {x} {y} Td ({t}) Tj ET\n' for x, y, z, t in page)
        objs[100 + 2 * i] = f'<</Length {len(s)}>>stream\n{s}\nendstream'
        objs[101 + 2 * i] = f'<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {100 + 2 * i} 0 R/Resources<</Font<</F 3 0 R>>>>>>'
        kids.append(f'{101 + 2 * i} 0 R')
    objs[2] = f'<</Type/Pages/Count {len(kids)}/Kids[{" ".join(kids)}]>>'
    out, at = b'%PDF-1.7\n', {}
    for n in sorted(objs):
        at[n] = len(out); out += f'{n} 0 obj\n{objs[n]}\nendobj\n'.encode('latin-1')
    x = len(out)
    out += b'xref\n0 1\n0000000000 65535 f \n' + b''.join(f'{n} 1\n{at[n]:010} 00000 n \n'.encode() for n in sorted(at))
    out += f'trailer<</Size {max(at) + 1}/Root 1 0 R>>\nstartxref\n{x}\n%%EOF\n'.encode()
    open(name, 'wb').write(out)
pages = []
names = ['one', 'two', 'three', 'four', 'five']
for i, n in enumerate(names):
    p = [(60, 800, 9, 'THE HARBOUR TALES'), (290, 30, 9, f'- {i + 11} -')]
    if i in (0, 3): p.append((60, 740, 22, f'Chapter {n}'))
    y = 700
    for t in [f'The keeper of light number {n} climbed the long stairs to the lamp every', 'evening, and he never once com-', 'plained about the cold wind that came in from the sea']:
        p.append((60, y, 12, t)); y -= 15
    if i == 1:
        p += [(60, y, 12, 'The boats came home'), (181, y + 5, 7, '3'), (186, y, 12, 'before the storm.'), (60, 70, 7, '3'), (65, 66, 8, 'A footnote about the boats nobody wants to hear.')]; y -= 15
    if i == 2: p.append((60, y, 12, 'while the lamp turned over the'))
    elif i != 1: p.append((60, y, 12, 'and the night was quiet.'))
    if i == 3: p.append((60, 685 - 60, 12, 'harmless water of the bay.'))
    pages.append(p)
pdf('tales.pdf', pages)
open('page.html', 'w', encoding='utf-8').write('''<html><head><title>T</title><script>var secret="codeword"</script><style>p{color:red}</style></head><body>
<nav><a href=/a>Home</a> <a href=/b>Shop</a></nav><article><h1>Bread at home</h1><p>Flour and water<sup><a href="#n1">[1]</a></sup> make a dough. Area: 5 m<sup>2</sup>.</p>
<p style="display:none">hidden words</p><p>Bake it for &frac12; hour.</p></article><footer>Cookies policy</footer></body></html>''')
open('film.srt', 'w', encoding='utf-8').write('1\n00:00:01,000 --> 00:00:03,000\n<i>Where were you\n\n2\n00:00:03,100 --> 00:00:05,000\nlast night?</i>\n\n3\n00:00:09,000 --> 00:00:10,000\n[door slams]\n\n4\n00:00:11,000 --> 00:00:13,000\n- At the harbour.\n')
with zipfile.ZipFile('book.epub', 'w') as z:
    z.writestr('mimetype', 'application/epub+zip')
    z.writestr('META-INF/container.xml', '<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0"><rootfiles><rootfile full-path="c.opf" media-type="application/oebps-package+xml"/></rootfiles></container>')
    z.writestr('c.opf', '<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="i"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>Small book</dc:title><dc:identifier id="i">x</dc:identifier><dc:language>en</dc:language></metadata><manifest>'
        + ''.join(f'<item id="c{i}" href="c{i}.xhtml" media-type="application/xhtml+xml"/>' for i in (1, 2, 3)) + '</manifest><spine>' + ''.join(f'<itemref idref="c{i}"/>' for i in (1, 2, 3)) + '</spine></package>')
    for i, t in ((1, 'The river'), (2, 'The bridge'), (3, 'The road')):
        z.writestr(f'c{i}.xhtml', f'<html xmlns="http://www.w3.org/1999/xhtml"><body><h1>{t}</h1><p>This is what happened at place number {i}. It was a short story.</p></body></html>')
open('kniga.fb2', 'w', encoding='utf-8').write('<?xml version="1.0" encoding="utf-8"?><FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0" xmlns:l="http://www.w3.org/1999/xlink"><description><title-info><book-title>Книга</book-title></title-info></description>'
    '<body><section><title><p>Глава 1</p></title><p>Дом стоял у реки<a l:href="#n1" type="note">[1]</a>.</p></section><section><title><p>Глава 2</p></title><p>Он был пуст.</p></section></body><body name="notes"><section id="n1"><p>Сноска не для чтения.</p></section></body></FictionBook>')
open('old.txt', 'w').write('CHAPTER I\n\n' + 'It was a bright cold day in the town by the sea, and the clocks on the\ntower were being painted by two old men who had never\nlearned to read the time on them at all, nor wanted to.\n\n' * 2 + 'CHAPTER II\n\nThe men went home.\n')
random.seed(7)
w = [f'w{i}' for i in range(4000)]
s, i = '', 0
while i < len(w):
    n = random.choice([1, 2, 3, 7, 15, 40, 120]); s += ' '.join(w[i:i + n]) + random.choice(['. ', '! ', '? ', ', ', '; ', '\u2026 ', ' ', '."\u00a0', '.\n\n']); i += n
open('long.txt', 'w', encoding='utf-8').write(s)
open('nospace.txt', 'w').write('a' * 20000 + '\n\nThen a word.')
open('emoji.txt', 'w', encoding='utf-8').write('\U0001F600 \U0001F680 \u2764\ufe0f *** ---\n')
open('empty.txt', 'w').close()
open('junk.pdf', 'wb').write(b'%PDF-1.7\n' + bytes(random.randrange(256) for _ in range(5000)))
open('junk.epub', 'wb').write(b'PK\x03\x04' + bytes(random.randrange(256) for _ in range(2000)))
open('-odd name; $(touch pwned) `x`.txt', 'w').write('--help -f /etc/passwd <speak><break time="60s"/>tag</speak> [[slnc 60000]] & "quoted" done.')
open('short.txt', 'w').write('Good morning. The train leaves at half past seven, and there is coffee on the table for everybody.')
# ---- chapters called 1 to 7, a last one called Notes or 1984: all of them are the book
def epub(name, chapters):
    with zipfile.ZipFile(name, 'w') as z:
        z.writestr('mimetype', 'application/epub+zip')
        z.writestr('META-INF/container.xml', '<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0"><rootfiles><rootfile full-path="c.opf" media-type="application/oebps-package+xml"/></rootfiles></container>')
        n = range(len(chapters))
        z.writestr('c.opf', '<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="i"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>B</dc:title><dc:identifier id="i">x</dc:identifier><dc:language>en</dc:language></metadata><manifest>'
            + ''.join(f'<item id="c{i}" href="c{i}.xhtml" media-type="application/xhtml+xml"/>' for i in n) + '</manifest><spine>' + ''.join(f'<itemref idref="c{i}"/>' for i in n) + '</spine></package>')
        for i in n: z.writestr(f'c{i}.xhtml', f'<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><body>{chapters[i]}</body></html>')
seven = range(1, 8)
epub('num.epub', [f'<h1>{i}</h1><p>Story number {i} goes here.</p>' for i in seven])
epub('last.epub', ['<h1>One</h1><p>First.</p>', '<h1>1984</h1><p>The year it happened.</p>', '<h1>Notes</h1><p>Real text of the last chapter.</p>'])
epub('marked.epub', ['<h1>One</h1><p>He left<a epub:type="noteref" href="#n1">1</a> at noon.</p>', '<h1>Two</h1><p>She stayed.</p>', '<section epub:type="endnotes"><h1>Notes</h1><p id="n1">By the back door.</p></section>'])
open('num.md', 'w').write('\n\n'.join(f'# {i}\n\nStory number {i} goes here.' for i in seven))
open('num.html', 'w').write('<body>' + ''.join(f'<h1>{i}</h1><p>Story number {i} goes here.</p>' for i in seven))
fb = '<?xml version="1.0"?><FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0" xmlns:l="http://www.w3.org/1999/xlink"><description><title-info><book-title>K</book-title></title-info></description>%s</FictionBook>'
open('num.fb2', 'w').write(fb % ('<body>' + ''.join(f'<section><title><p>{i}</p></title><p>Story number {i} goes here.</p></section>' for i in range(1, 6)) + '</body>'))
# ---- forms, captions, linked numbers, repeated subtitles, small print low on a page, notes that are notes
open('form.html', 'w').write('<body><p>Before.</p><form><p>All the words in the form.</p><label>Name</label><input value=x></form><table><caption>Table of prices</caption><tr><td>Tea</td><td>2</td></tr></table>'
    '<p>Figure <a href="#f2">2</a> and in Table <a href="#t14">14</a>, see section <a href="#s3">3</a>.</p><p>if a &lt; b and c &gt; d then</p></body>')
open('two.html', 'w').write('<body><nav><a href="/a">All</a><a href="/b">News</a></nav><article><p>The first piece is here.</p><p hidden>You are a robot.</p></article><article><p>The second piece is here as well.</p></article></body>')
open('again.srt', 'w').write('1\n00:00:01,000 --> 00:00:02,000\nNo.\n\n2\n00:00:02,100 --> 00:00:03,000\nNo.\n\n3\n00:00:04,000 --> 00:00:05,000\nif 3 < 5 and 7 > 6 then go\n\n4\n00:00:06,000 --> 00:00:07,000\n[door slams]\n')
pdf('contract.pdf', [[(60, 740 - 15 * i, 11, 'The seller hands over the boat and the buyer pays on that day.') for i in range(12)]
    + [(60, 150, 8, '1. The boat is sold as seen and no warranty is given.'), (60, 138, 8, '2. Late payment costs two percent for every month.'), (60, 50, 8, 'Signature of the buyer: ______________ Date: ________')]])
pdf('totals.pdf', [[(60, 740, 11, 'The total of the column stands below.'), (60, 42, 11, n)] for n in ('250', '17', '1984')])
# ---- a text page, a scanned one, a text page
import base64
scan = base64.b64decode('''eNrt2b+O2zYYAHCqKqIUCMKMV8AwC+QFMmYwzGwd+woX5AXutitgmDp4UIYARLcOBfIqMlREY19BgoasJLrQAMEv3yfaztnnSxPHh7SoBJxN/eFPBvXxo8gDuM8twMAP/MAP/MAP/MAP/MD/H3nP2EgdPKnvqmU3hfrmrvgWfPhivu49hxd8Bg9B+oH/dvy58ClAI3wWGPyRrUrlMkg01AmUwj+QDVZlWKyDZFiyOZbxRPIOz0uwuWr4qjrL8BphV9Ut/gV3WC3nJvFM/p6uctmknnH4kwHj7juZc4xflWd1mDAVmKUy8XRegGUyz+ziCVZRwtrFLT7LzLmCImsa91z8tlyNRLn0ZxzKZ4pOyTQD/1xmaednzyUwQ+VS+rS8mD/gYEZisbBZcu3OJPLZLV4UrVPA69a5IArrlCiMmyPvpwIPTkUFbi5F1fmruYTaBCxT2y/dTBZg5oJ3RmaNmwthjbzFy7ryEkRVuQsgWXHtDHBYhqmsOz+VHbgwFl3nroIgfio64is/UzUYEKIzihsqWKMO8PjQ8NHX/lcQ2jnQka/CWHZV5AFkZ/EURU4Qco+3eLmzwKlwOzA3PMVXz3N/iYFZ4bGq9hNpiYctj4d7vvZXqgPabfEeDqt8gs+gwL3Iiy2/wHBRyGOTVtbQV89Xax4ivyT+5Z18ySTkCjtSHnnG1rxJKRoTwI5hUmepfxCP5cizlHiXIO/v5nOM35JrDO8N/zLy+ZoPGOvI41fP57t82fOvPsFLcJnGv11+nHSRx+7JOtdRLyWedTs8s5/+9X32WGiKgtj2WKnnBfEUax6L+Pu8IH4sNnyfcwT/HL4rwuUeP5IdRk4fyhijyEPk5Q4/JvWfIke2tb/cBmbPh5GqKgzMv2EFj5H/eYW9YYdX74mXbYz7u3jstUHc4De9FvnYaw3xITN7PHWrDY+9lvP2IN9hzhddhaER+ZhzlvjDF+ucg0YVMrdpnHXcU86hxsG4zwwmLH2YbzBV8Ko1xkW+at0EU9rVRKbGSF5gShuLNHDMWvHRrgMTs1nPXxtIl24iiuVB3lC+z0ziWNbzlO9/gZLN2U9mne8lY8DxC0qKROYEXNdeUb7H3ScXwLCKzH84yDuKbO5SnxY9b3Dc+gve4XBxjqNVKfpuhemUulVD3epizeeS+PzZBTzBKqr80Rx8CeQARgWOSb/fxfDGUacuMM9g1qQku4CWGh6PEtA6zOA07DX95XgqVjHqC94x463CxwFCnPQVtufff3yRuHGjk/Hd/fLUruvN3wNPMbveGnV6nmJ2w592dvK+v4Zv99th6jbwAz/wAz/w/y5e3yy5/w7fw0JvB/PI1/fFw8DfD+8Vty7FGT/O68PFKLP5PNFeufRNCjg5AVdKbc7wkx3JZ22TBJqVs/DiYWrZJPKvE8+myOdCNw9dPj6Sl1nXNGEkwJzPM7Y0Z+Okdjj7zxs/GifgHnO9zPHzOD4gX+FURuCb9lwsrJkLjTyIhXFK1OAk10WDn8e1fZhmXe3wCQAtOxW0rKRrnD6JAqdwxCutNd5JH8s/rWl2jaERkMeptdadXfM68vx4HsZP0fjIWygir7GFsEVoBUAYB0fzr2owM7HDt5EPG94dz49e1YHNadrMIl9r20W+PAH/6FIbpmgtjY13+cBOwL+51OVENQL57a+v44Jjpk/AW115mu/X2Aci79a8OgH/2r4tcGast3yx4Q3or4+ckpZwZlDciHune95uApN/LX+lithracVKe77L66/gl04UZqY0dH5OvNryZhP3mHOgzxRH8bJoZpJDY3p+IrQXkfdrviqP51svy+/HDBMyo0drmLwOyKcYOWxR9nz5ED/Lo/nmkaDhJOkjJ1dLWlhB3idrHkcr0I05dqx1c7mMC14AtoWW+IIO1HEVwdFiq4Fj+ZubPbQsdNxL2l38/v/J3tp75fVpebfHF91J+XLvWJmelF/uHWuyk/LVfuDIk/HD1G3gB37gB/4w/wFCk3dK''')
objs = [b'<</Type/Catalog/Pages 2 0 R>>', b'<</Type/Pages/Count 3/Kids[4 0 R 6 0 R 9 0 R]>>', b'<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>']
stream = lambda d, extra=b'': b'<<' + extra + b'/Length %d>>stream\n' % len(d) + d + b'\nendstream'
page = lambda c, res: b'<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents %d 0 R/Resources<<%s>>>>' % (c, res)
say = lambda t: b'BT /F 12 Tf 60 700 Td (' + t + b') Tj ET'
objs += [page(5, b'/Font<</F 3 0 R>>'), stream(say(b'The first page is ordinary text and says good morning.')),
         page(7, b'/XObject<</I 8 0 R>>'), stream(b'q 480 0 0 80 50 600 cm /I Do Q'), stream(scan, b'/Type/XObject/Subtype/Image/Width 759/Height 127/BitsPerComponent 1/ColorSpace/DeviceGray/Filter/FlateDecode'),
         page(10, b'/Font<</F 3 0 R>>'), stream(say(b'The third page is ordinary text and closes the story.'))]
out, at = b'%PDF-1.7\n', []
for n, o in enumerate(objs, 1): at.append(len(out)); out += b'%d 0 obj\n' % n + o + b'\nendobj\n'
x = len(out); out += b'xref\n0 %d\n0000000000 65535 f \n' % (len(objs) + 1) + b''.join(b'%010d 00000 n \n' % a for a in at) + b'trailer<</Size %d/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF\n' % (len(objs) + 1, x)
open('scanmid.pdf', 'wb').write(out)
# ---- scripts: Gothic, which no voice of any system reads; Russian and Chinese, which another one may
goth = '\U00010330\U00010344\U00010344\U00010330 \U0001033f\U0001033d\U00010343\U00010330\U00010342 '
open('goth.txt', 'w', encoding='utf-8').write(goth * 8)
open('half.txt', 'w', encoding='utf-8').write('This is the first paragraph of an English text.\n\n' + goth * 8 + '\n\nThis is the end of it.')
open('zh.txt', 'w', encoding='utf-8').write('\u8fd9\u662f\u4e00\u4e2a\u4e2d\u6587\u53e5\u5b50\uff0c\u5e94\u8be5\u88ab\u6717\u8bfb\u51fa\u6765\u3002')
open('mix.txt', 'w', encoding='utf-8').write('This is the first paragraph of the English document.\n\n\u042d\u0442\u043e \u0440\u0443\u0441\u0441\u043a\u0438\u0439 \u0430\u0431\u0437\u0430\u0446 \u043f\u043e\u0441\u0440\u0435\u0434\u0438 \u0430\u043d\u0433\u043b\u0438\u0439\u0441\u043a\u043e\u0433\u043e \u0434\u043e\u043a\u0443\u043c\u0435\u043d\u0442\u0430.\n\nThis is the end.')
# ---- pictures with text on them: a scan in strips under a stamp, one in a letter, in Word, in a book, on a slide; a logo, a rule
import struct, zlib
W8 = 95; bits = zlib.decompress(scan); rows = [bits[i * W8:(i + 1) * W8] for i in range(127)]
def png(rows):
    c = lambda t, d: struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d))
    return b'\x89PNG\r\n\x1a\n' + c(b'IHDR', struct.pack('>IIBBBBB', 759, len(rows), 1, 0, 0, 0, 0)) + c(b'IDAT', zlib.compress(b''.join(b'\0' + r for r in rows))) + c(b'IEND', b'')
picture = png(rows)
def pictures(name, pages):
    # a page: lines of text (x, y, size, words) and strips of the scan (x, y, width, height, first row, rows)
    objs = [b'<</Type/Catalog/Pages 2 0 R>>', b'', b'<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>']; kids = []
    for text, strips in pages:
        n = len(objs); c = b''.join(b'BT %s/F %d Tf %d %d Td (%s) Tj ET\n' % (b'3 Tr ' * (z < 0), abs(z), x, y, t.encode()) for x, y, z, t in text) + b''.join(b'q %f 0 0 %f %f %f cm /I%d Do Q\n' % (w, h, x, y, i) for i, (x, y, w, h, *_) in enumerate(strips))
        kids.append(n + 2); objs.append(stream(c))
        objs.append(b'<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents %d 0 R/Resources<</Font<</F 3 0 R>>/XObject<<%s>>>>>>' % (n + 1, b''.join(b'/I%d %d 0 R' % (i, n + 3 + i) for i in range(len(strips)))))
        for *_, a, k in strips: objs.append(stream(zlib.compress(b''.join(rows[a:a + k])), b'/Type/XObject/Subtype/Image/Width 759/Height %d/BitsPerComponent 1/ColorSpace/DeviceGray/Filter/FlateDecode' % k))
    objs[1] = b'<</Type/Pages/Count %d/Kids[%s]>>' % (len(kids), b' '.join(b'%d 0 R' % k for k in kids))
    out, at = b'%PDF-1.7\n', []
    for n, o in enumerate(objs, 1): at.append(len(out)); out += b'%d 0 obj\n' % n + o + b'\nendobj\n'
    x = len(out); open(name, 'wb').write(out + b'xref\n0 %d\n0000000000 65535 f \n' % (len(objs) + 1) + b''.join(b'%010d 00000 n \n' % a for a in at) + b'trailer<</Size %d/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF\n' % (len(objs) + 1, x))
strips = [(20, 790 - 93 * (i + 1), 555, 93, 0, 127) for i in range(8)]
word = lambda n: [(60, 760 - 16 * i, 11, 'The letter goes on with one more ordinary line of words number %d here.' % i) for i in range(n)]
pictures('strips.pdf', [(word(3), []), ([(60, 815, 9, 'Case 1:24-cv-00512 Document 33 Filed 03/04/24 Page 2 of 3')], strips), (word(3), [])])
pictures('letter.pdf', [(word(14) + [(60, 300, 11, 'The end of the letter.')], [(60, 400, 480, 80, 0, 127), (60, 385, 480, 2, 0, 1), (500, 790, 20, 20, 0, 40)])])
pictures('head.pdf', [(word(4), [(400, 780, 120, 40, 0, 3)]) for _ in range(4)])
W, A, R = 'http://schemas.openxmlformats.org/wordprocessingml/2006/main', 'http://schemas.openxmlformats.org/drawingml/2006/main', 'http://schemas.openxmlformats.org/officeDocument/2006/relationships'
rels = lambda *r: '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' + ''.join(f'<Relationship Id="{i}" Type="{R}/{t}" Target="{x}"/>' for i, t, x in r) + '</Relationships>'
def drawing(data, cx=4800000, cy=800000): return f'<w:p><w:r><w:drawing><i:inline xmlns:i="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"><i:extent cx="{cx}" cy="{cy}"/><a:graphic><a:graphicData uri="x">{data}</a:graphicData></a:graphic></i:inline></w:drawing></w:r></w:p>'
with zipfile.ZipFile('pics.docx', 'w') as z:
    z.writestr('[Content_Types].xml', '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="png" ContentType="image/png"/></Types>')
    z.writestr('_rels/.rels', rels(('a', 'officeDocument', 'word/document.xml')))
    z.writestr('word/_rels/document.xml.rels', rels(('p', 'image', 'media/a.png'), ('b', 'image', 'media/b.png'), ('d', 'diagramData', 'diagrams/data1.xml')))
    z.writestr('word/media/a.png', picture); z.writestr('word/media/b.png', png(rows[:12]))
    z.writestr('word/diagrams/data1.xml', f'<d:dataModel xmlns:d="http://schemas.openxmlformats.org/drawingml/2006/diagram" xmlns:a="{A}"><d:ptLst><d:pt modelId="0" type="doc"/>' + ''.join(f'<d:pt modelId="{i}"><d:t><a:p><a:r><a:t>{t}</a:t></a:r></a:p></d:t></d:pt>' for i, t in ((1, 'Plan the work'), (2, 'Do the work'))) + '</d:ptLst></d:dataModel>')
    run = lambda t, up='': f'<w:r>{"<w:rPr><w:vertAlign w:val=%ssuperscript%s/></w:rPr>" % (chr(34), chr(34)) if up else ""}<w:t xml:space="preserve">{t}</w:t></w:r>'
    z.writestr('word/document.xml', f'<w:document xmlns:w="{W}" xmlns:a="{A}" xmlns:r="{R}" xmlns:m="http://schemas.openxmlformats.org/officeDocument/2006/math"><w:body><w:p>' + run('About 10') + run('6', 'up') + run(' people on an area') + run('2', 'up') + run(' of 5 m') + run('2', 'up') + run('.') + '</w:p>'
        + drawing('<pic:blipFill xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture"><a:blip r:embed="p"/></pic:blipFill>') + drawing('<pic:blipFill xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture"><a:blip r:embed="b"/></pic:blipFill>')
        + drawing('<d:relIds xmlns:d="http://schemas.openxmlformats.org/drawingml/2006/diagram" r:dm="d"/>') + '<w:p><m:oMath><m:r><m:t>x=</m:t></m:r><m:sSup><m:e><m:r><m:t>10</m:t></m:r></m:e><m:sup><m:r><m:t>6</m:t></m:r></m:sup></m:sSup></m:oMath></w:p><w:p><w:r><w:t>The last line.</w:t></w:r></w:p></w:body></w:document>')
# a picture beside a page, and one inside a book as books have them
open('beside.png', 'wb').write(picture); open('beside.html', 'w').write('<body><p>Before.</p><p><img src="beside.png"></p><p>After.</p></body>')
with zipfile.ZipFile('beside.epub', 'w') as z:
    z.writestr('mimetype', 'application/epub+zip'); z.writestr('OEBPS/img/p.png', picture)
    z.writestr('META-INF/container.xml', '<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0"><rootfiles><rootfile full-path="OEBPS/c.opf" media-type="application/oebps-package+xml"/></rootfiles></container>')
    z.writestr('OEBPS/c.opf', '<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="i"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>B</dc:title><dc:identifier id="i">x</dc:identifier><dc:language>en</dc:language></metadata><manifest><item id="a" href="t/a.xhtml" media-type="application/xhtml+xml"/><item id="p" href="img/p.png" media-type="image/png"/></manifest><spine><itemref idref="a"/></spine></package>')
    z.writestr('OEBPS/t/a.xhtml', '<html xmlns="http://www.w3.org/1999/xhtml"><body><h1>One</h1><p>Before.</p><p><img src="../img/p.png"/></p><p>After.</p></body></html>')
with zipfile.ZipFile('hidden.pptx', 'w') as z:
    P = 'http://schemas.openxmlformats.org/presentationml/2006/main'; n = (1, 2, 3)
    z.writestr('[Content_Types].xml', '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"/>'); z.writestr('_rels/.rels', rels(('a', 'officeDocument', 'ppt/presentation.xml')))
    z.writestr('ppt/_rels/presentation.xml.rels', rels(*((f's{i}', 'slide', f'slides/slide{i}.xml') for i in n)))
    z.writestr('ppt/presentation.xml', f'<p:presentation xmlns:p="{P}" xmlns:r="{R}"><p:sldIdLst>' + ''.join(f'<p:sldId id="{255 + i}" r:id="s{i}"/>' for i in n) + '</p:sldIdLst><p:sldSz cx="9144000" cy="6858000"/></p:presentation>')
    for i in n: z.writestr(f'ppt/slides/slide{i}.xml', f'<p:sld xmlns:p="{P}" xmlns:a="{A}"{" show=%s0%s" % (chr(34), chr(34)) if i == 2 else ""}><p:cSld><p:spTree><p:sp><p:nvSpPr><p:cNvPr id="2" name="x"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="5000000" cy="900000"/></a:xfrm></p:spPr><p:txBody><a:bodyPr/><a:p><a:r><a:t>Words of slide number {i}</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>')
data = 'data:image/png;base64,' + base64.b64encode(picture).decode()
epub('pics.epub', [f'<h1>One</h1><p>Before it.</p><p><img src="{data}" alt=""/></p><p>After it.</p>', '<h1>Two</h1><p>He had 10<sup>6</sup> reasons.</p>'])
open('raised.html', 'w', encoding='utf-8').write('<body><p>About 10<sup>6</sup> people, 10<sup>-6</sup> m, area<sup>2</sup>, 5 m<sup>2</sup>, 10<sub>2</sub>.</p><p>A note<sup>1</sup> and another<sup>2</sup>, 5<sup>1</sup>/<sub>2</sub> cups on the 5<sup>th</sup>.</p>'
    '<math><msup><mn>10</mn><mn>6</mn></msup></math><p><img src="gone.png" width="400" height="300"><img src="dot.gif" width="1" height="1"></p></body>')
open('sjis.txt', 'wb').write('これは日本語の文章です。きょうは天気がいいので、散歩に行きます。\r\n漢字とカタカナもあります。\r\n'.encode('cp932'))
open('body.fb2', 'w', encoding='utf-8').write(fb % ('<body><title><p>K</p></title>' + ''.join(f'<section><title><p>Part {i}</p></title><p>Story number {i} goes here.</p></section>' for i in range(1, 4)) + '</body>'))
# another picture at the same place of each page; a whole scan with a hidden stamp; a line of text as a small picture; one picture for each line
rows += [b'\0' * (20 * i + 20) + b'\xff' * (W8 - 20 * i - 20) for i in range(3) for _ in range(8)]
pictures('tables.pdf', [(word(4), [(400, 700, 120, 60, 127 + 8 * i, 8)]) for i in range(3)])
pictures('stamp.pdf', [([(60, 815, -9, 'Received by the registry on the third of March, number 12345')], strips)])
pictures('small.pdf', [(word(14), [(60, 300, 100, 17, 0, 127)])])
pictures('lines.pdf', [([(60, 815, 9, 'Page of thin lines')], [(60, 700 - 12 * i, 150, 6.9, (28, 79)[i % 2], 35) for i in range(16)])])
with zipfile.ZipFile('lost.docx', 'w') as z:
    src = zipfile.ZipFile('pics.docx')
    for n in src.namelist():
        if n.endswith('document.xml.rels'): z.writestr(n, rels(('e', 'image', 'media/e.emf'), ('w', 'image', 'media/w.wmf'), ('s', 'image', 'media/s.svg'), ('k', 'image', 'media/k.png'), ('t', 'image', 'media/t.emf')))
        elif n.startswith('_') or n.startswith('['): z.writestr(n, src.read(n))
    for n in ('e.emf', 'w.wmf', 's.svg', 'k.png', 't.emf'): z.writestr('word/media/' + n, b'broken ' + n.encode())
    pic = lambda i, *size: drawing(f'<pic:blipFill xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture"><a:blip r:embed="{i}"/></pic:blipFill>', *size)
    z.writestr('word/document.xml', f'<w:document xmlns:w="{W}" xmlns:a="{A}" xmlns:r="{R}"><w:body><w:p><w:r><w:t>Before the pictures.</w:t></w:r></w:p>' + pic('e') + pic('w') + pic('s') + pic('k') + pic('gone') + pic('t', 127000, 127000) + '</w:body></w:document>')
with zipfile.ZipFile('lost.epub', 'w') as z:
    src = zipfile.ZipFile('beside.epub')
    for n in src.namelist():
        if not n.endswith('p.png'): z.writestr(n, src.read(n))
open('marks.html', 'w', encoding='utf-8').write('<body><p>A first note<sup>1</sup>, then \u03c0(r+1)<sup>2</sup> and 1024<sup>2</sup> tiles and this<sup>5</sup> again<sup>4</sup>.</p></body>')
pdf('marks.pdf', [[(60, 700, 12, 'The first note'), (137, 705, 7, '1'), (142, 700, 12, 'and 1024'), (192, 705, 7, '2'), (197, 700, 12, 'tiles here.')]])
for i, w in enumerate(('\u0411\u0410\u0413\u0414\u0410\u0414', '\u0418\u0417\u0411\u0410', '\u0414\u0415\u0416\u0410')): open(f'cap{i}.txt', 'wb').write(w.encode('cp1251'))
open('ru1251.txt', 'wb').write('Сегодня хорошая погода, мы идём гулять.'.encode('cp1251'))
E

echo "== what is read"
reads tales.pdf
has tales.pdf "Chapter one"; has tales.pdf "he never once complained about the cold wind"; has tales.pdf "The boats came home before the storm."
hasnt tales.pdf "HARBOUR TALES"; hasnt tales.pdf "- 1"; hasnt tales.pdf "nobody wants to hear"
[ "$(grep -c '^== Chapter' tales.pdf.said)" = 2 ] || { cat tales.pdf.said; fail "two chapters in the PDF"; }; echo "ok   chapters of a PDF"
reads page.html; has page.html "Flour and water make a dough. Area: 5 m²."; has page.html "Bread at home"
for x in codeword Shop "hidden words" Cookies color; do hasnt page.html "$x"; done
reads film.srt; has film.srt "Where were you last night?"; has film.srt "At the harbour."; hasnt film.srt "slams"; hasnt film.srt "00:"
reads book.epub; [ "$(grep -c '^== The ' book.epub.said)" = 3 ] || { cat book.epub.said; fail "three chapters"; }; echo "ok   chapters of a book"
reads kniga.fb2; has kniga.fb2 "== Глава 1"; has kniga.fb2 "Дом стоял у реки."; hasnt kniga.fb2 "Сноска"
"$BIN" convert old.txt --to docx > /dev/null && reads old.docx && has old.docx "never learned to read the time"
reads old.txt; has old.txt "the tower were being painted by two old men who had never learned"; [ "$(grep -c '^== CHAPTER' old.txt.said)" = 2 ] || fail "chapters of a text"
for f in empty.txt emoji.txt junk.pdf junk.epub; do refused speak --text "$f"; done
refused speak nothere.txt; refused speak short.txt --speed 9; refused speak short.txt --to exe; refused speak short.txt --lang klingon; refused speak

echo "== nothing goes missing without a word"
story="1 Story number 1 goes here. 2 Story number 2 goes here. 3 Story number 3 goes here. 4 Story number 4 goes here. 5 Story number 5 goes here."
for f in num.epub num.md num.html; do same $f "$story 6 Story number 6 goes here. 7 Story number 7 goes here."; left $f ""; done
same num.fb2 "K $story"; left num.fb2 ""
same last.epub "One First. 1984 The year it happened. Notes Real text of the last chapter."; left last.epub ""
same marked.epub "One He left at noon. Two She stayed."; left marked.epub "Left out: notes (5 words), 1 mark of a note"
same form.html "Before. All the words in the form. Name Table of prices Tea, 2. Figure 2 and in Table 14, see section 3. if a < b and c > d then"; left form.html "Left out: form fields and buttons (1 word)"
reads two.html; has two.html "The first piece is here."; has two.html "The second piece is here as well."; grep -q "hidden text (4 words)" two.html.left || fail "hidden words aren't mentioned"
same again.srt "No. No. if 3 < 5 and 7 > 6 then go"; left again.srt "Left out: descriptions of sounds (2 words)"
reads contract.pdf; has contract.pdf "1. The boat is sold as seen and no warranty is given."; has contract.pdf "2. Late payment costs two percent for every month."; has contract.pdf "Signature of the buyer:"; left contract.pdf ""
reads totals.pdf; for x in 250 17 1984; do has totals.pdf "$x"; done; left totals.pdf ""
grep -q "notes (.* words)" tales.pdf.left && grep -q "page headers" tales.pdf.left || { cat tales.pdf.left; fail "the PDF's notes and headers aren't mentioned"; }; echo "ok   $(tr -d '\r' < tales.pdf.left)"
grep -q "notes" kniga.fb2.left || fail "the notes of the book aren't mentioned"
reads scanmid.pdf; has scanmid.pdf "The first page is ordinary text"; has scanmid.pdf "The third page is ordinary text"
if grep -qi "scanned page says that the harbour" scanmid.pdf.said; then echo "ok   the scanned page between them is read"
else grep -qi "page\|picture without" scanmid.pdf.left || { cat scanmid.pdf.said scanmid.pdf.left; fail "a scanned page is lost without a word"; }; echo "ok   no text recognition here: $(tr -d '\r' < scanmid.pdf.left)"; fi
# text on a picture is read, or it is said that there is one nobody could read
sees() { reads "$1"; if grep -qi "scanned page says that the harbour" "$1.said"; then echo "ok   $1: the picture is read"; else grep -q "$2" "$1.left" || { cat "$1.said" "$1.left"; fail "a picture in $1 is lost without a word"; }; echo "ok   $1: $(tr -d '\r' < "$1.left")"; fi; }
sees strips.pdf "part.* of 1 page"; has strips.pdf "Case 1:24-cv-00512 Document 33"
n="$(grep -ci "scanned page says" strips.pdf.said || true)"; [ "$n" = 0 ] || [ "$n" = 8 ] || fail "$n of 8 strips of a scan are read"
for x in tables.pdf:3; do reads "${x%:*}"; [ "$(grep -c "${x#*:} pictures without readable text" "${x%:*}.left")" = 1 ] || { cat "${x%:*}.said" "${x%:*}.left"; fail "${x%:*} has ${x#*:} different pictures"; }; echo "ok   ${x%:*}: other pictures at the same place count"; done
sees stamp.pdf "part of 1 page\|1 page without"; sees small.pdf "1 picture without readable text"
reads lines.pdf; n=$(tr -s ' \r' '\n\n' < lines.pdf.said | grep -c "scanned\|harbour")
[ "$n" -ge 14 ] || { cat lines.pdf.said lines.pdf.left; fail "only $n of 16 lines, each a picture of its own, are read"; }; echo "ok   lines.pdf: $n of 16 lines that are pictures"
same lost.docx "Before the pictures."; left lost.docx "Left out: 5 pictures without readable text"
same lost.epub "One Before. After."; left lost.epub "Left out: 1 picture without readable text"
same marks.html "A first note, then π(r+1)² and 1024² tiles and this again."; left marks.html "Left out: 3 marks of notes"
same marks.pdf "The first note and 1024² tiles here."; left marks.pdf "Left out: 1 mark of a note"
for x in 0:БАГДАД 1:ИЗБА 2:ДЕЖА; do same cap${x%:*}.txt "${x#*:}"; done
sees letter.pdf "1 picture without readable text"; has letter.pdf "The end of the letter."; if grep -q "picture" letter.pdf.left; then [ "$(grep -c "1 picture " letter.pdf.left)" = 1 ] || fail "a logo and a rule count as pictures"; fi
reads head.pdf; grep -q "1 picture without readable text" head.pdf.left || { cat head.pdf.left; fail "a letterhead on four pages is one picture"; }; echo "ok   a letterhead counts once"
sees pics.docx "2 pictures without readable text"; grep -Eq "pictures? without readable text" pics.docx.left || fail "an unreadable picture in Word isn't mentioned"
has pics.docx "Plan the work"; has pics.docx "Do the work"; has pics.docx "The last line."
has pics.docx "About 10⁶ people on an area² of 5 m²."; has pics.docx "x=10⁶"
for f in beside.html beside.epub; do sees $f "1 picture without readable text"; has $f "After."; done
sees pics.epub "1 picture without readable text"; has pics.epub "He had 10⁶ reasons."
same hidden.pptx "Words of slide number 1 Words of slide number 3"; left hidden.pptx "Left out: 1 hidden slide"
same raised.html "About 10⁶ people, 10⁻⁶ m, area², 5 m², 10₂. A note and another, 5 1/2 cups on the 5th. 10⁶"; left raised.html "Left out: 1 picture without readable text, 2 marks of notes"
same body.fb2 "K Part 1 Story number 1 goes here. Part 2 Story number 2 goes here. Part 3 Story number 3 goes here."; [ "$(grep -c '^== Part' body.fb2.said)" = 3 ] || { cat body.fb2.said; fail "chapters of a book whose title stands in its text"; }; echo "ok   three chapters under the title of the book"
reads sjis.txt; has sjis.txt "これは日本語の文章です。"; reads ru1251.txt; has ru1251.txt "Сегодня хорошая погода, мы идём гулять."

echo "== every word once, whatever the size of the pieces"
for n in 40 200 900; do
  "$BIN" speak --cuts $n long.txt > "cuts$n" || fail "cuts $n"
  "$PY" - long.txt "cuts$n" "$n" <<'E'
import sys
a = open(sys.argv[1], encoding='utf-8').read().replace('\u00a0', ' ').split(); L = [l for l in open(sys.argv[2], encoding='utf-8') if not l.startswith('== ')]
b = ' '.join(L).split()
sys.exit(0 if [x for x in a if x[0] == 'w'] == [x for x in b if x[0] == 'w'] and max(len(l) for l in L) <= int(sys.argv[3]) + 5 else 'words lost, repeated or pieces too long')
E
  echo "ok   pieces of $n"
done
"$BIN" speak --cuts 200 nospace.txt | "$PY" -c 'import sys; d=sys.stdin.read(); sys.exit(0 if d.count("a") >= 20000 and max(map(len, d.split("\n"))) <= 205 else 1)' || fail "a word without end"
echo "ok   a word without end"

echo "== numbers, dates and shortened words for the downloaded voices"
cat > n.txt <<< 'On 14 March 1987 Dr. Smith paid $25.50 at 7:30.'
"$BIN" speak --words --lang en n.txt > n.said || fail "words"
grep -qi "nineteen eighty.seven" n.said && grep -qi "doctor smith" n.said && ! grep -q "[0-9]" n.said || { cat n.said; fail "numbers in words"; }
echo "ok   $(tail -1 n.said)"
for l in en ru az; do
  tr -d '\r' < "$HERE/sound-numbers.txt" | sed -n "/^# $l\$/,/^# ..\$/p" | grep -v '^#' > table; cut -f1 table > "table.txt"; cut -f2 table > want
  "$BIN" speak --words --lang $l table.txt > said.log || fail "words in $l"
  tr -d '\r' < said.log | grep . | grep -v '^== ' | grep -v '^  ' > said || true
  diff want said > differ || { cat differ; fail "amounts, dates and numbers in $l"; }
  echo "ok   $l: $(wc -l < want | tr -d ' ') lines of amounts, dates, numbers and units"
done

DUR() { ffprobe -v error -show_entries format=duration -of csv=p=0 "$1" | tr -d '\r' | cut -d. -f1; }
if ! "$BIN" speak --voices --lang en > voices.log 2>&1 || ! tr -d '\r' < voices.log | grep . | grep -v "to download" > own.log; then
  echo "skip the sound files: no voice here"; refused speak short.txt
else
  echo "== sound files"
  V="$(head -1 own.log | sed 's/   *.*//')"; echo "     voice: $V"
  cp short.txt before
  run speak short.txt --lang en --voice "$V" --to wav; there short.wav
  "$PY" - short.wav <<'E' || fail "a WAV with speech in it"
import sys, wave, array
w = wave.open(sys.argv[1]); d = array.array('h', w.readframes(w.getnframes())); s = len(d) / w.getframerate() / w.getnchannels()
print('     %.1f s, peak %d' % (s, max(map(abs, d)))); sys.exit(0 if 3 < s < 15 and max(map(abs, d)) > 2000 else 1)
E
  run speak "./-odd name; \$(touch pwned) \`x\`.txt" --lang en --voice "$V" --to wav
  [ ! -e pwned ] && [ -s "-odd name; \$(touch pwned) \`x\`.wav" ] || { ls; fail "odd name"; }
  "$PY" -c 'import wave,glob; w=wave.open(glob.glob("*odd*.wav")[0]); s=w.getnframes()/w.getframerate(); print("ok   text that looks like orders: %.1f s" % s); assert s < 30'
  refused speak short.txt --voice nobody
  echo "== scripts the voice can't read"
  refused speak goth.txt --lang en --voice "$V" --to wav; [ ! -e goth.wav ] || fail "a file with nothing in it"
  run speak half.txt --lang en --voice "$V" --to wav; grep -qi "left out\|not read\|couldn't read" run.log || { cat run.log; fail "words no voice can read are lost without a word"; }; echo "ok   $(tr -d '\r' < run.log | grep -i "left out\|not read\|couldn't read" | tail -1 | cut -c1-200)"
  for f in zh mix; do
    if "$BIN" speak $f.txt --lang en --voice "$V" --to wav > run.log 2>&1; then
      "$PY" - $f.wav <<'E' || { cat run.log; fail "$f.txt gave a silent file"; }
import array, sys, wave
w = wave.open(sys.argv[1]); d = array.array('h', w.readframes(w.getnframes())); sys.exit(0 if len(d) and max(map(abs, d)) > 2000 else 1)
E
      echo "ok   $f.txt: $(tr -d '\r' < run.log | grep . | tail -1 | cut -c1-200)"
    else [ $f = zh ] && [ ! -e zh.wav ] || { cat run.log; fail "$f.txt"; }; echo "ok   zh.txt is refused: $(tail -1 run.log | cut -c1-120)"; fi
  done
  D="$("$BIN" speak --voices | tr -d '\r' | grep "to download" | head -1 | sed 's/   *.*//' || true)"
  if [ -n "$D" ]; then
    refused speak short.txt --voice "$D" --to wav; grep -qi "download" out.log || fail "the download isn't named"
    [ -z "$(find "$W/appdata" -name '*.onnx' -o -name '*.part' 2> /dev/null)" ] || fail "something was downloaded without a yes"; echo "ok   no download without a yes"
  fi

  echo "== files with the same name, files of others, a killed reading"
  mkdir both; printf 'The first of two files.' > both/a.txt; printf 'The first of two files.' > both/a.md
  "$BIN" speak both/a.txt --lang en --voice "$V" --to wav > one.log 2>&1 & P1=$!; "$BIN" speak both/a.md --lang en --voice "$V" --to wav > two.log 2>&1 & P2=$!
  wait $P1 && wait $P2 || { cat one.log two.log; fail "two at once"; }
  [ "$(find both -name '*.wav' -size +10k | wc -l | tr -d ' ')" = 2 ] || { ls -la both; fail "two at once wrote over each other"; }; echo "ok   two at once: two files"
  "$BIN" speak long.txt --lang en --voice "$V" --to wav > kill.log 2>&1 & P=$!
  for _ in $(seq 60); do [ -n "$(find . -name '.convertino-*')" ] && break; sleep .5; done; sleep 1
  [ -n "$(find . -name '.convertino-*')" ] && [ ! -e long.wav ] || { ls -la; fail "a half-made file under its final name"; }
  kill -9 $P; wait $P 2> /dev/null || true; sleep 1; [ ! -e long.wav ] || fail "a killed reading left a broken file"
  echo mine > .convertino-mine.part; echo mine > short.wav.part
  run speak both/a.txt --lang en --voice "$V" --to wav
  [ "$(find . -name '.convertino-*' | tr '\n' ' ')" = "./.convertino-mine.part " ] && [ -s short.wav.part ] || { ls -la; fail "cleaning up after a killed reading"; }; rm .convertino-mine.part short.wav.part
  echo "ok   a killed reading leaves nothing behind, files of others stay"
  cmp -s short.txt before || fail "the original changed"
  case "$(uname -s)" in MINGW*|MSYS*) ;; *)
    cp long.txt stop.txt
    "$PY" - "$BIN" "$V" <<'E' || fail "stopping half-way"
import os, signal, subprocess, sys, time
was = set(os.listdir('.')) | {'stop.log'}
p = subprocess.Popen([sys.argv[1], 'speak', 'stop.txt', '--lang', 'en', '--voice', sys.argv[2], '--to', 'wav'], stdout=open('stop.log', 'w'), stderr=subprocess.STDOUT, preexec_fn=lambda: signal.signal(signal.SIGINT, signal.SIG_DFL))
for _ in range(60):
    time.sleep(.2)
    if any(f.startswith('.convertino-') for f in os.listdir('.')) or p.poll() is not None: break
p.send_signal(signal.SIGINT); code = p.wait(30); left = set(os.listdir('.')) - was
print('ok   stopped half-way, nothing left' if code == 130 and not left else f'exit {code}, left {left}'); sys.exit(0 if code == 130 and not left else 1)
E
  esac
  case "$(uname -s)" in MINGW*|MSYS*) ;; *)
    # the note of one that still works says a wrong time and a number nobody has, as after a change of the clock or from a container
    cp long.txt held.txt; "$BIN" speak held.txt --lang en --voice "$V" --to wav > held.log 2>&1 & P=$!
    for _ in $(seq 100); do n="$(ls "$W/appdata/unfinished" 2> /dev/null | head -1)"; [ -n "$n" ] && ls -A | grep -q '^\.convertino-' && break; sleep .1; done
    [ -n "$n" ] && kill -0 $P || { cat held.log; fail "no note about unfinished work"; }
    "$PY" -c 'import sys; f = open(sys.argv[1], "r+"); l = f.read().split("\n"); l[0] = "4999999"; l[1] = "1"; f.seek(0); f.truncate(); f.write("\n".join(l))' "$W/appdata/unfinished/$n"
    run speak short.txt --lang en --voice "$V" --to wav; rm -f "short (2).wav"
    ls -A | grep -q '^\.convertino-' && kill -0 $P || { cat held.log; fail "a second one took the first one's unfinished file"; }
    kill -9 $P; wait $P 2> /dev/null || true; run speak short.txt --lang en --voice "$V" --to wav; rm -f "short (2).wav"
    ! ls -A | grep -q '^\.convertino-' || fail "what a killed one left isn't cleared away"; echo "ok   the file of one that still works is left alone, that of a killed one goes" ;;
  esac
  if command -v ffmpeg > /dev/null && command -v ffprobe > /dev/null; then
    for f in mp3 m4a opus; do run speak short.txt --lang en --voice "$V" --to $f; there short.$f; d="$(DUR short.$f)"; [ "$d" -ge 3 ] && [ "$d" -le 15 ] || fail "$f lasts $d"; done
    run speak short.txt --lang en --voice "$V" --to mp3 --speed 2; there "short (2).mp3"
    [ "$(DUR "short (2).mp3")" -lt "$(DUR short.mp3)" ] || fail "speed"; echo "ok   twice as fast is shorter"
    run speak book.epub --voice "$V" --to m4b; there book.m4b
    ffprobe -v error -show_chapters -of json book.m4b | "$PY" -c '
import json, sys
c = json.load(sys.stdin)["chapters"]; t = [x["tags"]["title"] for x in c]; print("     ", t)
sys.exit(0 if t == ["The river", "The bridge", "The road"] and all(float(a["end_time"]) <= float(b["start_time"]) + .01 for a, b in zip(c, c[1:])) and all(float(x["end_time"]) - float(x["start_time"]) > 1 for x in c) else 1)' || fail "chapter marks"
    echo "ok   chapter marks"
    run speak book.epub --voice "$V" --to opus; there book.opus
    for f in book.m4b book.opus; do ffprobe -v error -show_chapters -of csv=p=0 $f | tr -d '\r' | cut -d, -f4 > $f.at; done
    "$PY" -c 'a, b = ([float(x) for x in open(f)] for f in ("book.m4b.at", "book.opus.at")); print("     ", a, b); assert len(a) == len(b) == 3 and all(abs(x - y) < .15 for x, y in zip(a, b))' || fail "chapter marks of OPUS"; echo "ok   the same marks in OPUS"
    cp book.epub mybook.epub; echo mine > mybook.m4b.part
    CONVERTINO_FAULT=marks "$BIN" speak mybook.epub --voice "$V" --to m4b > run.log 2>&1 || { cat run.log; fail "marks that can't be written"; }
    there mybook.m4b; grep -q "chapter marks couldn't be written" run.log || { cat run.log; fail "nothing said about the marks"; }; [ "$(DUR mybook.m4b)" = "$(DUR book.m4b)" ] || fail "sound lost with the marks"
    [ "$(cat mybook.m4b.part)" = mine ] || fail "somebody's own .part file"; rm mybook.m4b.part; echo "ok   the sound stays when the marks can't be written, and so does the user's own mybook.m4b.part"
    run speak book.epub --voice "$V" --to mp3 --split; n="$(find . -name '*.mp3' -path '*/*/*' | wc -l | tr -d ' ')"
    [ "$n" = 3 ] || { find .; fail "a file for each chapter: $n"; }; echo "ok   a file for each chapter"
  else echo "skip mp3, m4a, opus, m4b: no ffmpeg"; fi
fi
[ -z "$(find . -name '*.part*' -o -name '*.tmp')" ] || fail "leftovers"

echo "== recorder (made-up pictures)"
"$BIN" record-selftest rec steps > steps.log 2>&1 && ! grep -q "^FAIL" steps.log || { cat steps.log; fail "steps of a recording"; }
grep -q "computer sound are on" steps.log && grep -q "neither is remembered" steps.log || fail "what the bar says about sound"
echo "ok   $(grep -c '^PASS' steps.log) steps: cards on small screens, sound off each time and shown while on, shortcut in the countdown, countdown, pause, stop, Esc, cancel, places of the bar"
modes=""; command -v ffmpeg > /dev/null && command -v ffprobe > /dev/null && modes="x gif sound"
case "$(uname -s)" in MINGW*|MSYS*) modes="$modes builtin builtin-sound" ;; esac
for m in $modes; do
  a="$(echo "$m" | tr '-' ' ')"; [ "$m" = x ] && a=""; rm -rf rec
  # shellcheck disable=SC2086
  "$BIN" record-selftest rec $a > rec.log 2>&1 || { cat rec.log; fail "recording $m"; }
  f="$(find rec -name '*.mp4' -o -name '*.gif' | head -1)"; [ -s "$f" ] || { cat rec.log; ls -R rec; fail "no recording: $m"; }
  command -v ffmpeg > /dev/null && command -v ffprobe > /dev/null || { echo "ok   $m"; continue; }
  ffmpeg -v error -i "$f" -vf "crop=iw/2:ih/2:iw/2:ih/2,scale=8:8" -f rawvideo -pix_fmt rgb24 - > px || fail "$m can't be read"
  "$PY" - "$m" "$(ffprobe -v error -show_entries format=duration -of csv=p=0 "$f" | tr -d '\r')" <<'E' || { cat rec.log; fail "recording $m"; }
import sys
m, long_ = sys.argv[1], float(sys.argv[2]); d = open('px', 'rb').read(); n = len(d) // 192
seen = []
for i in range(n):
    r, g, b = d[i * 192 + 96:i * 192 + 99]
    c = 'red' if r > 200 > 90 > g + b else 'green' if g > 200 > 90 > r + b else 'blue' if b > 200 > 90 > r + g else f'?{r},{g},{b}'
    if not seen or seen[-1] != c: seen.append(c)
fps = n / long_
print(f'ok   {m}: {n} pictures in {long_:.2f} s, {" ".join(seen)}')
sys.exit(0 if seen == ['red', 'green', 'blue'] and 2.7 < long_ < 3.5 and (12 < fps < 18 if m == 'gif' else 29 < fps < 31) else 1)
E
  case "$m" in *sound) [ "$(ffprobe -v error -select_streams a -show_entries stream=codec_name -of csv=p=0 "$f" | tr -d '\r')" = aac ] || fail "sound of $m"; echo "ok   $m has sound" ;; esac
done
if [ -n "$modes" ]; then rm -rf rec; "$BIN" record-selftest rec discard > rec.log 2>&1 || { cat rec.log; fail discard; }; [ -z "$(find rec -type f)" ] || { ls -R rec; fail "a discarded recording left files"; }; echo "ok   discarded leaves nothing"; fi
if [ -n "$modes" ]; then
  rm -rf rec; CONVERTINO_FAULT=join "$BIN" record-selftest rec sound > rec.log 2>&1 || { cat rec.log; fail "a recording that can't be joined"; }
  v="$(find rec -name '*.mp4')"; a="$(find rec -name '*.wav')"; [ -s "$v" ] && [ -s "$a" ] && [ "$(find rec -type f | wc -l | tr -d ' ')" = 2 ] || { cat rec.log; ls -R rec; fail "picture and sound of a recording that can't be joined"; }
  ffmpeg -v error -xerror -i "$v" -f null - && [ "$(DUR "$v")" -ge 2 ] && [ "$(DUR "$a")" -ge 2 ] || fail "what is kept doesn't play"
  grep -q "both are kept in .*$(basename "$v") and $(basename "$a")" rec.log || { cat rec.log; fail "nobody is told where they are"; }; echo "ok   can't be joined: picture and sound are kept, and it says where"
  rm -rf rec; "$BIN" record-selftest rec sound hang > hang.log 2>&1 & P=$!
  for _ in $(seq 60); do grep -q recording hang.log && break; sleep .5; done; sleep 4
  kill -9 $P; wait $P 2> /dev/null || true; sleep 1
  [ -z "$(find rec -name '*.mp4' ! -name '*.part.mp4')" ] || fail "a killed recording can't be finished"
  case "$(uname -s)" in MINGW*|MSYS*) ;; *)
    [ -z "$(find rec -type f -perm +077 2> /dev/null || find rec -type f -perm /077)" ] || { ls -la rec; fail "others can read the recording"; }
    for d in "$W/appdata/recordings" "$W/tmp/convertino"; do case "$(ls -ld "$d")" in drwx------*) ;; *) ls -ld "$d"; fail "others can look into $d" ;; esac; done; echo "ok   recordings and working files are their owner's alone" ;; esac
  mkdir others; echo mine > "rec/Holiday.part.mp4"
  "$BIN" record-selftest rec recover > rec.log 2>&1 || { cat rec.log; fail recover; }
  [ "$(cat rec/Holiday.part.mp4)" = mine ] && mv rec/Holiday.part.mp4 others/ || fail "somebody's own .part.mp4"
  grep -q "^card: A recording was recovered | .*\.mp4" rec.log || { cat rec.log; fail "no card for a recovered recording"; }
  f="$(find rec -name '*.mp4' | head -1)"; [ -s "$f" ] && [ "$(find rec -type f | wc -l | tr -d ' ')" = 1 ] || { ls -R rec; fail "recovering a killed recording"; }
  ffmpeg -v error -xerror -i "$f" -f null - || fail "a recovered recording doesn't play"
  [ "$(ffprobe -v error -show_entries stream=codec_type -of csv=p=0 "$f" | tr -d '\r' | sort | tr '\n' ' ')" = "audio video " ] || fail "a recovered recording lost its sound"
  echo "ok   a killed recording is kept: $(DUR "$f") s with sound"
fi
case "$(uname -s)" in MINGW*|MSYS*)
  rm -rf rec; "$BIN" record-selftest rec builtin hang 1920x1080 > hang.log 2>&1 & P=$!
  for _ in $(seq 60); do grep -q recording hang.log && break; sleep .5; done; sleep 4; kill -9 $P; wait $P 2> /dev/null || true; sleep 1
  was="$(find rec -type f -size +4k | wc -l | tr -d ' ')"; "$BIN" record-selftest rec recover > rec.log 2>&1 || { cat rec.log; fail recover; }
  if [ "$was" = 1 ]; then grep -q "^card: A recording" rec.log && [ "$(find rec -name '*.mp4' ! -name '*.part.mp4' | wc -l | tr -d ' ')" = 1 ] || { cat rec.log; ls -R rec; fail "a killed recording of the encoder in Windows"; }; echo "ok   without ffmpeg: $(tr -d '\r' < rec.log | cut -c1-120)"
  else echo "ok   without ffmpeg: nothing was on the disk yet"; fi ;;
esac
case "$(uname -s)" in MINGW*|MSYS*) ;; *)
  echo "== a recording by another program, as on a Mac (a stand-in: nothing is recorded and nobody is asked)"
  cat > standin.py <<'E'
import signal, sys, time
f = open(sys.argv[1], 'ab')
def end(*_): f.write(b'end'); f.close(); sys.exit(0)
if 'deaf' in sys.argv: signal.signal(signal.SIGINT, signal.SIG_IGN)
else: signal.signal(signal.SIGINT, end)
while True: time.sleep(.2)
E
  gone() { for _ in $(seq "$2"); do kill -0 "$1" 2> /dev/null || return 0; sleep 1; done; return 1; }
  begin() { "$BIN" record-selftest prog hang tool "$PY" standin.py {} "$@" > tool.log 2>&1 & P=$!; for _ in $(seq 60); do grep -q "^recording" tool.log && break; sleep .5; done; sleep 2; C="$(sed -n 's/^recording //p' tool.log)"; kill -0 "$C" || { cat tool.log; fail "the stand-in doesn't run"; }; }
  begin; kill -9 $P; wait $P 2> /dev/null || true; gone "$C" 5 || fail "it records on after the app is gone"; echo "ok   it ends with the app"
  begin deaf; kill -9 $P; wait $P 2> /dev/null || true; gone "$C" 45 || fail "one that doesn't listen records on"; echo "ok   even if it doesn't listen"
  # a program at a path of its own, so that it can be told from others; and two of the user's that only look at its file
  rm -rf prog; mkfifo nothing; "$BIN" record-selftest prog hang tool "$(command -v cp)" nothing {} > tool.log 2>&1 & P=$!
  for _ in $(seq 60); do grep -q "^recording" tool.log && break; sleep .5; done; sleep 2; C="$(sed -n 's/^recording //p' tool.log)"; kill -0 "$C" || { cat tool.log; fail "the stand-in doesn't run"; }
  F="$(ps -ww -o command= -p "$C" | sed 's/.*nothing //')"; case "$F" in *.part.mov) echo x > "$F" ;; *) fail "no file on its command line: $F" ;; esac; tail -f "$F" > /dev/null & O=$!; "$PY" -c 'import time; time.sleep(600)' "$F" & O2=$!
  L="$(ps -A -o pid= -o ppid= | awk -v c="$C" '$2 == c { print $1 }')"; kill -9 $P $L; wait $P 2> /dev/null || true; sleep 2; kill -0 "$C" || fail "the leftover ended by itself, so nothing was tested"
  "$BIN" record-selftest prog recover > rec.log 2>&1 || { cat rec.log; fail "recover"; }
  gone "$C" 2 || fail "a leftover records on after the next start"; kill -0 $O && kill -0 $O2 || fail "a stranger's program was ended"; kill -9 $O $O2; wait $O $O2 2> /dev/null || true
  echo "ok   the next start ends a leftover and nothing else"
  if command -v ffmpeg > /dev/null && command -v ffprobe > /dev/null; then
    set -- "$(command -v ffmpeg)" -v error -re -f lavfi -i testsrc=size=320x200:rate=30 -pix_fmt yuv420p -y -f mov {}
    rm -rf prog; "$BIN" record-selftest prog tool "$@" > tool.log 2>&1 || { cat tool.log; fail "pausing another program"; }
    f="$(find prog -type f)"; [ "$(printf '%s\n' "$f" | wc -l | tr -d ' ')" = 1 ] && [ "$(DUR "$f")" -ge 3 ] || { ls -la prog; cat tool.log; fail "joining the stretches"; }; echo "ok   two stretches in one file, $(DUR "$f") s"
    rm -rf prog; CONVERTINO_FAULT=join "$BIN" record-selftest prog tool "$@" > tool.log 2>&1 || { cat tool.log; fail "stretches that can't be joined"; }
    [ "$(find prog -name '*.mov' -size +1k | wc -l | tr -d ' ')" = 2 ] && grep -q "all are kept in" tool.log || { ls -la prog; cat tool.log; fail "stretches that can't be joined"; }; echo "ok   both are kept when they can't be joined"
    ffmpeg -v error -f lavfi -i testsrc=size=320x200:rate=30:duration=2 -pix_fmt yuv420p -y whole.mov
    # writes its file only when it is stopped: slowly, or for the first stretch something nobody can read
    cat > late.py <<'E'
import signal, sys, time
def end(*_):
    d = open('whole.mov', 'rb').read(); first = '-2.part' not in sys.argv[1]
    if sys.argv[2] == 'broken' and first: d = b'x' * 200000
    with open(sys.argv[1], 'ab') as f:
        for i in range(14 if sys.argv[2] == 'slow' and first else 1):
            if sys.argv[2] == 'slow' and first: f.write(d[len(d) * i // 14:len(d) * (i + 1) // 14]); f.flush(); time.sleep(1)
            else: f.write(d)
    sys.exit(0)
signal.signal(signal.SIGINT, end)
while True: time.sleep(.2)
E
    rm -rf prog; "$BIN" record-selftest prog tool "$PY" late.py {} slow > tool.log 2>&1 || { cat tool.log; fail "a stretch that takes long to finish"; }
    f="$(find prog -type f)"; [ "$(printf '%s\n' "$f" | wc -l | tr -d ' ')" = 1 ] && [ "$(DUR "$f")" -ge 3 ] && ! grep -q note= tool.log || { ls -la prog; cat tool.log; fail "a stretch that takes long to finish is missing"; }; echo "ok   a stretch that takes 14 s to finish is in the video: $(DUR "$f") s"
    rm -rf prog; "$BIN" record-selftest prog tool "$PY" late.py {} broken > tool.log 2>&1 || { cat tool.log; fail "a stretch nobody can read"; }
    f="$(find prog -name '*damaged*')"; [ "$(find prog -type f | wc -l | tr -d ' ')" = 2 ] && [ "$(wc -c < "$f" | tr -d ' ')" = 200000 ] && grep -q "Part 1 of 2 can't be read.*$(basename "$f" .mov | tr '()' '..')" tool.log || { ls -la prog; cat tool.log; fail "a stretch nobody can read is gone, or nobody is told"; }; echo "ok   $(sed -n 's/.*note=//p' tool.log | cut -c1-90)"
    rm -rf prog; "$BIN" record-selftest prog limit tool "$@" > tool.log 2>&1 && [ "$(DUR "$(find prog -type f)")" -le 6 ] || { cat tool.log; fail "the time limit"; }; echo "ok   it ends when its time is up"
  fi ;;
esac
if [ "$(uname -s)" = Darwin ]; then
  # only what it says of itself: recording would ask for a permission
  u="$(screencapture -h 2>&1 || true)"; for o in -v -V -g -R -C; do case "$u" in *"$o"*) ;; *) echo "NOTE: screencapture's help doesn't name $o" ;; esac; done
fi
echo "ALL OK"
