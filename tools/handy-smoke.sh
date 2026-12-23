#!/usr/bin/env bash
# Batch rename, own petals, sending to a phone and plugins, end to end from the command line.
#   tools/handy-smoke.sh <path to the convertino executable>
# Needs python3. Works in a settings folder of its own; the web server only listens on 127.0.0.1.
set -euo pipefail
export CONVERTINO_LANG=en PYTHONIOENCODING=utf-8 PYTHONUTF8=1
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
HERE="$(cd "$(dirname "$0")/.." && pwd)"
W="$(mktemp -d)"; PID=
trap '[ -z "$PID" ] || kill $PID 2>/dev/null || true; rm -rf "$W"' EXIT
cd "$W"
native() { if command -v cygpath > /dev/null; then cygpath -m "$1"; else echo "$1"; fi; }
export CONVERTINO_APPDATA="$(native "$W")/settings"
fail() { echo "FAIL: $*"; exit 1; }
ok() { echo "ok   $*"; }
names() { ls "$1" | LC_ALL=C sort | tr '\n' ' '; }
is() { [ "$2" = "$3" ] || fail "$1: got [$2], wanted [$3]"; ok "$1"; }
no() { if "$@" > no.txt 2>&1; then cat no.txt; fail "should have refused: ${*:2}"; fi; }
PY="$(command -v python3 || command -v python)"

echo "== rename"
"$BIN" rename --selftest "$(native "$W")" | tr -d '\r' || fail "rename self-test"
mkdir r; for i in 1 2 10; do echo "$i" > "r/IMG_$i.JPG"; done
"$BIN" rename r/* --pattern 'Trip {n:3}' --ext-case lower --order name > /dev/null
is "without --apply nothing is renamed" "$(names r)" "IMG_1.JPG IMG_10.JPG IMG_2.JPG "
"$BIN" rename r/* --pattern 'Trip {n:3}' --ext-case lower --order name --apply > /dev/null
is "pattern, counter, extension case" "$(names r)" "Trip 001.jpg Trip 002.jpg Trip 003.jpg "
is "2 comes before 10" "$(cat 'r/Trip 003.jpg')" "10"
"$BIN" rename --undo > /dev/null
is "undo" "$(names r)" "IMG_1.JPG IMG_10.JPG IMG_2.JPG "
no "$BIN" rename --undo
no "$BIN" rename r/* --pattern same --apply;       is "two files, one name: nothing renamed" "$(names r)" "IMG_1.JPG IMG_10.JPG IMG_2.JPG "
no "$BIN" rename r/* --pattern 'a/{name}' --apply; is "a slash in the name" "$(names r)" "IMG_1.JPG IMG_10.JPG IMG_2.JPG "
no "$BIN" rename r/IMG_1.JPG --pattern IMG_2 --apply; is "a name that's taken" "$(names r)" "IMG_1.JPG IMG_10.JPG IMG_2.JPG "
"$BIN" rename r/* --find img_ --replace 'Şəkil ' --case lower --apply > /dev/null
is "find and replace, letter case" "$(names r)" "şəkil 1.JPG şəkil 10.JPG şəkil 2.JPG "
"$PY" - <<'E'
# a JPEG with nothing but EXIF DateTimeOriginal
import struct
date = b'2021:05:09 14:03:07\0'
tiff = b'II*\0' + struct.pack('<I', 8) + struct.pack('<HHHII', 1, 0x8769, 4, 1, 26) + struct.pack('<I', 0) + struct.pack('<HHHII', 1, 0x9003, 2, len(date), 44) + struct.pack('<I', 0) + date
app1 = b'Exif\0\0' + tiff
q = b'\xff\xdb\0\x43\0' + bytes([1] * 64)
sof = b'\xff\xc0\0\x0b\x08\0\x08\0\x08\x01\x01\x11\0'
dc = b'\xff\xc4\0\x14\0' + bytes([1] + [0] * 15) + b'\0'
ac = b'\xff\xc4\0\x14\x10' + bytes([1] + [0] * 15) + b'\0'
open('photo.jpg', 'wb').write(b'\xff\xd8\xff\xe1' + struct.pack('>H', len(app1) + 2) + app1 + q + sof + dc + ac + b'\xff\xda\0\x08\x01\x01\0\0\x3f\0\x3f\xff\xd9')
E
"$BIN" rename photo.jpg --pattern '{taken:yyyy-MM-dd HHmm} {name}' | tr -d '\r' | grep -q '2021-05-09 1403 photo.jpg' || fail "date taken"
ok "date taken from EXIF"

echo "== own petals"
echo hi > a.txt
first() { "$BIN" actions "$1" | tr -d '\r' | sed -n 's/^  convert: *//p' | awk '{print $1}'; }
"$BIN" petals text favourite zip > /dev/null;  is "a favourite leads" "$(first a.txt)" "zip"
"$BIN" petals text hide to-epub > /dev/null
if "$BIN" actions a.txt | grep -q to-epub; then fail "hidden petal shows"; fi; ok "a hidden petal is gone from the flower"
"$BIN" convert a.txt --to epub > /dev/null || fail "hidden petal from the command line"; ok "and still works from the command line"
ids="$("$BIN" petals text | tr -d '\r' | awk '$1 == "*" || $1 == "-" {print $2; next} {print $1}')"
for id in $ids; do "$BIN" petals text hide "$id" > /dev/null || true; done
left="$("$BIN" actions a.txt | tr -d '\r' | sed -n 's/^  [a-z]*: *//p' | xargs)"
[ -n "$left" ] || fail "everything could be hidden"; ok "the last petal can't be hidden: $left"
"$BIN" petals text reset > /dev/null
[ "$(first a.txt)" != zip ] || fail reset; ok "reset"

echo "== send to phone"
printf 'sizes: 0123456789' > "Отчёт (1) əla.txt"; mkdir -p other; echo two > "other/Отчёт (1) əla.txt"; echo secret > secret.txt
"$BIN" send "Отчёт (1) əla.txt" "other/Отчёт (1) əla.txt" --address 127.0.0.1 --minutes 1 > url.txt 2>&1 & PID=$!
for _ in $(seq 100); do grep -q '^http' url.txt 2>/dev/null && break; sleep 0.1; done
"$PY" - "$(grep -m1 "^http" url.txt | tr -d '\r')" <<'E'
import sys, urllib.request as u, urllib.error, urllib.parse as p, io, zipfile, socket
url = sys.argv[1]
def get(path, **h):
    try:
        r = u.urlopen(u.Request(p.urljoin(url, path), headers={k.replace('_', '-'): v for k, v in h.items()}), timeout=10); return r.status, r.headers, r.read()
    except urllib.error.HTTPError as e: return e.code, e.headers, e.read()
def check(what, good): print(('ok   ' if good else 'FAIL ') + what); good or sys.exit(1)
s, h, b = get(''); page = b.decode()
check('the page lists the files, twice the same name told apart', s == 200 and 'əla.txt' in page and '(2)' in page and 'type="file"' not in page)
s, h, b = get('f/0')
check('a file', s == 200 and b == b'sizes: 0123456789')
check('its real name in Content-Disposition', "filename*=UTF-8''" + p.quote('Отчёт (1) əla.txt', safe='') in h['Content-Disposition'])
s, h, b = get('f/0', Range='bytes=7-9');   check('range', s == 206 and b == b'012' and h['Content-Range'] == 'bytes 7-9/17')
s, h, b = get('f/0', Range='bytes=-3');    check('range from the end', s == 206 and b == b'789')
s, h, b = get('f/0', Range='bytes=10-', If_Range='"old"'); check('changed since: from the start', s == 200 and len(b) == 17)
check('range past the end', get('f/0', Range='bytes=99-')[0] == 416)
z = zipfile.ZipFile(io.BytesIO(get('all.zip')[2])); check('all as .zip', len(z.namelist()) == 2 and z.testzip() is None)
for bad in ('f/2', 'f/-1', 'f/0/../../secret.txt', 'secret.txt', '../', '/', '/f/0', 'f/', '..%2fsecret.txt'):
    check('refused: ' + bad, get(bad)[0] == 404)
key = url.rstrip('/').split('/')[-1]; check('32 random hex digits', len(key) == 32)
check('wrong key', get('/' + key[:-1] + ('0' if key[-1] != '0' else '1') + '/f/0')[0] == 404)
def up(data, name):
    try: r = u.urlopen(u.Request(p.urljoin(url, 'up'), data=data, headers={'X-Name': p.quote(name)}), timeout=10); return r.status, r.read().decode()
    except urllib.error.HTTPError as e: return e.code, e.read().decode()
check('uploading is off by default', up(b'x', 'a.txt')[0] == 403)
E
kill $PID; wait $PID 2>/dev/null || true; PID=
"$BIN" receive --to got --address 127.0.0.1 --minutes 0.1 > url.txt 2>&1 & PID=$!
for _ in $(seq 100); do grep -q '^http' url.txt 2>/dev/null && break; sleep 0.1; done
"$PY" - "$(grep -m1 "^http" url.txt | tr -d '\r')" <<'E'
import sys, urllib.request as u, urllib.error, urllib.parse as p, os, http.client, time, unicodedata
url = sys.argv[1]
def check(what, good): print(('ok   ' if good else 'FAIL ') + what); good or sys.exit(1)
def up(data, name):
    try: r = u.urlopen(u.Request(p.urljoin(url, 'up'), data=data, headers={'X-Name': p.quote(name)}), timeout=10); return r.status, r.read().decode()
    except urllib.error.HTTPError as e: return e.code, e.read().decode()
check('received under its name', up(b'salam', 'Şəkil 1.txt') == (200, 'Şəkil 1.txt') and open('got/Şəkil 1.txt', encoding='utf-8').read() == 'salam')
check('same name again', up(b'2', 'Şəkil 1.txt') == (200, 'Şəkil 1 (2).txt'))
check('no way out of the folder', up(b'x', '../../evil.txt') == (200, 'evil.txt') and not os.path.exists('../evil.txt') and os.path.exists('got/evil.txt'))
check('a program can\'t run by a click', up(b'x', 'run.bat')[1] == 'run.bat.download')
check('a program named like a photo', up(b'MZ' + bytes(100), 'photo.jpg')[0] == 415)
c = http.client.HTTPConnection(p.urlparse(url).netloc, timeout=10); c.putrequest('POST', p.urlparse(url).path + 'up'); c.putheader('Content-Length', str(3 << 30)); c.putheader('X-Name', 'big'); c.endheaders()
check('3 GB is too big', c.getresponse().status == 413)
# the answer goes out a moment before the work folder is deleted
for _ in range(50):
    if not any(n.startswith('.receiving') for n in os.listdir('got')): break
    time.sleep(0.1)
left = sorted(unicodedata.normalize('NFC', n) for n in os.listdir('got')); print(left)
check('nothing half-done left', left == sorted(['Şəkil 1.txt', 'Şəkil 1 (2).txt', 'evil.txt', 'run.bat.download']))
E
wait $PID || fail "receive ended badly"; PID=
ok "it stops by itself when nobody uses it"

echo "== plugins"
P="$(native "$HERE")/examples/plugins/word-count"
no "$BIN" plugin install "$P" < /dev/null
if "$BIN" plugin list | grep -q word-count; then fail "installed without a yes"; fi; ok "nothing is installed without a yes"
"$BIN" plugin install "$P" --yes | tr -d '\r' > card.txt
grep -q "runs with your rights" card.txt && grep -q '{in} {out}' card.txt || fail "the card"; ok "the card says what it is and shows the command"
printf 'one two two\nthree three three\n' > words.txt
"$BIN" run plugin-word-count.report words.txt > /dev/null || { "$BIN" run plugin-word-count.report words.txt; fail "plugin petal"; }
grep -q '3 three' "words (Word count).txt" || { cat "words (Word count).txt"; fail "plugin result"; }; ok "its petal works"
"$BIN" plugin list | grep -q ' on ' || fail "its own run counted as a change"
"$BIN" plugin disable word-count > /dev/null; no "$BIN" run plugin-word-count.report words.txt; ok "off"
"$BIN" plugin enable word-count > /dev/null
echo '# changed' >> settings/plugins/word-count/count.sh
no "$BIN" run plugin-word-count.report words.txt; "$BIN" plugin list | grep -q changed || fail "change not noticed"; ok "changed files: off until reviewed"
no "$BIN" plugin enable word-count
"$BIN" plugin review word-count --yes > /dev/null; "$BIN" run plugin-word-count.report words.txt > /dev/null || fail "after the review"; ok "on again after the review"
"$PY" - "$P" <<'E'
import zipfile, sys, os, json, stat
src = sys.argv[1]
def z(name, extra=None, top='word-count/', manifest=None):
    with zipfile.ZipFile(name, 'w', zipfile.ZIP_DEFLATED) as f:
        for n in os.listdir(src): f.writestr(top + n, open(os.path.join(src, n), 'rb').read() if n != 'plugin.json' or manifest is None else manifest)
        if extra: extra(f, top)
def link(f, top): i = zipfile.ZipInfo(top + 'l'); i.external_attr = (stat.S_IFLNK | 0o777) << 16; f.writestr(i, '/etc/passwd')
z('good.zip')
z('slip.zip', lambda f, t: f.writestr(t + '../../../evil.txt', 'x'))
z('drive.zip', lambda f, t: f.writestr(t + 'C:/evil.txt', 'x'))
z('device.zip', lambda f, t: f.writestr(t + 'nul.txt', 'x'))
z('link.zip', link)
z('bomb.zip', lambda f, t: f.writestr(t + 'big', bytes(210 << 20)))
m = json.load(open(os.path.join(src, 'plugin.json'), encoding='utf-8'))
def bad(name, change): c = json.loads(json.dumps(m)); change(c); z(name, manifest=json.dumps(c))
bad('id.zip', lambda c: c.update(id='../x'))
bad('bidi.zip', lambda c: c.update(name='Safe\u202etool'))
bad('out.zip', lambda c: c['petals'][0]['run']['any'].update(program='{plugin}/../../x'))
bad('path.zip', lambda c: c['petals'][0]['run']['any'].update(program='/bin/rm'))
E
"$BIN" plugin remove word-count > /dev/null; "$BIN" plugin install good.zip --yes > /dev/null || fail "from a .zip"; ok "from a .zip"
for f in slip drive device link bomb id bidi out path; do no "$BIN" plugin install $f.zip --yes; ok "refused $f.zip: $(tr -d '\r' < no.txt | tail -n 1)"; done
[ -z "$(ls -A settings/plugins | grep -v '^word-count$' || true)" ] || fail "leftovers: $(ls -A settings/plugins)"; ok "no leftovers"
"$BIN" plugin remove word-count > /dev/null

echo "== --help does nothing else"
for c in update convert run pdf actions model watch preview recipe fetch clip rename send receive plugin petals media translate lang-check menu; do
  "$BIN" $c --help < /dev/null > help.txt 2>&1 || fail "$c --help: exit $?"
  grep -q "convertino $c" help.txt || fail "$c --help: $(head -3 help.txt)"
done
"$BIN" update -h > help.txt && grep -q usage help.txt || fail "update -h"
"$BIN" rename none.txt --pattern x --apply -h > help.txt && grep -q usage help.txt || fail "help after other options"
ok "every command"

echo "== windows"
mkdir win
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*)
    "$BIN" --handy-selftest "$(native "$W")/win" Latte | tr -d '\r' || fail "windows"
    "$BIN" --explorer-menu selftest | tr -d '\r' || fail "Explorer menu" ;; # under a test key of its own
  *)
    if [ -n "${DISPLAY:-}" ] || [ "$(uname -s)" = Darwin ]; then CONVERTINO_HANDY_SELFTEST="$W/win" "$BIN" || fail "windows"
    else echo "skip the windows: no display"; fi ;;
esac
echo "ALL OK"
