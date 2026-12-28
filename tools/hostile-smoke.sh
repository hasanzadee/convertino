#!/usr/bin/env bash
# Things going wrong on purpose: a drive that disappears during a rename, PDFs made to crash programs, a rude phone.
#   tools/hostile-smoke.sh <path to the convertino executable>
# Needs python3. Works in a settings folder of its own; the web server only listens on 127.0.0.1.
set -euo pipefail
export CONVERTINO_LANG=en CONVERTINO_NO_OFFICE=1 PYTHONIOENCODING=utf-8 PYTHONUTF8=1
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
W="$(mktemp -d)"
trap 'rm -rf "$W"' EXIT
cd "$W"
native() { if command -v cygpath > /dev/null; then cygpath -m "$1"; else echo "$1"; fi; }
export CONVERTINO_APPDATA="$(native "$W")/settings"; mkdir -p settings
export BIN HERE="$(native "$W")"
"$(command -v python3 || command -v python)" - <<'E'
import json, os, re, shutil, socket, struct, subprocess, time, urllib.request, urllib.error, zipfile, io, zlib, glob
BIN, HERE = os.environ['BIN'], os.environ['HERE']
if os.name == 'nt' and BIN[0] == '/': BIN = BIN[1] + ':' + BIN[2:]
def run(*a, limit=60):
    r = subprocess.run([BIN, *a], capture_output=True, timeout=limit)
    return r.returncode, (r.stdout + r.stderr).decode('utf-8', 'replace')
def check(what, good, more=''):
    if not good: raise SystemExit(f'FAIL: {what} {more}')
    print('ok  ', what, flush=True)
def put(p, s):
    os.makedirs(os.path.dirname(p) or '.', exist_ok=True); open(p, 'w', encoding='utf-8').write(s)
J = 'settings/rename.json'

# ---- a rename cut short, and the drive is gone when it is put back
drive = os.path.join(HERE, 'drive').replace('/', os.sep)
def cut():
    put('drive/.convertino-aaa.tmp', 'one'); put('drive/.convertino-bbb.tmp', 'two')
    json.dump({'Done': False, 'Step': 1, 'When': '2026-12-01T10:00:00', 'Moves': [{'From': os.path.join(drive, f'{n}.txt'), 'Temp': os.path.join(drive, f'.convertino-{t}.tmp'), 'To': os.path.join(drive, f'new {n}.txt')} for n, t in (('one', 'aaa'), ('two', 'bbb'))]}, open(J, 'w'))
put('x/a.txt', 'a')
for away in (False, True):
    cut()
    if away: os.rename('drive', 'unplugged')
    code, said = run('rename', 'x/a.txt', '--pattern', 'b', '--apply')
    check('another rename goes on meanwhile', code == 0 and os.path.exists('x/b.txt'), said)
    run('rename', '--undo')
    if away: os.rename('unplugged', 'drive')
    run('rename', 'x/a.txt')
    check('names are back' + (' once the drive is' if away else ''), sorted(os.listdir('drive')) == ['one.txt', 'two.txt'], os.listdir('drive'))
    check('nothing is left waiting', not glob.glob('settings/rename-waiting-*'))
    shutil.rmtree('drive')

# ---- undo doesn't touch a stranger that took the name
run('rename', 'x/a.txt', '--pattern', 'b', '--apply')
os.rename('x/b.txt', 'x/kept.txt'); time.sleep(.05); put('x/b.txt', 'somebody else')
run('rename', '--undo')
check('undo leaves another file alone', sorted(os.listdir('x')) == ['b.txt', 'kept.txt'], os.listdir('x'))
os.remove('x/b.txt'); os.rename('x/kept.txt', 'x/a.txt')

# ---- PDFs
def pdf(name, content=b'', box=b'0 0 612 792', extra=b'', packed=None):
    objs = [b'<</Type/Catalog/Pages 2 0 R>>', b'<</Type/Pages/Kids[3 0 R]/Count 1>>', b'<</Type/Page/Parent 2 0 R/MediaBox[' + box + b']/Contents 4 0 R/Resources<</Font<</F 5 0 R>>>>>>',
            b'<</Length %d>>stream\n' % len(content) + content + b'\nendstream', b'<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>']
    if extra: objs.append(extra)
    if packed is not None:
        z = zlib.compress(b'20 0 ' + packed); objs.append(b'<</Type/ObjStm/N 1/First 5/Filter/FlateDecode/Length %d>>stream\n' % len(z) + z + b'\nendstream')
    out, at = b'%PDF-1.5\n', []
    for i, o in enumerate(objs): at.append(len(out)); out += b'%d 0 obj\n' % (i + 1) + o + b'\nendobj\n'
    x = len(out)
    out += b'xref\n0 %d\n0000000000 65535 f \n' % (len(objs) + 1) + b''.join(b'%010d 00000 n \n' % a for a in at) + b'trailer<</Size %d/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF' % (len(objs) + 1, x)
    open(name, 'wb').write(out)
N = 200_000
pdf('deep.pdf', extra=b'[' * N + b']' * N); pdf('deepdict.pdf', extra=b'<</A' * N + b'>>' * N); pdf('packed.pdf', packed=b'[' * N + b']' * N)
for f in ('deep.pdf', 'deepdict.pdf', 'packed.pdf'):
    for how in (('pdf', 'watermark', f, '--text', 'X'), ('pdf', 'form', f), ('run', 'rotate', f)):
        code, said = run(*how)
        check(f'{f} is refused, not a crash ({how[0]} {how[1]})', 'made to crash' in said and 'overflow' not in said.lower(), f'{code} {said[:300]}')
pdf('word.pdf', b'BT /F 12 Tf 60 700 Td (the /Encrypt word) Tj ET')
said = run('actions', 'word.pdf')[1]
# off Windows the command line only lists what needs no window: there "searchable" (when there is OCR) tells the same
check('the word /Encrypt on a page is only text', 'unlock' not in said and ('watermark' in said or 'searchable' in said or os.name != 'nt'), said[:500])
pdf('ribbon.pdf', box=b'0 0 2 1000000')
t = time.time(); code, said = run('pdf', 'watermark', 'ribbon.pdf', '--text', 'X', '--place', 'tiled')
check(f'a tiled watermark on a ribbon of a page ({time.time() - t:.1f} s)', code == 0 and time.time() - t < 30, said)

# ---- a phone that hangs up, files that disappear
def share(*a):
    log = open('send.log', 'wb'); p = subprocess.Popen([BIN, 'send', *a, '--address', '127.0.0.1', '--minutes', '1'], stdout=log, stderr=log)
    for _ in range(100):
        time.sleep(.1); m = re.search(r'http://127\.0\.0\.1:(\d+)/\S+/', open('send.log', encoding='utf-8', errors='replace').read())
        if m: return p, m[0], int(m[1])
    raise SystemExit('FAIL: no address: ' + open('send.log', encoding='utf-8', errors='replace').read())
for i in (1, 2, 3): put(f's/f{i}.bin', str(i) * 50_000)
p, url, port = share('s/f1.bin', 's/f2.bin', 's/f3.bin')
try:
    for _ in range(40):
        s = socket.socket(); s.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack('hh' if os.name == 'nt' else 'ii', 1, 0)); s.connect(('127.0.0.1', port)); s.close()
    check('still there after rude visitors', urllib.request.urlopen(url, timeout=10).status == 200)
    held = []
    for _ in range(24): s = socket.create_connection(('127.0.0.1', port)); held.append(s)
    time.sleep(.5); t = time.time()
    check(f'all 24 places held by silent visitors: a good one still gets in ({urllib.request.urlopen(url, timeout=15).status}, {time.time() - t:.1f} s)', True)
    for _ in range(200):
        try: s = socket.create_connection(('127.0.0.1', port), timeout=2); held.append(s)
        except OSError: pass
    time.sleep(1); shut = 0
    for s in held:
        s.settimeout(.01)
        try: shut += s.recv(1) == b''
        except TimeoutError: pass
        except OSError: shut += 1
    check(f'and two hundred more don\'t pile up ({shut} of {len(held)} turned away)', shut >= 224 - 48)
    for s in held: s.close()
    check('still there afterwards', urllib.request.urlopen(url, timeout=25).status == 200)
    z = zipfile.ZipFile(io.BytesIO(urllib.request.urlopen(url + 'all.zip', timeout=20).read()))
    check('all of them in one ZIP', len(z.namelist()) == 3 and z.testzip() is None)
    os.rename('s/f2.bin', 'gone.bin')
    try: urllib.request.urlopen(url + 'all.zip', timeout=20); good = False
    except urllib.error.HTTPError as e: good = e.code == 404
    check('one is missing: no ZIP that looks whole', good)
finally: p.kill(); p.wait()

# ---- a chart with a label as long as a book
C, A = 'http://schemas.openxmlformats.org/drawingml/2006/chart', 'http://schemas.openxmlformats.org/drawingml/2006/main'
long = 'W' * 800_000
rel = lambda *r: '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' + ''.join(f'<Relationship Id="{i}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/{t}" Target="{x}"/>' for i, t, x in r) + '</Relationships>'
with zipfile.ZipFile('chart.docx', 'w', zipfile.ZIP_DEFLATED) as z:
    z.writestr('[Content_Types].xml', '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/></Types>')
    z.writestr('_rels/.rels', rel(('a', 'officeDocument', 'word/document.xml'))); z.writestr('word/_rels/document.xml.rels', rel(('c', 'chart', 'charts/chart1.xml')))
    z.writestr('word/document.xml', f'<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:drawing><i:inline xmlns:i="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"><i:extent cx="4000000" cy="2400000"/><a:graphic xmlns:a="{A}"><a:graphicData uri="{C}"><c:chart xmlns:c="{C}" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" r:id="c"/></a:graphicData></a:graphic></i:inline></w:drawing></w:r></w:p></w:body></w:document>')
    pts = lambda v: f'<c:ptCount val="{len(v)}"/>' + ''.join(f'<c:pt idx="{i}"><c:v>{x}</c:v></c:pt>' for i, x in enumerate(v))
    z.writestr('word/charts/chart1.xml', f'<c:chartSpace xmlns:c="{C}" xmlns:a="{A}"><c:chart><c:title><c:tx><c:rich><a:p><a:r><a:t>{long}</a:t></a:r></a:p></c:rich></c:tx></c:title><c:plotArea><c:barChart><c:barDir val="col"/><c:ser><c:order val="0"/><c:cat><c:strRef><c:strCache>{pts([long, "b"])}</c:strCache></c:strRef></c:cat><c:val><c:numRef><c:numCache>{pts([1, 2])}</c:numCache></c:numRef></c:val></c:ser><c:axId val="1"/><c:axId val="2"/></c:barChart><c:catAx><c:axId val="1"/></c:catAx><c:valAx><c:axId val="2"/></c:valAx></c:plotArea></c:chart></c:chartSpace>')
t = time.time(); code, said = run('convert', 'chart.docx', '--to', 'html', limit=90)
check(f'a chart label as long as a book ({time.time() - t:.1f} s)', code == 0, said[:300])
print('hostile: all good')
E
