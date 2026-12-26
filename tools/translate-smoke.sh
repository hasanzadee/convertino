#!/usr/bin/env bash
# Translate, end to end: every format through stand-ins for the online services, what must survive, hostile files, a cancelled run.
#   tools/translate-smoke.sh <path to the convertino executable>
# Needs python3. The "services" are a server on 127.0.0.1 that answers in the documented shapes and writes Latin letters in
# Cyrillic, so nothing leaves the computer; no model is downloaded (CONVERTINO_TRANSLATE_LOCAL=1 also tries the real one).
set -euo pipefail
export CONVERTINO_LANG=en CONVERTINO_NO_OFFICE=1 PYTHONIOENCODING=utf-8 PYTHONUTF8=1
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
W="$(mktemp -d)"
trap 'rm -rf "$W"' EXIT
cd "$W"
native() { if command -v cygpath > /dev/null; then cygpath -m "$1"; else echo "$1"; fi; }
export CONVERTINO_APPDATA="$(native "$W")/settings"; mkdir -p settings tmp
export TMP="$(native "$W")/tmp"; export TEMP="$TMP" TMPDIR="$TMP"
export BIN HERE="$(native "$W")"
"$(command -v python3 || command -v python)" - <<'E'
import glob, http.server, io, json, os, re, signal, subprocess, sys, threading, time, zipfile, zlib, xml.etree.ElementTree as ET
BIN, HERE = os.environ['BIN'], os.environ['HERE']
if os.name == 'nt' and BIN[0] == '/': BIN = BIN[1] + ':' + BIN[2:]
KEYS = {'google': 'AIza-not-a-real-key', 'deepl': 'not-a-real-key:fx', 'libre': 'libre-pass', 'llm': 'llm-pass'}

# ---- the stand-ins
TABLE = str.maketrans('abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ', 'абцдефгхийклмнопярстуввхузАБЦДЕФГХИЙКЛМНОПЯРСТУВВХУЗ')
def ru(s): return s.translate(TABLE)
def speak(s): return re.sub(r'(<[^>]*>|&#?\w+;)|([^<&]+)', lambda m: m[1] or ru(m[2]), s)
mode, heard, lock = {'how': 'ok'}, [], threading.Lock()
class Service(http.server.BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.1'
    def log_message(self, *a): pass
    def say(self, code, body, **head):
        b = json.dumps(body).encode(); self.send_response(code); self.send_header('Content-Type', 'application/json'); self.send_header('Content-Length', str(len(b)))
        for k, v in head.items(): self.send_header(k.replace('_', '-'), v)
        self.end_headers(); self.wfile.write(b)
    def do_GET(self): self.answer(None)
    def do_POST(self): self.answer(json.loads(self.rfile.read(int(self.headers['Content-Length']))))
    def answer(self, q):
        path, how = self.path, mode['how']
        with lock:
            heard.append((path, q, dict(self.headers)))
            if how == 'busy' and mode.get('left', 0) > 0: mode['left'] -= 1; return self.say(429, {'message': 'Too many requests'}, Retry_After='1')
        if how == 'slow': time.sleep(1.5)
        if how == 'spent': return self.say(456, {'message': 'Quota exceeded'})
        if how == 'moved': return self.say(302, {}, Location='http://127.0.0.1:9/')
        if how == 'nonsense': return self.say(200, {'hello': [1, 2]})
        tr = {'mangle': lambda s: re.sub('<[^>]*>', '', speak(s)), 'blank': lambda s: '' if 'BLANK' in s else speak(s), 'same': lambda s: 'Same' if s in ('Cost', 'Price') else speak(s),
              # the end of a code word three words late, no space beside a tag, every number one too many
              'late': lambda s: re.sub(r'(code one|' + ru('code one') + r')(</span>)((?: [^ <]+){3})', r'\1\3\2', speak(s)), 'glue': lambda s: re.sub(r' ?(<[^>]*>) ?', r'\1', speak(s)),
              'digits': lambda s: re.sub(r'(<[^>]*>)|\d{3,}', lambda m: m[1] or m[0] + '7', speak(s)),
              'unclosed': lambda s: re.sub(r'(code one|' + ru('code one') + ')</span>', r'\1', speak(s))}.get(how, speak)
        if path.startswith('/language/translate/v2'):
            if self.headers.get('x-goog-api-key') != KEYS['google']: return self.say(400, {'error': {'code': 400, 'message': 'API key not valid. Please pass a valid API key.'}})
            if q is None: return self.say(200, {'data': {'languages': [{'language': 'en', 'name': 'English'}, {'language': 'zh-CN', 'name': 'Chinese'}, {'language': 'ru', 'name': 'Russian'}]}})
            assert len(q['q']) <= 128 and q['format'] == 'html' and 'key=' not in path
            return self.say(200, {'data': {'translations': [{'translatedText': tr(s), 'detectedSourceLanguage': 'en'} for s in q['q']]}})
        if path == '/v2/translate':
            if self.headers.get('Authorization') != 'DeepL-Auth-Key ' + KEYS['deepl']: return self.say(403, {'message': 'Forbidden'})
            assert len(q['text']) <= 50 and q['tag_handling'] == 'xml' and q['target_lang'] == 'RU'
            for s in q['text']: ET.fromstring('<a>' + s + '</a>')
            return self.say(200, {'translations': [{'detected_source_language': 'EN', 'text': tr(s)} for s in q['text']]})
        if path.startswith('/v3/languages'): return self.say(200, [{'lang': 'en', 'name': 'English', 'usable_as_source': True, 'usable_as_target': False}, {'lang': 'ru', 'name': 'Russian', 'usable_as_source': True, 'usable_as_target': True}])
        if path == '/translate':
            if q.get('api_key') != KEYS['libre']: return self.say(403, {'error': 'Invalid API key'})
            return self.say(200, {'translatedText': [tr(s) for s in q['q']], 'detectedLanguage': [{'confidence': 90, 'language': 'en'}] * len(q['q'])})
        if path == '/languages': return self.say(200, [{'code': 'en', 'name': 'English', 'targets': ['ru']}, {'code': 'ru', 'name': 'Russian', 'targets': ['en']}])
        if path == '/v1/models': return self.say(200, {'object': 'list', 'data': [{'id': 'text-embed'}, {'id': 'tiny-model'}]})
        if path == '/v1/chat/completions':
            assert q['model'] == 'tiny-model' and self.headers.get('Authorization') == 'Bearer ' + KEYS['llm']
            return self.say(200, {'choices': [{'finish_reason': 'stop', 'message': {'role': 'assistant', 'content': '<think>hm</think>' + tr(q['messages'][0]['content'].split(':\n\n', 1)[1])}}]})
        self.say(404, {'error': 'no such page'})
class Server(http.server.ThreadingHTTPServer):
    daemon_threads = True
    def handle_error(self, *a): pass
server = Server(('127.0.0.1', 0), Service); threading.Thread(target=server.serve_forever, daemon=True).start()
AT = f'http://127.0.0.1:{server.server_address[1]}'
env = {**os.environ, 'CONVERTINO_GOOGLE_URL': AT, 'CONVERTINO_DEEPL_URL': AT, 'CONVERTINO_LIBRE_URL': AT, 'CONVERTINO_LLM_URL': AT + '/v1', **{f'CONVERTINO_{k.upper()}_KEY': v for k, v in KEYS.items()}}

def run(*a, limit=120, env=env, feed=None):
    r = subprocess.run([BIN, *a], capture_output=True, timeout=limit, env=env, input=feed)
    return r.returncode, (r.stdout + r.stderr).decode('utf-8', 'replace')
def check(what, good, more=''):
    if not good: raise SystemExit(f'FAIL: {what} {more}')
    print('ok  ', what, flush=True)
def tr(f, *more, engine='google', to='ru'):
    code, said = run('translate', f, '--to', to, '--engine', engine, *more)
    check(f'translate {f} {" ".join(more)}'.strip(), code == 0, f'{code} {said}')
    stem, ext = os.path.splitext(f)
    if '--as' in more: ext = '.' + more[more.index('--as') + 1]
    out = f'{stem} ({to}){ext}'
    check('  makes ' + out, os.path.getsize(out) > 0)
    return out
def left(): return glob.glob('tmp/convertino*/translate-*')
def zipped(name, parts):
    with zipfile.ZipFile(name, 'w', zipfile.ZIP_DEFLATED) as z:
        for n, s in parts.items(): z.writestr(n, s if isinstance(s, bytes) else s.strip(), zipfile.ZIP_STORED if n == 'mimetype' else zipfile.ZIP_DEFLATED)
def part(f, n):
    with zipfile.ZipFile(f) as z: assert z.testzip() is None; return z.read(n).decode('utf-8')
def text(x): return ''.join(ET.fromstring(x).itertext())
def write(n, s): open(n, 'w', encoding='utf-8', newline='').write(s)
def read(n): return open(n, encoding='utf-8-sig', newline='').read()
def has(what, s, *all):
    for a in all: check(f'  {what}: {a[:60]}', a in s, '\n' + s[:6000])

# ---- the consent: nothing goes out before it
write('note.txt', 'Good morning to everyone.\r\n\r\n  - First point https://example.com/a here\r\n  - 12345\r\n\r\n' +
      'This paragraph was broken by hand at a fixed width, the way old\r\nmail programs did it, and it has to be read as one sentence and\r\nnot as three pieces that mean nothing.\r\n')
code, said = run('translate', 'note.txt', '--to', 'ru', '--engine', 'google')
check('an online engine asks first', code != 0 and '--agree' in said and 'Google' in said and not heard, said)
check('  and makes no file', glob.glob('note*') == ['note.txt'])

# ---- text
out = read(tr('note.txt', '--agree'))
has('txt', out, ru('Good morning to everyone.') + '\r\n\r\n  - ', '\r\n  - 12345\r\n\r\n')
check('  a paragraph broken by hand is one text', any('old mail programs' in s for p, q, h in heard if q for s in q.get('q', [])))
check('  and is broken again', max(map(len, out.split('\r\n'))) <= 66 and out.count('\r\n') >= 7, out)
check('the key is only in the header', all(KEYS['google'] not in p + json.dumps(q) for p, q, h in heard))
check('the yes is remembered, the key is not in the settings', 'Google' in read('settings/settings.json') and not any(k in open(f, 'rb').read().decode('latin-1') for f in glob.glob('settings/**/*', recursive=True) if os.path.isfile(f) for k in KEYS.values()))
before = len(heard); tr('note.txt'); check('a second file does not overwrite the first', os.path.exists('note (ru) (2).txt') and len(heard) > before)

# ---- markdown
write('read.md', '---\ntitle: Front\n---\n# Big **title** here\n\nSome *slanted* text with `code words` and a [good link](https://example.com/page "tip") inside.\n\n```py\nprint("stay")\n```\n\n| Name | Price |\n|---|---|\n| Red apple | 5 |\n\n- [ ] first thing\n- second ![picture](a.png) thing\n\n<div class="x"><b>Raw</b> part</div>\n')
out = read(tr('read.md'))
has('md', out, 'title: Front', '# ' + ru('Big') + ' **' + ru('title') + '** ', '*' + ru('slanted') + '*', '`code words`', '[' + ru('good link') + '](https://example.com/page "tip")', 'print("stay")', '| ' + ru('Red apple') + ' | 5 |', '- [ ] ' + ru('first thing'), '![picture](a.png)', '<div class="x"><b>' + ru('Raw') + '</b>')

# ---- html
page = '<!DOCTYPE html>\n<html lang="en"><head><meta charset="windows-1252"><title>My page</title><style>p{color:red}</style><script>var a="Hello there";</script></head>\n<body class=k>\n<p id="p1">Hello <b>brave <i>new</i></b> world &amp; <a href="/x?a=1&amp;b=2" title="Go there">read on</a>.<br>Next line</p>\n<pre>keep me</pre><p translate="no">Brand Name</p><img src="a.png" alt="A red car"><ul><li>One item<li>Two items</ul><!-- a note --></body></html>\n'
open('page.html', 'wb').write(page.encode('cp1252'))
out = read(tr('page.html'))
has('html', out, '<html lang="ru">', 'charset="utf-8"', '<title>' + ru('My page'), 'p{color:red}', 'var a="Hello there";', f'<b>{ru("brave")} <i>{ru("new")}</i></b>', f'&amp; <a href="/x?a=1&amp;b=2" title="{ru("Go there")}">{ru("read on")}</a>.', '<pre>keep me</pre>', '>Brand Name<', f'alt="{ru("A red car")}"', f'<li>{ru("One item")}<li>{ru("Two items")}</ul>', '<!-- a note -->', '<body class=k>', '<p id="p1">')
mode['how'] = 'mangle'
write('lost.html', page.replace('windows-1252', 'utf-8').replace('Hello', 'Greetings'))
out = read(tr('lost.html'))
has('html, tags lost', out, f'<a href="/x?a=1&amp;b=2" title="{ru("Go there")}">{ru("read on")}</a>', '<br>')
mode['how'] = 'ok'

# ---- subtitles
write('film.srt', '1\n00:00:01,000 --> 00:00:03,000\nHello <i>my friend</i>,\nhow are you today?\n\n2\n00:00:04,000 --> 00:00:06,500\n- Who is there?\n- Nobody at all.\n')
out = read(tr('film.srt'))
has('srt', out, '1\n00:00:01,000 --> 00:00:03,000\n', f'<i>{ru("my friend")}</i>', '2\n00:00:04,000 --> 00:00:06,500\n- ' + ru('Who is there?') + '\n- ' + ru('Nobody at all.'))
write('film.vtt', 'WEBVTT\n\nNOTE keep this note\n\nSTYLE\n::cue{color:red}\n\n00:01.000 --> 00:03.000 align:start\n<v Bob>Hello there</v>\n')
out = read(tr('film.vtt')); has('vtt', out, 'NOTE keep this note', '::cue{color:red}', '00:01.000 --> 00:03.000 align:start\n<v Bob>' + ru('Hello there') + '</v>')
write('film.ass', '[Script Info]\nTitle: Stay\n\n[V4+ Styles]\nStyle: Main,Arial,20\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\nDialogue: 0,0:00:01.00,0:00:02.00,Main,,0,0,0,,{\\an8}Good day, {\\i1}sir{\\i0}\nDialogue: 0,0:00:01.00,0:00:02.00,Main,,0,0,0,,{\\p1}m 0 0 l 10 10{\\p0}\nComment: 0,0:00:01.00,0:00:02.00,Main,,0,0,0,,left alone\n')
out = read(tr('film.ass')); has('ass', out, 'Title: Stay', 'Main,,0,0,0,,{\\an8}' + ru('Good day,') + ' {\\i1}' + ru('sir') + '{\\i0}', '{\\p1}m 0 0 l 10 10{\\p0}', 'left alone')

# ---- word
W_ = 'xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"'
def r(t, pr=''): return f'<w:r>{"<w:rPr>" + pr + "</w:rPr>" if pr else ""}<w:t xml:space="preserve">{t}</w:t></w:r>'
def fld(k): return f'<w:r><w:fldChar w:fldCharType="{k}"/></w:r>'
def code_(t): return f'<w:r><w:instrText xml:space="preserve">{t}</w:instrText></w:r>'
TYPES = '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/>%s</Types>'
def rels(*all): return '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">' + ''.join(f'<Relationship Id="{i}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/{t}" Target="{g}"{m}/>' for i, t, g, m in all) + '</Relationships>'
M = 'application/vnd.openxmlformats-officedocument.'
doc = f'''<w:document {W_}><w:body>
<w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr>{r('The rental ')}{r('agreement')}</w:p>
<w:p>{r('The ten')}{r('ant', '<w:lang w:val="en-US"/>')}{r(' must pay ')}{r('the full rent', '<w:b/>')}{r(' before ')}<w:hyperlink r:id="rId9">{r('the fifth day', '<w:u w:val="single"/>')}</w:hyperlink>{r(' of the month.')}<w:r><w:footnoteReference w:id="2"/></w:r></w:p>
<w:p>{r('See page ')}{fld('begin')}{code_(' PAGE ')}{fld('separate')}{r('7')}{fld('end')}{r(' and ')}{fld('begin')}{code_(' HYPERLINK "https://example.com" ')}{fld('separate')}{r('our site')}{fld('end')}{r(' for more.')}</w:p>
<w:p>{r('Name')}<w:r><w:tab/></w:r>{r('Surname')}</w:p>
<w:p><w:ins w:id="5" w:author="x">{r('Added words')}</w:ins><w:del w:id="6" w:author="x"><w:r><w:delText>gone words</w:delText></w:r></w:del></w:p>
<w:tbl><w:tblPr/><w:tr><w:tc><w:p>{r('Cell one')}</w:p></w:tc><w:tc><w:p>{r('42')}</w:p></w:tc></w:tr></w:tbl>
<w:p>{r('Around ')}<w:r><w:pict><v:shape xmlns:v="urn:schemas-microsoft-com:vml"><v:textbox><w:txbxContent><w:p>{r('Inside the box')}</w:p></w:txbxContent></v:textbox></v:shape></w:pict></w:r>{r('the picture')}</w:p>
<w:sectPr><w:headerReference w:type="default" r:id="rId3"/></w:sectPr></w:body></w:document>'''
zipped('contract.docx', {'[Content_Types].xml': TYPES % f'<Override PartName="/word/document.xml" ContentType="{M}wordprocessingml.document.main+xml"/><Override PartName="/word/header1.xml" ContentType="{M}wordprocessingml.header+xml"/><Override PartName="/word/footnotes.xml" ContentType="{M}wordprocessingml.footnotes+xml"/><Override PartName="/word/styles.xml" ContentType="{M}wordprocessingml.styles+xml"/>',
    '_rels/.rels': rels(('rId1', 'officeDocument', 'word/document.xml', '')), 'word/_rels/document.xml.rels': rels(('rId3', 'header', 'header1.xml', ''), ('rId4', 'footnotes', 'footnotes.xml', ''), ('rId5', 'styles', 'styles.xml', ''), ('rId9', 'hyperlink', 'https://example.com/five', ' TargetMode="External"')),
    'word/document.xml': doc, 'word/header1.xml': f'<w:hdr {W_}><w:p>{r("Top of the page")}</w:p></w:hdr>', 'word/footnotes.xml': f'<w:footnotes {W_}><w:footnote w:id="2"><w:p><w:r><w:footnoteRef/></w:r>{r(" A small note")}</w:p></w:footnote></w:footnotes>',
    'word/styles.xml': f'<w:styles {W_}><w:docDefaults><w:rPrDefault><w:rPr><w:lang w:val="en-US"/></w:rPr></w:rPrDefault></w:docDefaults><w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/></w:style></w:styles>', 'word/media/x.bin': b'\0\1\2' * 50})
for how in ('ok', 'mangle'):
    mode['how'] = how
    if how == 'mangle': os.replace('contract.docx', 'contract2.docx')
    f = 'contract.docx' if how == 'ok' else 'contract2.docx'
    o = tr(f, engine='google' if how == 'ok' else 'libre'); x = part(o, 'word/document.xml'); t = text(x)
    has('docx ' + how, t, ru('The rental agreement'), ru('The tenant must pay the full rent before the fifth day of the month.'), ru('our site'), ru('Added words'), ru('Cell one'), '42', ru('Inside the box'))
    root = ET.fromstring(x); w = '{http://schemas.openxmlformats.org/wordprocessingml/2006/main}'
    check('  the link holds its words', text(ET.tostring(root.find(f'.//{w}hyperlink')).decode()) == ru('the fifth day'), x)
    if how == 'ok': check('  bold is where it was', [''.join(e.itertext()) for e in root.iter(w + 'r') if e.find(f'{w}rPr/{w}b') is not None] == [ru('the full rent')], x)
    check('  nothing doubled or lost', all(sum(1 for _ in root.iter(w + n)) == k for n, k in {'footnoteReference': 1, 'tab': 1, 'txbxContent': 1, 'fldChar': 6, 'instrText': 2, 'del': 1, 'ins': 1, 'sectPr': 1, 'tbl': 1, 'hyperlink': 1, 'p': 9}.items()), x)
    kinds = [e.get(w + 'fldCharType') for e in root.iter(w + 'fldChar')]
    check('  fields open and close in order', kinds == ['begin', 'separate', 'end'] * 2, kinds)
    has('docx', part(o, 'word/header1.xml'), ru('Top of the page')); has('docx', part(o, 'word/footnotes.xml'), ru('A small note'), 'footnoteRef'); has('docx', part(o, 'word/styles.xml'), 'w:val="ru"')
    check('  other parts are the same', zipfile.ZipFile(o).read('word/media/x.bin') == b'\0\1\2' * 50)
mode['how'] = 'ok'
code, said = run('translate', 'contract (ru).docx', '--to', 'ar', '--engine', 'google'); check('right to left', code == 0, said)
x = part('contract (ru) (ar).docx', 'word/document.xml'); check('  paragraphs and tables turn', '<w:bidi' in x and '<w:rtl' in x and '<w:bidiVisual' in x)

# ---- powerpoint
A_ = 'xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"'
slide = f'<p:sld {A_}><p:cSld><p:spTree><p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/><p:sp><p:nvSpPr><p:cNvPr id="2" name="t"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="3000000" cy="600000"/></a:xfrm></p:spPr><p:txBody><a:bodyPr/><a:p><a:pPr lvl="0"/><a:r><a:rPr lang="en-US" sz="2400"/><a:t>Our yearly </a:t></a:r><a:r><a:rPr lang="en-US" sz="2400" b="1"/><a:t>results</a:t></a:r><a:br/><a:r><a:rPr lang="en-US" sz="2400"><a:hlinkClick r:id="rId2"/></a:rPr><a:t>see online</a:t></a:r><a:endParaRPr lang="en-US"/></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>'
zipped('talk.pptx', {'[Content_Types].xml': TYPES % f'<Override PartName="/ppt/presentation.xml" ContentType="{M}presentationml.presentation.main+xml"/><Override PartName="/ppt/slides/slide1.xml" ContentType="{M}presentationml.slide+xml"/>', '_rels/.rels': rels(('rId1', 'officeDocument', 'ppt/presentation.xml', '')),
    'ppt/presentation.xml': f'<p:presentation {A_}><p:sldIdLst><p:sldId id="256" r:id="rId1"/></p:sldIdLst><p:sldSz cx="9144000" cy="6858000"/></p:presentation>', 'ppt/_rels/presentation.xml.rels': rels(('rId1', 'slide', 'slides/slide1.xml', '')), 'ppt/slides/slide1.xml': slide, 'ppt/slides/_rels/slide1.xml.rels': rels(('rId2', 'hyperlink', 'https://example.com', ' TargetMode="External"'))})
x = part(tr('talk.pptx', '--agree', engine='deepl'), 'ppt/slides/slide1.xml')
has('pptx', text(x), ru('Our yearly results')); a = '{http://schemas.openxmlformats.org/drawingml/2006/main}'
runs = {''.join(e.itertext()): e.find(a + 'rPr') for e in ET.fromstring(x).iter(a + 'r')}
check('  bold and link kept', runs[ru('results')].get('b') == '1' and runs[ru('see online')].find(a + 'hlinkClick') is not None and '<a:br' in x, x)

# ---- excel
S = 'xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"'
strings = ['Product name', 'Paid', 'Red apples', 'Item']
sheet = f'<worksheet {S}><sheetData><row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>3</v></c></row><row r="2"><c r="A2" t="s"><v>2</v></c><c r="B2" t="s"><v>1</v></c><c r="C2"><v>12.5</v></c><c r="D2"><f>COUNTIF(B:B,"Paid")+SUM(\'My data\'!C2)</f><v>1</v></c><c r="E2" t="inlineStr"><is><t>Written inside</t></is></c></row></sheetData></worksheet>'
zipped('stock.xlsx', {'[Content_Types].xml': TYPES % f'<Override PartName="/xl/workbook.xml" ContentType="{M}spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="{M}spreadsheetml.worksheet+xml"/><Override PartName="/xl/sharedStrings.xml" ContentType="{M}spreadsheetml.sharedStrings+xml"/>', '_rels/.rels': rels(('rId1', 'officeDocument', 'xl/workbook.xml', '')),
    'xl/workbook.xml': f'<workbook {S}><sheets><sheet name="My data" sheetId="1" r:id="rId1"/></sheets></workbook>', 'xl/_rels/workbook.xml.rels': rels(('rId1', 'worksheet', 'worksheets/sheet1.xml', ''), ('rId2', 'sharedStrings', 'sharedStrings.xml', '')), 'xl/worksheets/sheet1.xml': sheet,
    'xl/sharedStrings.xml': f'<sst {S}>' + ''.join(f'<si><t>{s}</t></si>' for s in strings[:2]) + '<si><r><t>Red </t></r><r><rPr><b/></rPr><t>apples</t></r></si><si><t>Item</t></si></sst>'})
o = tr('stock.xlsx'); x = part(o, 'xl/sharedStrings.xml'); s = part(o, 'xl/worksheets/sheet1.xml')
has('xlsx', x, ru('Product name'), '>Paid<', ru('apples'), '<b'); has('xlsx', s, 'COUNTIF(B:B,"Paid")+SUM(\'My data\'!C2)', '<v>12.5</v>', ru('Written inside')); has('xlsx', part(o, 'xl/workbook.xml'), 'name="My data"')

# ---- opendocument
O = ' '.join(f'xmlns:{k}="urn:oasis:names:tc:opendocument:xmlns:{v}:1.0"' for k, v in {'office': 'office', 'text': 'text', 'table': 'table', 'style': 'style', 'fo': 'xsl-fo-compatible'}.items()) + ' xmlns:xlink="http://www.w3.org/1999/xlink"'
def odf(name, kind, body): zipped(name, {'mimetype': 'application/vnd.oasis.opendocument.' + kind, 'META-INF/manifest.xml': f'<manifest:manifest xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0"><manifest:file-entry manifest:full-path="/" manifest:media-type="application/vnd.oasis.opendocument.{kind}"/><manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/></manifest:manifest>', 'content.xml': f'<office:document-content {O}><office:body>{body}</office:body></office:document-content>'})
odf('letter.odt', 'text', '<office:text><text:h text:outline-level="1">Dear friend</text:h><text:p>We are <text:span text:style-name="T1">very happy</text:span> to <text:a xlink:href="https://example.com">invite you</text:a><text:line-break/>to dinner<text:tab/>tonight</text:p></office:text>')
x = part(tr('letter.odt'), 'content.xml')
has('odt', x, ru('Dear friend'), f'text:style-name="T1">{ru("very happy")}</text:span>', f'xlink:href="https://example.com">{ru("invite you")}</text:a>', '<text:line-break', '<text:tab')
check('  mimetype comes first, stored', (lambda i: (i.filename, i.compress_type) == ('mimetype', 0))(zipfile.ZipFile('letter (ru).odt').infolist()[0]))
odf('list.ods', 'spreadsheet', '<office:spreadsheet><table:table table:name="One"><table:table-row><table:table-cell office:value-type="string"><text:p>Green tea</text:p></table:table-cell><table:table-cell office:value-type="float" office:value="3"><text:p>3 pieces</text:p></table:table-cell><table:table-cell table:formula="of:=[.A1]" office:value-type="string"><text:p>Green tea</text:p></table:table-cell></table:table-row></table:table></office:spreadsheet>')
x = part(tr('list.ods'), 'content.xml'); has('ods', x, ru('Green tea'), 'of:=[.A1]', '>3 pieces<', 'table:name="One"'); check('  the formula cell is left', '>Green tea<' in x)

# ---- epub
X = '<html xmlns="http://www.w3.org/1999/xhtml"><head><title>One</title></head><body><h1>Chapter one</h1><p>It was a <em>dark</em> night.</p><img src="a.png" alt=""/></body></html>'
zipped('book.epub', {'mimetype': 'application/epub+zip', 'META-INF/container.xml': '<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container" version="1.0"><rootfiles><rootfile full-path="O/b.opf" media-type="application/oebps-package+xml"/></rootfiles></container>',
    'O/b.opf': '<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="i"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:identifier id="i">x</dc:identifier><dc:title>The night</dc:title><dc:language>en</dc:language></metadata><manifest><item id="a" href="a%20b.xhtml" media-type="application/xhtml+xml"/><item id="n" href="t.ncx" media-type="application/x-dtbncx+xml"/></manifest><spine toc="n"><itemref idref="a"/></spine></package>',
    'O/a b.xhtml': X, 'O/t.ncx': '<ncx xmlns="http://www.daisy.org/z3986/2005/ncx/"><navMap><navPoint id="1"><navLabel><text>Chapter one</text></navLabel><content src="a%20b.xhtml"/></navPoint></navMap></ncx>'})
o = tr('book.epub', '--agree', engine='llm'); has('epub', part(o, 'O/a b.xhtml'), ru('Chapter one'), f'<em>{ru("dark")}</em>', 'alt=""/>', 'lang="ru"'); has('epub', part(o, 'O/b.opf'), ru('The night'), '>ru<'); has('epub', part(o, 'O/t.ncx'), ru('Chapter one')); ET.fromstring(part(o, 'O/a b.xhtml'))

# ---- pdf
def pdf(name, content, extra='', fonts='<</F 5 0 R/B 6 0 R>>', page='', more=()):
    c = content.encode('latin-1')
    objs = [b'<</Type/Catalog/Pages 2 0 R>>', b'<</Type/Pages/Kids[3 0 R]/Count 1>>', f'<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]{page}/Contents 4 0 R/Resources<</Font{fonts}{extra}>>>>'.encode(), b'<</Length %d>>stream\n' % len(c) + c + b'\nendstream', b'<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>', b'<</Type/Font/Subtype/Type1/BaseFont/Helvetica-Bold/Encoding/WinAnsiEncoding>>', *more]
    out, at = b'%PDF-1.5\n', []
    for i, o in enumerate(objs): at.append(len(out)); out += b'%d 0 obj\n' % (i + 1) + o + b'\nendobj\n'
    x = len(out)
    open(name, 'wb').write(out + b'xref\n0 %d\n0000000000 65535 f \n' % (len(objs) + 1) + b''.join(b'%010d 00000 n \n' % a for a in at) + b'trailer<</Size %d/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF' % (len(objs) + 1, x))
def words(f):
    t = os.path.splitext(f)[0] + '.txt'
    if os.path.exists(t): os.remove(t)
    code, said = run('convert', f, '--to', 'txt'); check(f'  {f} can be read', code == 0, said); s = read(t); os.remove(t); return re.sub(r'\s+', ' ', s)
pdf('paper.pdf', '0.9 0.95 1 rg 40 640 515 110 re f 0 g\nBT /B 24 Tf 60 780 Td (Annual report) Tj ET\nBT /F 12 Tf 60 720 Td 15 TL (This paragraph has three lines that belong together, and the) Tj T* (translation has to take all of them as one text and put it) Tj T* (back in the same place.) Tj ET\nBT /F 12 Tf 60 600 Td (Second paragraph stands alone.) Tj ET\nBT /F 10 Tf 500 40 Td (12) Tj ET\n1 0 0 RG 60 500 200 60 re S')
o = tr('paper.pdf'); s = words(o)
has('pdf', s, ru('Annual report'), ru('This paragraph has three lines'), ru('put it back in the same place.'), ru('Second paragraph stands alone.'), '12')
check('  the old words are gone', not re.search('[a-z]{3}', s), s)
check('  the paragraph went as one text', any('and the translation has' in s for p, q, h in heard if q for s in q.get('q', [])))
o = tr('paper.pdf', '--as', 'docx'); has('pdf as docx', text(part(o, 'word/document.xml')), ru('Annual report'), ru('Second paragraph stands alone.'))
o = tr('contract2.docx', '--as', 'txt'); has('docx as txt', read(o), ru('The rental agreement'), ru('Cell one'))
pdf('empty.pdf', '1 0 0 RG 60 500 200 60 re S')
code, said = run('translate', 'empty.pdf', '--to', 'ru', '--engine', 'google'); check('a page without text says so', code != 0 and 'Searchable' in said, said)

# ---- one word asked for once, the busy, the spent, the odd
heard.clear(); write('same.txt', 'The very same line\n\n' * 300); tr('same.txt'); check('300 equal paragraphs are asked for once', sum(len(q['q']) for p, q, h in heard if q) == 1)
mode.update(how='busy', left=2); write('busy.txt', 'Please wait for me a little'); tr('busy.txt', engine='deepl'); mode['how'] = 'ok'
for how, says, engine in (('spent', 'used up', 'deepl'), ('moved', "doesn't follow", 'google'), ('nonsense', 'something else', 'google')):
    mode['how'] = how; write(how + '.txt', f'A text for the {how} service'); code, said = run('translate', how + '.txt', '--to', 'ru', '--engine', engine)
    check(f'a service that is {how}: a plain sentence and no file', code != 0 and says in said and not os.path.exists(how + ' (ru).txt'), said)
mode['how'] = 'ok'; write('key.txt', 'A text for a wrong key')
code, said = run('translate', 'key.txt', '--to', 'ru', '--engine', 'google', env={**env, 'CONVERTINO_GOOGLE_KEY': 'wrong-secret'}); check('a wrong key is not repeated', code != 0 and "didn't accept the key" in said and 'wrong-secret' not in said, said)
bare = {k: v for k, v in env.items() if not k.endswith('_KEY')}
code, said = run('translate', 'key.txt', '--to', 'ru', '--engine', 'google', env=bare); check('no key', code != 0 and 'your own API key' in said, said)
code, said = run('translate', '--key', 'google', env=bare, feed=KEYS['google'].encode() + b'\n'); check('a key kept from standard input', code == 0 and KEYS['google'] not in said, said)
kept = glob.glob('settings/keys/*'); check('  in a file of its own', len(kept) == 1 and (KEYS['google'].encode() not in open(kept[0], 'rb').read() if os.name == 'nt' else os.stat(kept[0]).st_mode & 0o77 == 0), kept)
code, said = run('translate', 'key.txt', '--to', 'ru', '--engine', 'google', env=bare); check('  and used', code == 0, said)
run('translate', '--key', 'google', env=bare, feed=b'\n'); check('  and forgotten', not glob.glob('settings/keys/*'))
check('no key in the log', not any(k in open(f, 'rb').read().decode('latin-1') for f in glob.glob('settings/**/*', recursive=True) if os.path.isfile(f) for k in KEYS.values()))
code, said = run('translate', 'key.txt', '--to', 'ru', '--engine', 'libre', env={**env, 'CONVERTINO_LIBRE_URL': 'http://example.com'}); check('plain http to the internet is refused', code != 0 and 'https' in said, said)
code, said = run('translate', '--languages', '--engine', 'deepl'); check('languages of an engine', code == 0 and 'Русский' in said and 'from only' in said, said)
code, said = run('translate', '--languages'); check('languages on this computer', code == 0 and 'Azərbaycanca' in said and len(said.splitlines()) > 40, said)
code, said = run('translate', 'note.txt', '--to', 'klingonese'); check('a language that is none', code == 2, said)

# ---- what a review found: one check each
def put(name, src, change): zipped(name, {n: change[n] if n in change else zipfile.ZipFile(src).read(n) for n in [*zipfile.ZipFile(src).namelist(), *(n for n in change if n not in zipfile.ZipFile(src).namelist())]})
write('cut.html', '<p>' + 'plain ' * 282 + 'end. <b>' + 'This bold sentence goes on for quite a while without an end ' * 6 + 'indeed.</b></p>')
out = read(tr('cut.html')); check('a cut beside a space', out.count(ru('plain')) == 282 and out.count(ru('This bold')) == 6 and '</b></p>' in out, out[-300:])
write('empty.html', '<meta charset="utf-8"><p><a name="top"></a>First <i class="fa fa-star"></i> words <a id="note1"></a>here<b></b>.</p><p><a href="/home"><span class="icon" title="Go home"></span></a> Second &check; line &lpar;x&rpar; &copy 2024 &nosuch; &#147;said&#148; &amp;copy;</p>')
out = read(tr('empty.html')); has('empty elements', out, '<a name="top"></a>', '<i class="fa fa-star"></i>', '<a id="note1"></a>', f'<a href="/home"><span class="icon" title="{ru("Go home")}"></span></a>'); has('references', out, '✓', '(' + ru('x') + ')', '© 2024', '&amp;' + ru('nosuch') + ';', '“' + ru('said') + '”', '&amp;' + ru('copy') + ';')
open('latin.html', 'wb').write(b'<html><head><meta charset="iso-8859-1"></head><body><p>It costs \x80 5 \x96 \x93cheap\x94</p></body></html>')
has('latin1 is windows-1252', read(tr('latin.html')), '€ 5 – “' + ru('cheap') + '”')
write('more.md', 'Look at [Convertino] and [the docs][] or [this one][x]. It costs \\$5 and \\~\\~not struck\\~\\~ here <a name="x"></a>.\n\n+-------+-------+\n| Alpha | Beta  |\n+=======+=======+\n| one   | two   |\n+-------+-------+\n\nLast words\n\n<div><a name="y"></a>Raw words</div>\n\n[convertino]: https://example.com/c\n[the docs]: https://example.com/d\n[x]: https://example.com/x\n')
code, said = run('translate', 'more.md', '--to', 'ru', '--engine', 'google'); out = read('more (ru).md')
has('links by their words', out, f'[{ru("Convertino")}][Convertino]', f'[{ru("the docs")}][the docs]', f'[{ru("this one")}][x]', '\n[the docs]: https://example.com/d'); has('escapes', out, '\\$5', '\\~\\~' + ru('not struck') + '\\~\\~', '<a name="x"></a>', '<a name="y"></a>' + ru('Raw words'))
check('a grid table stays whole and is mentioned', '\n| Alpha | Beta  |\n+=======+=======+\n| one   | two   |\n+-------+-------+\n' in out and ru('Last words') in out and '1 table drawn' in said, out + said)
write('tag.md', 'Write <kbd>x</kbd> and `code one` before the words that matter most here.\n'); write('one.txt', 'Put the mark <1> before it\n')
mode['how'] = 'unclosed'; out = read(tr('tag.md')); has('an end tag lost after code', out, '`code one`', ru('before the words that matter most here.')); mode['how'] = 'ok'
check('a <1> of the author', '<1>' in read(tr('one.txt', engine='llm')), read('one (ru).txt'))
mode['how'] = 'blank'; heard.clear(); write('blank.txt', 'This one is fine\n\nBLANK for this one\n'); code, said = run('translate', 'blank.txt', '--to', 'ru', '--engine', 'google'); mode['how'] = 'ok'
check('an empty answer: asked again, then the original', code == 0 and ru('This one is fine') in read('blank (ru).txt') and 'BLANK for this one' in read('blank (ru).txt') and '1 paragraph couldn' in said and len(heard) == 2, said)
tr('blank.txt'); check('  and not remembered', ru('BLANK for this one') in read('blank (ru) (2).txt'))
put('tab.pptx', 'talk.pptx', {'ppt/slides/slide1.xml': slide.replace('Our yearly ', 'Our\tyearly ')}); x = part(tr('tab.pptx', engine='deepl'), 'ppt/slides/slide1.xml'); has('a tab in a slide', x, ru('Our'), '\t', ru('yearly'))
# the second round
mode['how'] = 'late'; write('late.md', 'Never run `code one` as the root user here.\n'); has('an end tag that moved', read(tr('late.md')), '`code one` ' + ru('as the root user here.')); mode['how'] = 'ok'
mode['how'] = 'glue'; write('glue.md', 'First run `code one` and see https://example.com/a?b=1 before the end.\n'); has('spaces beside code and addresses', read(tr('glue.md')), f'{ru("First run")} `code one` {ru("and see")} https://example.com/a?b=1 {ru("before the end.")}'); mode['how'] = 'ok'
write('foot.md', '# The details {#details}\n\nWords with a note.[^1]\n\n[^1]: The footnote has words.\n')
has('a footnote in one line, the name of a heading', read(tr('foot.md')), '# ' + ru('The details') + ' {#details}', '[^1]: ' + ru('The footnote has words.'))
exact = ['DE89370400440532013000', 'DE89 3704 0044 0532 0130 00', 'https://docs.google.com/document/d/1aBcD3FgHiJkLmNoPq_-abc/edit?usp=sharing#h=9x', '9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08', 'anna.b+c@example.co.uk', '+49 30 1234567', 'C:\\Data\\report_2024.pdf', 'INV-2024-117', '4012888']
write('exact.txt', '\n\n'.join(f'Please look at {x} before Monday' for x in exact) + '\n\nThe hall has 250 seats and 1,500 lamps')
for e in KEYS:
    mode['how'] = 'digits'; out = read(tr('exact.txt', engine=e)); mode['how'] = 'ok'
    has(f'numbers and addresses, {e}', out, *(f'{ru("Please look at")} {x} {ru("before Monday")}' for x in exact), f'{ru("The hall has")} 250 {ru("seats and")} 1,500 {ru("lamps")}')
write('native.txt', 'The hall has ۳۲۰ seats and ٤٥٠٠٠ lamps since १९७५')
mode['how'] = 'digits'; out = read(tr('native.txt')); mode['how'] = 'ok'; has('Persian, Arabic and Hindi digits', out, '320', '45000', '1975', ru('seats and'))
# big and honest, and small and not: known before anything is sent
words = ['Red apple', 'Green tea', 'Black coffee', 'White bread', 'Paid in full', 'Not paid', 'Next week']; import random; random.seed(1)
put('big.xlsx', 'stock.xlsx', {'xl/worksheets/sheet1.xml': f'<worksheet {S}><sheetData>' + ''.join(f'<row r="{y}">' + ''.join(f'<c r="{c}{y}" t="inlineStr"><is><t>{random.choice(words)}</t></is></c>' for c in 'ABCDEFGHIJKL') + '</row>' for y in range(1, 60001)) + '</sheetData></worksheet>'})
t = time.time(); x = part(tr('big.xlsx'), 'xl/worksheets/sheet1.xml'); check(f'720,000 cells ({time.time() - t:.1f} s)', x.count('<is>') == 720000 and x.count('>' + ru('Red apple')) > 90000)
put('film.xlsx', 'stock.xlsx', {'xl/media/film.bin': bytes(300 << 20)}); heard.clear()
code, said = run('translate', 'film.xlsx', '--to', 'ru', '--engine', 'google'); check('too much beside the text: refused before anything is sent', code != 0 and 'unpacks to more' in said and not heard, said)
# two tables with one heading in common, filters, and a workbook without calcPr
heads = [['Price', 'Cost'], ['Price', 'Name']]
def tab(i, h, more=''): return f'<table {S} id="{i}" name="T{i}" displayName="T{i}" ref="A1:B2"><autoFilter ref="A1:B2">{more}</autoFilter><tableColumns count="2">' + ''.join(f'<tableColumn id="{k + 1}" name="{n}"/>' for k, n in enumerate(h)) + '</tableColumns></table>'
def sheet_(rows): return f'<worksheet {S}><sheetData>' + ''.join(f'<row r="{y + 1}">' + ''.join(f'<c r="{"AB"[k]}{y + 1}" t="inlineStr"><is>{v}</is></c>' for k, v in enumerate(r_)) + '</row>' for y, r_ in enumerate(rows)) + '</sheetData></worksheet>'
def t_(s): return f'<t>{s}</t>'
put('tables.xlsx', 'stock.xlsx', {'xl/workbook.xml': f'<workbook {S}><sheets><sheet name="A" sheetId="1" r:id="rId1"/></sheets><externalReferences><externalReference r:id="rId9"/></externalReferences></workbook>',
    'xl/worksheets/sheet1.xml': sheet_([map(t_, heads[0]), map(t_, ['Paid already', 'Open still'])]), 'xl/worksheets/sheet2.xml': sheet_([map(t_, heads[1]), ['<r><t>Pri</t></r><r><rPr><b/></rPr><t>ce</t></r>', t_('Other words')]]),
    'xl/tables/table1.xml': tab(1, heads[0], '<filterColumn colId="0"><filters><filter val="Paid already"/></filters></filterColumn><filterColumn colId="1"><customFilters><customFilter val="Open*"/></customFilters></filterColumn>'), 'xl/tables/table2.xml': tab(2, heads[1])})
mode['how'] = 'same'; o = tr('tables.xlsx'); mode['how'] = 'ok'; ns = '{http://schemas.openxmlformats.org/spreadsheetml/2006/main}'
for i in (1, 2):
    row = [''.join(c.itertext()) for c in next(ET.fromstring(part(o, f'xl/worksheets/sheet{i}.xml')).iter(ns + 'row'))]; names = [c.get('name') for c in ET.fromstring(part(o, f'xl/tables/table{i}.xml')).iter(ns + 'tableColumn')]
    check(f'table {i}: columns are called what their cells say', row == names and len(set(names)) == 2, (row, names))
check('  what can change does', ru('Name') in part(o, 'xl/tables/table2.xml')); has('filtered words stay', part(o, 'xl/worksheets/sheet1.xml'), 'Paid already')
check('  the workbook keeps its order', [e.tag.split('}')[1] for e in ET.fromstring(part(o, 'xl/workbook.xml'))] == ['sheets', 'externalReferences', 'calcPr'])
# keys and servers
second = Server(('127.0.0.1', 0), Service); threading.Thread(target=second.serve_forever, daemon=True).start(); TWO = f'http://127.0.0.1:{second.server_address[1]}'
none = {k: v for k, v in bare.items() if not k.endswith('_URL')}
code, said = run('translate', '--url', AT, '--key', 'libre', env=none, feed=KEYS['libre'].encode() + b'\n'); check('a key for one server', code == 0 and AT in said, said)
code, said = run('translate', 'key.txt', '--to', 'ru', '--url', AT + '/', '--engine', 'libre', env=none); check('  goes there, --url before --engine too', code == 0, said)
for e, what in ((none, 'a kept key'), (env, 'a key from a variable')):
    heard.clear(); code, said = run('translate', 'key.txt', '--to', 'ru', '--engine', 'libre', '--url', TWO, env=e)
    check(f'  {what} goes nowhere else', code != 0 and heard and not any('api_key' in (q or {}) or KEYS['libre'] in str(h) for p, q, h in heard), said)
second.shutdown()
heard.clear(); t = time.time()
code, said = run('translate', 'key.txt', '--to', 'ru', '--engine', 'llm', '--url', 'https://192.0.2.1/v1', env=none); check('no model is asked for before the yes', code != 0 and '--agree' in said, said)
code, said = run('translate', '--languages', '--engine', 'libre', '--url', 'https://192.0.2.1', env=none); check('  and no languages', code != 0 and '--agree' in said and time.time() - t < 15, said)
code, said = run('translate', '--languages', '--engine', 'google', env={**env, 'CONVERTINO_APPDATA': os.path.join(HERE, 'fresh')}); check('  nor at a company', code != 0 and '--agree' in said and not heard, said)

if sys.platform == 'linux': # a keychain of its own: the key goes in through its input, and nothing says no when there is no folder yet
    os.makedirs('bin'); write('bin/secret-tool', '#!/bin/sh\necho "$@" >> "$SEEN"\nfor last; do :; done\ncase $1 in store) cat > "$SEEN.$last";; lookup) cat "$SEEN.$last";; esac\n'); os.chmod('bin/secret-tool', 0o755)
    chain = {**{k: v for k, v in none.items() if not k.startswith(('XDG_', 'CONVERTINO_APPDATA'))}, 'HOME': HERE + '/home', 'SEEN': HERE + '/seen', 'PATH': HERE + '/bin:' + os.environ['PATH']}
    code, said = run('translate', '--key', 'libre', '--url', AT, env=chain, feed=b'chain-pass\n'); check('a key in the keychain', code == 0 and 'chain-pass' not in read('seen') + said and not glob.glob('home/**/*.key', recursive=True), said)

# ---- files made to hurt
def refused(f, *more, says=''):
    t = time.time(); code, said = run('translate', f, '--to', 'ru', '--engine', 'google', *more)
    stem, ext = os.path.splitext(f)
    check(f'{f} is refused, not a crash ({time.time() - t:.1f} s)', code not in (0, 134, 139) and code >= 0 and code < 1 << 16 and 'Unhandled' not in said and says in said and not os.path.exists(f'{stem} (ru){ext}'), f'{code} {said[:600]}')
with zipfile.ZipFile('contract2.docx') as z: good = {n: z.read(n) for n in z.namelist()}
write('secret.key', 'TOP SECRET')
zipped('xxe.docx', {**good, 'word/document.xml': f'<!DOCTYPE d [<!ENTITY x SYSTEM "file:///{HERE}/secret.key">]><w:document {W_}><w:body><w:p>{r("Hello &x; there")}</w:p></w:body></w:document>'}); refused('xxe.docx')
zipped('deep.docx', {**good, 'word/document.xml': f'<w:document {W_}><w:body>' + '<w:sdt><w:sdtContent>' * 60000 + '</w:sdtContent></w:sdt>' * 60000 + '</w:body></w:document>'}); refused('deep.docx')
zipped('bomb.docx', {**good, 'word/document.xml': f'<w:document {W_}><w:body><w:p>{r("Hello there")}</w:p>'.encode() + b' ' * (400 << 20) + b'</w:body></w:document>'}); refused('bomb.docx')
zipped('zeros.docx', {**good, 'word/media/z.bin': bytes(300 << 20)}); refused('zeros.docx')
zipped('many.pptx', {**{n: zipfile.ZipFile('talk.pptx').read(n) for n in zipfile.ZipFile('talk.pptx').namelist()}, **{f'ppt/slides/slide{i}.xml': f'<p:sld {A_}>' + '<a:p/>' * 700_000 + '</p:sld>' for i in range(2, 32)}}); refused('many.pptx', says='unpacks')
open('junk.docx', 'wb').write(os.urandom(5000)); refused('junk.docx'); open('junk.pdf', 'wb').write(b'%PDF-1.4\n' + os.urandom(5000)); refused('junk.pdf'); open('junk.epub', 'wb').write(b'PK\3\4' + os.urandom(999)); refused('junk.epub')
write('nest.html', '<b><i>' * 40000 + 'word here' + '</i></b>' * 40000); t = time.time(); code, said = run('translate', 'nest.html', '--to', 'ru', '--engine', 'google'); check(f'80000 nested tags ({time.time() - t:.1f} s)', 0 <= code < 1 << 16 and code < 128 and 'Unhandled' not in said and time.time() - t < 60, f'{code} {said[:500]}')
write('nest.md', '> ' * 5000 + 'word here\n\n' + '[' * 20000 + 'word'); t = time.time(); code, said = run('translate', 'nest.md', '--to', 'ru', '--engine', 'google'); check(f'deep markdown ({time.time() - t:.1f} s)', 0 <= code < 128 and 'Unhandled' not in said and time.time() - t < 60, f'{code} {said[:500]}')
pdf('loop.pdf', 'BT /F 12 Tf 60 700 Td (Round and round) Tj ET /X Do', extra='/XObject<</X 7 0 R>>', more=[b'<</Type/XObject/Subtype/Form/BBox[0 0 100 100]/Resources<</XObject<</X 7 0 R>>>>/Length 5>>stream\n/X Do\nendstream'])
t = time.time(); code, said = run('translate', 'loop.pdf', '--to', 'ru', '--engine', 'google'); check(f'a form that draws itself ({time.time() - t:.1f} s)', 0 <= code < 128 and 'Unhandled' not in said, f'{code} {said[:500]}')

# ---- stopped half way: no file, no leftovers
mode['how'] = 'slow'; write('long.txt', '\n\n'.join(f'Paragraph number {i} says ' + 'something quite different ' * 40 for i in range(300)))
flags = {'creationflags': subprocess.CREATE_NEW_PROCESS_GROUP} if os.name == 'nt' else {}
p = subprocess.Popen([BIN, 'translate', 'long.txt', '--to', 'ru', '--engine', 'google'], env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, **flags)
time.sleep(4)
check('still at it', p.poll() is None)
p.send_signal(signal.CTRL_BREAK_EVENT if os.name == 'nt' else signal.SIGINT)
try: p.wait(15)
except subprocess.TimeoutExpired: p.kill(); raise SystemExit('FAIL: it does not stop')
check(f'stopped ({p.returncode})', p.returncode != 0); check('  and left no file', glob.glob('long*') == ['long.txt'] and not left(), (glob.glob('long*'), left()))
mode['how'] = 'ok'
# text kept in the cells the way some programs write it, next to an array formula whose answers look just the same
src = zipfile.ZipFile('stock.xlsx'); sheet = '<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1" t="str"><v>Typed text</v></c><c r="B1" t="str"><f t="array" ref="B1:B2">A1:A2</f><v>First answer</v></c></row><row r="2"><c r="A2" t="str"><v>Another text</v></c><c r="B2" t="str"><v>Second answer</v></c></row></sheetData></worksheet>'
zipped('spill.xlsx', {n: sheet if n == 'xl/worksheets/sheet1.xml' else src.read(n) for n in src.namelist()})
s = part(tr('spill.xlsx'), 'xl/worksheets/sheet1.xml')
has('text cells beside an array formula', s, ru('Typed text'), ru('Another text'), 'First answer', 'Second answer', 'ref="B1:B2"')
# kinds it can't write back itself: the ring still opens, and they translate into another format
open('sales.csv', 'w', encoding='utf-8').write('name,sum\nGood morning,1\nBlue house,2\n')
for f in ('sales.csv', 'note.txt', 'book.epub'):
    p = subprocess.run([BIN, 'actions', f], capture_output=True, timeout=60)
    check(f'actions for {f}', p.returncode == 0 and b'to-' in p.stdout, (p.stdout + p.stderr)[:300])
out = tr('sales.csv', '--as', 'xlsx', '--agree')
check('csv into a translated xlsx', any(ru('Good morning') in zipfile.ZipFile(f).read(n).decode('utf-8', 'replace') for f in glob.glob('sales*.xlsx') for n in zipfile.ZipFile(f).namelist()), out)
check('originals untouched', read('note.txt').startswith('Good morning') and zipfile.ZipFile('book.epub').read('O/a b.xhtml').decode() == X)

if os.environ.get('CONVERTINO_TRANSLATE_LOCAL'):
    write('real.txt', 'Turn off the power before you open the cover.\n')
    code, said = run('translate', 'real.txt', '--to', 'az', limit=600); check('on this computer', code == 0, said); print('    ', read('real (az).txt').strip())
    write('law.txt', 'If either party fails to perform any of its obligations under this contract and such failure continues for a period of thirty days after written notice from the other party specifying the nature of the failure and demanding that it be remedied, the party that is not in default may, without prejudice to any other right or remedy available to it under this contract or under applicable law, terminate this contract with immediate effect by giving a further written notice to the defaulting party, which notice shall state the date of termination and the amount of all sums then due and payable to Rosneft.\n')
    code, said = run('translate', 'law.txt', '--to', 'ru', limit=600); check('a sentence of a hundred words to its end', code == 0 and all(w in read('law (ru).txt') for w in ('дат', 'сумм', 'Роснефт')), said + read('law (ru).txt'))
    write('exact2.txt', '\n\n'.join(f'Please transfer the money to {x} before the end of the month.' for x in exact)); code, said = run('translate', 'exact2.txt', '--to', 'ru', limit=600); check('numbers and addresses', code == 0 and all(x in read('exact2 (ru).txt') for x in exact), read('exact2 (ru).txt'))
    write('list.txt', '総務省、法務省、外務省、財務省、文部科学省、厚生労働省、農林水産省、経済産業省、国土交通省、環境省、防衛省、警察庁、金融庁、消費者庁、デジタル庁、復興庁、公正取引委員会、個人情報保護委員会、国税庁、特許庁、気象庁、文化庁および最高裁判所に対して、本日付で通知を行いました。')
    code, said = run('translate', 'list.txt', '--from', 'ja', '--to', 'ru', limit=600); out = read('list (ru).txt'); check('a long Japanese list to its end', code == 0 and 'уведом' in out and all(out.count(w) == 1 for w in ('юстиции', 'Патентн', 'метеорологич', 'Верховн', 'обороны')), out)
check('nothing left in the temporary folder', not left(), left())
print('translate: all good')
E
