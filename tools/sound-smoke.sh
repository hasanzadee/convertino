#!/usr/bin/env bash
# Read aloud and the screen recorder, end to end. The recorder films made-up pictures: nothing on the screen is read.
#   tools/sound-smoke.sh <path to the convertino executable>
# Needs python3 (to build the samples). The sound files need a voice (Linux: espeak-ng), most formats ffmpeg: skipped without.
set -euo pipefail
export CONVERTINO_LANG=en CONVERTINO_MUTE=1 CONVERTINO_NO_OFFICE=1 PYTHONIOENCODING=utf-8 PYTHONUTF8=1
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
export CONVERTINO_APPDATA="$W/appdata" CONVERTINO_VIDEOS="$W/videos"; mkdir -p "$CONVERTINO_APPDATA" "$CONVERTINO_VIDEOS" "$W/w"
if command -v cygpath > /dev/null; then CONVERTINO_APPDATA="$(cygpath -w "$CONVERTINO_APPDATA")"; CONVERTINO_VIDEOS="$(cygpath -w "$CONVERTINO_VIDEOS")"; fi
cd "$W/w"
fail() { echo "FAIL: $*"; exit 1; }
run() { "$BIN" "$@" > run.log 2>&1 || { cat run.log; fail "$*"; }; }
refused() { if "$BIN" "$@" > out.log 2>&1; then cat out.log; fail "should have been refused: $*"; fi; grep -qi "unhandled\|   at Convertino" out.log && { cat out.log; fail "crashed: $*"; }; echo "ok   refused: $* ($(tail -1 out.log | cut -c1-90))"; }
there() { [ -s "$1" ] || { ls -la; fail "no $1"; }; echo "ok   $1"; }
reads() { "$BIN" speak --text "$1" > "$1.said" || { cat "$1.said"; fail "text of $1"; }; }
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
E

echo "== what is read"
reads tales.pdf
has tales.pdf "Chapter one"; has tales.pdf "he never once complained about the cold wind"; has tales.pdf "The boats came home before the storm."
hasnt tales.pdf "HARBOUR TALES"; hasnt tales.pdf "- 1"; hasnt tales.pdf "nobody wants to hear"
[ "$(grep -c '^== Chapter' tales.pdf.said)" = 2 ] || { cat tales.pdf.said; fail "two chapters in the PDF"; }; echo "ok   chapters of a PDF"
reads page.html; has page.html "Flour and water make a dough. Area: 5 m2."; has page.html "Bread at home"
for x in codeword Shop "hidden words" Cookies color; do hasnt page.html "$x"; done
reads film.srt; has film.srt "Where were you last night?"; has film.srt "At the harbour."; hasnt film.srt "slams"; hasnt film.srt "00:"
reads book.epub; [ "$(grep -c '^== The ' book.epub.said)" = 3 ] || { cat book.epub.said; fail "three chapters"; }; echo "ok   chapters of a book"
reads kniga.fb2; has kniga.fb2 "== Глава 1"; has kniga.fb2 "Дом стоял у реки."; hasnt kniga.fb2 "Сноска"
"$BIN" convert old.txt --to docx > /dev/null && reads old.docx && has old.docx "never learned to read the time"
reads old.txt; has old.txt "the tower were being painted by two old men who had never learned"; [ "$(grep -c '^== CHAPTER' old.txt.said)" = 2 ] || fail "chapters of a text"
for f in empty.txt emoji.txt junk.pdf junk.epub; do refused speak --text "$f"; done
refused speak nothere.txt; refused speak short.txt --speed 9; refused speak short.txt --to exe; refused speak short.txt --lang klingon; refused speak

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
  cmp -s short.txt before || fail "the original changed"
  case "$(uname -s)" in MINGW*|MSYS*) ;; *)
    cp long.txt stop.txt
    "$PY" - "$BIN" "$V" <<'E' || fail "stopping half-way"
import os, signal, subprocess, sys, time
was = set(os.listdir('.')) | {'stop.log'}
p = subprocess.Popen([sys.argv[1], 'speak', 'stop.txt', '--lang', 'en', '--voice', sys.argv[2], '--to', 'wav'], stdout=open('stop.log', 'w'), stderr=subprocess.STDOUT, preexec_fn=lambda: signal.signal(signal.SIGINT, signal.SIG_DFL))
for _ in range(60):
    time.sleep(.5)
    if os.path.exists('stop.wav') or p.poll() is not None: break
p.send_signal(signal.SIGINT); code = p.wait(30); left = set(os.listdir('.')) - was
print('ok   stopped half-way, nothing left' if code == 130 and not left else f'exit {code}, left {left}'); sys.exit(0 if code == 130 and not left else 1)
E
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
    run speak book.epub --voice "$V" --to mp3 --split; n="$(find . -name '*.mp3' -path '*/*/*' | wc -l | tr -d ' ')"
    [ "$n" = 3 ] || { find .; fail "a file for each chapter: $n"; }; echo "ok   a file for each chapter"
  else echo "skip mp3, m4a, opus, m4b: no ffmpeg"; fi
fi
[ -z "$(find . -name '*.part*' -o -name '*.tmp')" ] || fail "leftovers"

echo "== recorder (made-up pictures)"
"$BIN" record-selftest rec steps > steps.log 2>&1 && ! grep -q "^FAIL" steps.log || { cat steps.log; fail "steps of a recording"; }
echo "ok   $(grep -c '^PASS' steps.log) steps: countdown, pause, stop, Esc, cancel, places of the bar"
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
  rm -rf rec; "$BIN" record-selftest rec sound hang > hang.log 2>&1 & P=$!
  for _ in $(seq 60); do grep -q recording hang.log && break; sleep .5; done; sleep 4
  kill -9 $P; wait $P 2> /dev/null || true; sleep 1
  [ -z "$(find rec -name '*.mp4' ! -name '*.part.mp4')" ] || fail "a killed recording can't be finished"
  "$BIN" record-selftest rec recover > rec.log 2>&1 || { cat rec.log; fail recover; }
  f="$(find rec -name '*.mp4' | head -1)"; [ -s "$f" ] && [ "$(find rec -type f | wc -l | tr -d ' ')" = 1 ] || { ls -R rec; fail "recovering a killed recording"; }
  ffmpeg -v error -xerror -i "$f" -f null - || fail "a recovered recording doesn't play"
  [ "$(ffprobe -v error -show_entries stream=codec_type -of csv=p=0 "$f" | tr -d '\r' | sort | tr '\n' ' ')" = "audio video " ] || fail "a recovered recording lost its sound"
  echo "ok   a killed recording is kept: $(DUR "$f") s with sound"
fi
echo "ALL OK"
