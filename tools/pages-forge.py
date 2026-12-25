#!/usr/bin/env python3
"""Files for tools/pages-smoke.sh: PDFs somebody changed after they were signed, and ones where only allowed things followed.
Needs Python and openssl, nothing else. All of it is made for the test; no certificate here is worth anything.

pages-forge.py certs            a test root and people it vouches for, in the current folder
pages-forge.py plain            the PDFs to sign (sign-*.pdf)
pages-forge.py asks <convertino>  whom a check of revocation contacts, by a server that writes down who came
pages-forge.py odd              PDFs with something unusual about their pages, for arranging them
pages-forge.py after            from "sign-* (signed).pdf": bad-*.pdf must count as changed, fine-*.pdf must keep their verdicts"""
import hashlib, os, re, subprocess, sys

def run(*a, data=None):
    p = subprocess.run(a, input=data, capture_output=True, env={**os.environ, 'OPENSSL_CONF': os.path.abspath('req.cnf'), 'MSYS_NO_PATHCONV': '1'})
    if p.returncode: raise SystemExit('%s\n%s' % (' '.join(a), p.stderr.decode(errors='replace')))
    return p.stdout

def cert(name, subject, ext, ca=None, md='sha256', bits=2048):
    open('ext.cnf', 'w').write(ext)
    run('openssl', 'req', '-new', '-newkey', 'rsa:%d' % bits, '-nodes', '-keyout', name + '.key', '-out', name + '.csr', '-subj', subject, '-utf8')
    run('openssl', 'x509', '-req', '-in', name + '.csr', '-days', '3000', '-' + md, '-extfile', 'ext.cnf', '-out', name + '.pem', *(['-CA', ca + '.pem', '-CAkey', ca + '.key', '-CAcreateserial'] if ca else ['-key', name + '.key']))
    if ca: run('openssl', 'pkcs12', '-export', '-inkey', name + '.key', '-in', name + '.pem', '-certfile', ca + '.pem', '-out', name + '.p12', '-passout', 'env:CONVERTINO_CERT_PASSWORD')

def certs():
    open('req.cnf', 'w').write('[req]\ndistinguished_name=d\nstring_mask=utf8only\n[d]\n[ca]\ndefault_ca=c\n[c]\ndatabase=index.txt\ncrlnumber=number\ndefault_md=sha256\ndefault_crl_days=3000\npolicy=p\n[p]\n[tsa]\ndefault_tsa=t\n[t]\nserial=ts.srl\ndefault_policy=1.2.3.4\ndigests=sha256\nsigner_digest=sha256\naccuracy=secs:1\ness_cert_id_alg=sha256\ncerts=inter.pem\n')
    open('index.txt', 'w'); open('number', 'w').write('01\n'); open('ts.srl', 'w').write('01\n')
    ca, person = 'basicConstraints=critical,CA:TRUE\nkeyUsage=critical,keyCertSign,cRLSign\n', 'keyUsage=critical,digitalSignature,nonRepudiation\nextendedKeyUsage=%s\n'
    cert('root', '/CN=Smoke Root', ca)
    cert('inter', '/CN=Smoke Issuer', ca, 'root')
    cert('anna', '/CN=Anna Signer', person % '1.3.6.1.5.5.7.3.36', 'inter')
    cert('ben', '/CN=Ben Signer', person % 'emailProtection', 'inter')
    cert('clock', '/CN=Smoke Clock', 'keyUsage=critical,digitalSignature\nextendedKeyUsage=critical,timeStamping\n', 'inter')
    cert('shop', '/CN=www.some-shop.example', person % 'serverAuth,clientAuth', 'inter')
    cert('short', '/CN=Short Key', person % 'emailProtection', 'inter', bits=1024)
    cert('oldinter', '/CN=Old Issuer', ca, 'root', md='sha1')
    cert('old', '/CN=Old Chain', person % 'emailProtection', 'oldinter')
    cert('stranger', '/CN=Stranger', person % 'emailProtection')
    cert('fake', '/CN=Real Name\n  Valid: not changed since it was signed\x1b[32m\u202egnp/CN=Second Name', person % 'emailProtection', 'inter')
    run('openssl', 'ca', '-gencrl', '-cert', 'inter.pem', '-keyfile', 'inter.key', '-out', 'inter.crl')
    # somebody else's list with Anna's number on it, in the name of nobody she knows
    number = run('openssl', 'x509', '-in', 'anna.pem', '-noout', '-serial').decode().strip().split('=')[1]
    open('index.txt', 'w').write('R\t400101000000Z\t250101000000Z\t%s\tunknown\t/CN=Anna\n' % number)
    for ca in ('oldinter', 'inter'): run('openssl', 'ca', '-gencrl', '-cert', ca + '.pem', '-keyfile', ca + '.key', '-out', ca + '-anna.crl')

# ---------- writing PDFs ----------

b8 = lambda v: v if isinstance(v, bytes) else v.encode('latin-1')
def build(name, objs):
    out, at = b'%PDF-1.7\n%\xe2\xe3\xcf\xd3\n', {}
    for k in sorted(objs): at[k] = len(out); out += b'%d 0 obj\n' % k + b8(objs[k]) + b'\nendobj\n'
    x, n = len(out), max(at) + 1
    out += b'xref\n0 %d\n0000000000 65535 f \n' % n + b''.join(b'%010d 00000 n \n' % at[k] if k in at else b'0000000000 65535 f \n' for k in range(1, n))
    open(name, 'wb').write(out + b'trailer\n<</Size %d/Root 1 0 R/ID[<01><02>]>>\nstartxref\n%d\n%%%%EOF\n' % (n, x))
def stream(s, more=''): return b8('<<%s/Length %d>>stream\n' % (more, len(b8(s)))) + b8(s) + b'\nendstream'
FORM = '/Type/XObject/Subtype/Form/BBox[0 0 595 842]/Resources<</Font<</F 3 0 R>>>>'
line = lambda s: 'BT /F 24 Tf 60 700 Td (%s) Tj ET' % s
FAKE = line('Pay 9999999 EUR')
def two(name, extra={}, cat='', page='', res=''):
    o = {1: '<</Type/Catalog/Pages 2 0 R%s>>' % cat, 2: '<</Type/Pages/Count 2/Kids[4 0 R 5 0 R]>>', 3: '<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>',
         4: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 6 0 R/Resources<</Font<</F 3 0 R>>%s>>%s>>' % (res, page),
         5: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 7 0 R/Resources<</Font<</F 3 0 R>>>>>>', 6: stream(line('Pay 100 EUR')), 7: stream(line('Terms and conditions'))}
    o.update(extra); build(name, o)
def body(b, n):
    """The newest state of an object, as it is written."""
    m = re.findall(rb'(?<![0-9])%d 0 obj\s*(.*?)\s*endobj' % n, b, re.S)
    return m[-1]
put = lambda d, s: d[:-2] + b8(s) + b'>>'
def update(b, new, free=(), more=b'', rows=None, hidden=b'', prev=None):
    """Appends objects {number: text} the proper way; the rest is for doing it not quite properly."""
    prev = prev or int(re.findall(rb'startxref\s+(\d+)', b)[-1]); at = {}
    if not b.endswith(b'\n'): b += b'\n'
    for n, v in new.items(): at[n] = len(b); b += b'%d 0 obj\n' % n + b8(v) + b'\nendobj\n'
    b += hidden
    x = len(b)
    lines = [(n, b'%010d 00000 n \n' % p) for n, p in at.items()] + [(n, b'0000000000 00001 f \n') for n in free] + (rows(at) if rows else [])
    size = max([int(v) for v in re.findall(rb'/Size (\d+)', b)] + [n + 1 for n, _ in lines])
    return b + b'xref\n' + b''.join(b'%d 1\n' % n + r for n, r in sorted(lines, key=lambda l: l[0])) + b'trailer\n<</Size %d/Root 1 0 R/ID[<01><03>]/Prev %d%s>>\nstartxref\n%d\n%%%%EOF\n' % (size, prev, more, x)

def seal(b, new, num, who='ben', more='', ca='inter', kind='/Type/Sig/Filter/Adobe.PPKLite/SubFilter/adbe.pkcs7.detached', trailer=b'', **kw):
    """The same with object num a signature that really holds: whoever attacks may have a certificate this computer trusts, too."""
    room = 20000
    hole = b'<' + b'0' * room + b'>'
    b = update(b, {**new, num: b8('<<%s%s/ByteRange %s/Contents ' % (kind, more, '[' + ' ' * 50 + ']')) + hole + b'>>'}, more=trailer, **kw)
    i = b.rindex(hole); j = i + len(hole); k = b.rindex(b'/ByteRange [', 0, i) + 11
    r = b'[0 %d %d %d]' % (i, j, len(b) - j); b = b[:k] + r.ljust(52) + b[k + 52:]
    data = b[:i] + b[j:]
    if who == 'clock':
        open('q.tsq', 'wb').write(run('openssl', 'ts', '-query', '-digest', hashlib.sha256(data).hexdigest(), '-sha256', '-cert'))
        made = run('openssl', 'ts', '-reply', '-queryfile', 'q.tsq', '-signer', 'clock.pem', '-inkey', 'clock.key', '-section', 't', '-config', 'req.cnf', '-token_out')
    else: made = run('openssl', 'cms', '-sign', '-binary', '-signer', who + '.pem', '-inkey', who + '.key', '-certfile', ca + '.pem', '-md', 'sha256', '-outform', 'DER', data=data)
    return b[:i + 1] + made.hex().encode().ljust(room, b'0') + b[j - 1:]

def der(name, kind): return run('openssl', kind, '-in', name, '-outform', 'DER')

# ---------- the files ----------

def plain():
    two('sign-plain.pdf')
    two('sign-annots.pdf', page='/Annots[6 0 R]')
    two('sign-parent.pdf', {6: stream('/Parent Do'), 8: stream(line('Pay 100 EUR'), FORM)}, res='/XObject<</Parent 8 0 R>>')
    two('sign-field.pdf', {4: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 6 0 R/Resources<</XObject 9 0 R>>>>', 6: stream('/P Do'), 8: stream(line('Pay 100 EUR'), FORM), 9: '<</P 8 0 R>>'}, '/AcroForm<</Fields[9 0 R]>>')
    # an empty signature field that is also the list of graphics states of the page
    two('sign-state.pdf', {4: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 6 0 R/Annots[9 0 R]/Resources<</Font<</F 3 0 R>>/ExtGState 9 0 R>>>>', 6: stream('/V gs ' + line('Pay 100 EUR')), 9: '<</Type/Annot/Subtype/Widget/FT/Sig/T(Later)/Rect[0 0 0 0]/P 4 0 R>>'}, '/AcroForm<</Fields[9 0 R]>>')
    # draws something that isn't there yet
    two('sign-missing.pdf', {6: stream(line('Pay 100 EUR') + ' /X Do')}, res='/XObject<</X 60 0 R>>')
    # one list as the annotations of a page and as the content of the other
    two('sign-shared.pdf', {5: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 8 0 R/Annots 8 0 R/Resources<</Font<</F 3 0 R>>>>>>', 8: '[7 0 R]'})
    two('twice.pdf', {4: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 7 0 R/Contents 6 0 R/Resources<</Font<</F 3 0 R>>>>>>'})
    two('sign-form.pdf', {9: '<</Type/Annot/Subtype/Widget/FT/Sig/T(Later)/F 4/Rect[50 50 250 100]/P 5 0 R>>', 5: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 7 0 R/Annots[9 0 R 10 0 R]/Resources<</Font<</F 3 0 R>>>>>>',
        10: '<</Type/Annot/Subtype/Widget/FT/Tx/T(Sum)/V(100)/F 4/Rect[50 150 250 200]/P 5 0 R>>'}, '/AcroForm 11 0 R')
    b = open('sign-form.pdf', 'rb').read(); open('sign-form.pdf', 'wb').write(update(b, {11: '<</Fields[9 0 R 10 0 R]/SigFlags 1>>', 12: '<</Title(Contract)/ModDate(D:20260101000000Z)>>'}, more=b'/Info 12 0 R'))

def odd():
    """Pages that are listed twice, can't be read, or are said to be more than there are; and an added file with things that exist once."""
    one = {8: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 9 0 R/Resources<</Font<</F 3 0 R>>>>>>'}
    mark = lambda n: stream('BT /F 24 Tf 60 700 Td (Mark %s) Tj 0 -40 Td (This is the text of a page that has enough words on it to be read as text.) Tj ET' % n)
    m = {6: mark('T1'), 7: mark('T2'), 9: mark('T3'), **one}
    two('twice-page.pdf', {**m, 2: '<</Type/Pages/Count 3/Kids[4 0 R 5 0 R 4 0 R]>>'})
    two('no-page.pdf', {**m, 2: '<</Type/Pages/Count 3/Kids[4 0 R 77 0 R 8 0 R]>>'})
    two('stream-page.pdf', {**m, 2: '<</Type/Pages/Count 3/Kids[4 0 R 5 0 R 78 0 R]>>', 78: stream('x', '/Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]')})
    two('loop.pdf', {**m, 2: '<</Type/Pages/Count 3/Kids[4 0 R 5 0 R 2 0 R]>>'})
    two('extras.pdf', {**m, 10: '<</Type/StructTreeRoot/K 11 0 R>>', 11: '<</Type/StructElem/S/P/P 10 0 R/Pg 4 0 R/K 0>>', 12: '<</F 13 0 R>>', 13: '<</T 12 0 R/P 4 0 R/R[0 0 9 9]/N 13 0 R/V 13 0 R>>'}, '/StructTreeRoot 10 0 R/Threads[12 0 R]/Names<</JavaScript<</Names[(a)<</S/JavaScript/JS(1)>>]>>>>')

def after():
    r = lambda n: open('sign-%s (signed).pdf' % n, 'rb').read()
    def bad(n, b): open('bad-%s.pdf' % n, 'wb').write(b)
    def fine(n, b): open('fine-%s.pdf' % n, 'wb').write(b)
    p = r('plain'); page, last, cat = body(p, 4), body(p, 5), body(p, 1); own = max(int(n) for n in re.findall(rb'(\d+) 0 obj', p))
    # where our own signature put its field: the page's list, the form in the catalog
    marks = re.search(rb'/Annots ?\[([^\]]*)\]', last).group(1)
    with_marks = lambda s: last.replace(b'[' + marks + b']', b'[' + marks + b' ' + b8(s) + b']', 1)
    fields = re.search(rb'/Fields ?\[([^\]]*)\]', cat).group(1)
    with_field = lambda s: cat.replace(b'[' + fields + b']', b'[' + fields + b' ' + b8(s) + b']', 1)

    # ---- 1: anybody can append these
    bad('page-as-stream', update(p, {2: '<</Type/Pages/Count 3/Kids[90 0 R 4 0 R 5 0 R]>>', 90: stream('x', '/Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 91 0 R/Resources<</Font<</F 3 0 R>>>>'), 91: stream(FAKE)}))
    bad('count', update(p, {2: '<</Type/Pages/Count 1/Kids[4 0 R 5 0 R]>>'}))
    bad('page-twice', update(p, {2: '<</Type/Pages/Count 3/Kids[4 0 R 5 0 R 4 0 R]>>'}))
    cover = {90: stream('x', '/Type/Annot/Subtype/Stamp/Rect[50 690 400 730]/AP<</N 91 0 R>>'), 91: stream('1 g 0 0 595 842 re f 0 g ' + FAKE, FORM)}
    bad('note-as-stream', update(p, {5: with_marks('90 0 R'), **cover}))
    bad('note', update(p, {5: with_marks('90 0 R'), 90: '<</Type/Annot/Subtype/Stamp/Rect[50 690 400 730]/AP<</N 91 0 R>>>>', 91: cover[91]}))
    bad('content-in-annots', update(r('annots'), {6: stream(FAKE)}))
    bad('called-parent', update(r('parent'), {8: stream(FAKE, FORM)}))
    bad('field-is-resource', update(r('field'), {9: '<</P 90 0 R>>', 90: stream(FAKE, FORM)}))
    bad('key-twice', update(p, {4: page[:-2] + b'/Contents 90 0 R/Contents 6 0 R>>', 90: stream(FAKE)}))
    bad('key-twice-escaped', update(p, {4: page[:-2] + b'/Cont#65nts 90 0 R>>', 90: stream(FAKE)}))
    b = open('twice.pdf', 'rb').read()
    bad('key-twice-signed', seal(b, {1: put(body(b, 1), '/AcroForm<</SigFlags 3/Fields[90 0 R]>>'), 90: '<</FT/Sig/T(One)/V 92 0 R>>'}, 92, 'anna'))
    bad('missing-appears', update(r('missing'), {60: stream('1 g 0 0 595 842 re f 0 g ' + FAKE, FORM)}))
    bad('content', update(p, {6: stream(FAKE)}))
    bad('content-freed', update(p, {}, free=[6]))
    bad('font', update(p, {3: '<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding<</Differences[49/nine]>>>>'}))
    bad('page-turned', update(p, {4: put(page, '/Rotate 180')}))
    bad('open-action', update(p, {1: put(cat, '/OpenAction<</S/JavaScript/JS(app.alert\\(1\\))>>')}))
    bad('other-catalog', update(p, {90: cat}).replace(b'/Root 1 0 R/ID[<01><03>]', b'/Root 90 0 R/ID[<01><03>]'))
    bad('generation', update(p, {90: '<<>>'}, rows=lambda at: [(6, b'%010d 00001 n \n' % at[90])]))
    bad('two-rows', update(p, {90: 'null'}, rows=lambda at: [(6, b'%010d 00000 n \n' % p.rindex(b'6 0 obj')), (6, b'%010d 00000 n \n' % at[90])]))
    bad('loose-object', update(p, {90: 'null'}, hidden=b'6 0 obj\n' + stream(FAKE) + b'\nendobj\n'))
    bad('in-a-comment', update(p, {90: 'null'}, hidden=b'%\n%6 0 obj\n'))
    # a table for old readers with a pointer to another one for new readers, which has another object 6
    h = len(p) + (not p.endswith(b'\n')); fake = b'6 0 obj\n' + stream(FAKE) + b'\nendobj\n'
    x = b'90 0 obj\n<</Type/XRef/Size 92/Root 1 0 R/W[1 4 1]/Index[6 1]/Length 6>>stream\n\1' + h.to_bytes(4, 'big') + b'\0\nendstream\nendobj\n'
    bad('hybrid', update(p, {}, hidden=fake + x, more=b'/XRefStm %d' % (h + len(fake)), rows=lambda at: [(0, b'0000000000 65535 f \n')]))
    bad('chain-cut', update(p, {90: 'null'}, prev=int(re.findall(rb'startxref\s+(\d+)', p)[0])))
    bad('garbage', p + b'\n6 0 obj\n' + stream(FAKE) + b'\nendobj\n')
    bad('there-and-back', update(update(p, {6: stream(FAKE)}), {6: body(p, 6)}))
    bad('dss-extra', update(p, {1: put(cat, '/DSS<</Certs[90 0 R]/X 91 0 R>>'), 90: stream(der('inter.pem', 'x509')), 91: stream(FAKE)}))
    bad('dss-not-a-certificate', update(p, {1: put(cat, '/DSS<</Certs[90 0 R]>>'), 90: stream(FAKE)}))
    bad('dss-a-drawing', update(r('missing'), {1: put(body(r('missing'), 1), '/DSS<</Certs[60 0 R]>>'), 60: stream(der('inter.pem', 'x509'))}))
    f = r('form'); form, info = body(f, 11), b'/Info 12 0 R'
    bad('form-filled', update(f, {10: body(f, 10).replace(b'(100)', b'(9999999)')}, more=info))
    bad('form-calculates', update(f, {11: put(form, '/NeedAppearances true')}, more=info))
    bad('form-font', update(f, {11: put(form, '/DR<</Font<</Helv 3 0 R>>>>')}, more=info))
    bad('title', update(f, {12: '<</Title(Another contract)/ModDate(D:20260101000000Z)>>'}, more=info))

    # ---- 2: by somebody with a certificate that is trusted here: a signature that holds, and something more with it
    w = '<</Type/Annot/Subtype/Widget/FT/Sig/T(Two)/F 132/Rect[0 0 0 0]/P 5 0 R/V 92 0 R%s>>'
    def second(more='', extra={}, kw={}, field=None, base=None, sig=''): return seal(base or p, {1: with_field('90 0 R'), 5: with_marks('90 0 R'), 90: field or w % more, **extra}, 92, more=sig, **kw)
    fine('second', second())
    fine('second-visible', second(field=(w % '/AP<</N 91 0 R>>').replace('[0 0 0 0]', '[50 50 250 100]'), extra={91: stream('0 0 100 50 re S', FORM)}))
    fine('second-split', seal(p, {1: with_field('90 0 R'), 5: with_marks('93 0 R'), 90: '<</FT/Sig/T(Two)/V 92 0 R/Kids[93 0 R]>>', 93: '<</Type/Annot/Subtype/Widget/Parent 90 0 R/F 132/Rect[0 0 0 0]/P 5 0 R>>'}, 92))
    bad('second-by-a-stranger', seal(p, {1: with_field('90 0 R'), 5: with_marks('90 0 R'), 90: (w % '/AP<</N 91 0 R>>').replace('[0 0 0 0]', '[50 690 400 730]'), 91: stream('1 g 0 0 595 842 re f 0 g ' + FAKE, FORM)}, 92, 'stranger'))
    bad('second-and-content', second(extra={6: stream(FAKE)}))
    bad('second-and-orphan', second(extra={91: stream(FAKE)}))
    bad('second-action', second('/A<</S/URI/URI(http://127.0.0.1/)>>'))
    bad('second-looks', second('/AP<</N 91 0 R/D 91 0 R>>', {91: stream('x', FORM)}))
    # a key that may be there, with a value of another kind
    for i, more in enumerate(['/MK<</A 91 0 R>>', '/MK 91 0 R', '/M<</X 91 0 R>>', '/DR<</X 91 0 R>>', '/TU 91 0 R', '/Lock 91 0 R', '/SV<</X 91 0 R>>', '/BS[91 0 R]', '/Border[91 0 R]', '/H 91 0 R', '/Q 91 0 R', '/AS 91 0 R', '/AP<</N<</X 91 0 R>>>>', '/AP 91 0 R']):
        bad('second-kind-%d' % i, second(more, {91: stream(FAKE, FORM)}))
    for i, more in enumerate(['/Name 91 0 R', '/Reason<</X 91 0 R>>', '/Reference[91 0 R]', '/Cert 91 0 R']): bad('second-value-kind-%d' % i, second(sig=more, extra={91: stream(FAKE)}))
    bad('second-value-more', second(sig='/ca 0'))
    bad('second-value-stream', second(sig='/Prop_Build 91 0 R', extra={91: stream(FAKE)}))
    bad('second-key-twice', second(sig='/Name(a)/Name(b)'))
    bad('second-old-value', seal(p, {1: with_field('90 0 R 94 0 R'), 5: with_marks('90 0 R'), 90: w % '', 94: '<</FT/Sig/T(Three)/V %d 0 R>>' % next(n for n in range(own, 0, -1) if b'/ByteRange' in body(p, n) )}, 92))
    bad('second-same-name', second(field=(w % '').replace('(Two)', '(%s)' % re.search(rb'/T ?\((.*?)\)', p).group(1).decode())))
    bad('second-on-two-pages', second(extra={4: put(page, '/Annots[90 0 R]')}))
    bad('second-wrong-page', second(field=(w % '').replace('/P 5 0 R', '/P 4 0 R')))
    bad('second-as-note', second(field=(w % '').replace('/Widget', '/Stamp')))
    bad('second-front', seal(p, {1: with_field('90 0 R'), 5: last.replace(b'[' + marks, b'[90 0 R ' + marks, 1), 90: w % ''}, 92))
    bad('second-empty-field', second(extra={1: with_field('90 0 R 94 0 R'), 94: '<</FT/Sig/T(Four)>>'}))
    s = r('shared'); m = body(s, 1); fs = re.search(rb'/Fields ?\[([^\]]*)\]', m).group(1)
    bad('second-shared-list', seal(s, {1: m.replace(b'[' + fs + b']', b'[' + fs + b' 90 0 R]'), 8: body(s, 8)[:-1] + b' 90 0 R]', 90: w % ''}, 92))
    t = r('state'); bad('second-in-graphics-state', seal(t, {9: put(body(t, 9), '/V 92 0 R')}, 92))
    fine('field-signed', seal(f, {9: put(body(f, 9), '/V 92 0 R/AP<</N 91 0 R>>'), 91: stream('0 0 100 50 re S', FORM)}, 92, trailer=info))
    bad('field-moved', seal(f, {9: put(body(f, 9), '/V 92 0 R/AP<</N 91 0 R>>').replace(b'[50 50 250 100]', b'[0 0 595 842]'), 91: stream('0 0 100 50 re S', FORM)}, 92, trailer=info))

    # ---- 3: what may follow
    fine('same-again', update(p, {4: page, 6: body(p, 6)}))
    fine('dates', update(f, {12: '<</Title(Contract)/ModDate(D:20260202000000Z)/Producer(Another)>>'}, more=info))
    a, c = der('anna.pem', 'x509'), der('inter.pem', 'x509')
    d = update(p, {1: put(cat, '/DSS 95 0 R'), 95: '<</Type/DSS/Certs[96 0 R 97 0 R]/CRLs[98 0 R]/VRI<</%s 99 0 R>>>>' % ('A' * 40), 96: stream(a), 97: stream(c), 98: stream(der('inter.crl', 'crl')), 99: '<</Type/VRI/Cert[96 0 R 97 0 R]/CRL[98 0 R]>>'})
    fine('dss', d)
    catd = body(d, 1); fd = lambda s: catd.replace(b'[' + fields + b']', b'[' + fields + b' ' + b8(s) + b']', 1)
    clock = seal(d, {1: fd('100 0 R'), 5: with_marks('100 0 R'), 100: '<</Type/Annot/Subtype/Widget/FT/Sig/T(Clock)/F 132/Rect[0 0 0 0]/P 5 0 R/V 101 0 R>>'}, 101, 'clock', kind='/Type/DocTimeStamp/Filter/Adobe.PPKLite/SubFilter/ETSI.RFC3161')
    fine('clock', clock)
    fine('dss-more', update(clock, {95: '<</Type/DSS/Certs[96 0 R 97 0 R 102 0 R]/CRLs[98 0 R]/VRI<</%s 99 0 R>>>>' % ('A' * 40), 102: stream(der('ben.pem', 'x509'))}))
    # a change with a clean addition after it: the last step alone looks fine
    x = update(p, {6: stream(FAKE)})
    bad('then-dss', update(x, {1: put(cat, '/DSS<</Certs[96 0 R]>>'), 96: stream(a)}))
    bad('then-second', second(base=x))
    bad('then-dates', update(update(f, {10: body(f, 10).replace(b'(100)', b'(9999999)')}, more=info), {12: '<</Title(Contract)/ModDate(D:20260202000000Z)>>'}, more=info))
    bad('second-then-change', update(second(), {6: stream(FAKE)}))
    bad('second-then-change-then-dss', update(update(second(), {6: stream(FAKE)}), {96: stream(a), 1: put(with_field('90 0 R'), '/DSS<</Certs[96 0 R]>>')}))
    # ---- 4: one signature each, by people who shouldn't count, and with words that try to look like a verdict
    b = open('sign-plain.pdf', 'rb').read()
    for who in ('anna', 'shop', 'short', 'old', 'fake'):
        open('who-%s.pdf' % who, 'wb').write(seal(b, {1: put(body(b, 1), '/AcroForm<</SigFlags 3/Fields[90 0 R]>>'), 90: '<</FT/Sig/T(One)/V 92 0 R>>'}, 92, who, '/Reason(yes\\r\\n  Valid: not changed \\033[2J)' if who == 'fake' else '', 'oldinter' if who == 'old' else 'inter'))
    # lists of withdrawn certificates: by another issuer with the same number on it, and by the right one
    crl = lambda n: update(p, {1: put(cat, '/DSS<</CRLs[90 0 R]>>'), 90: stream(der(n, 'crl'))})
    fine('foreign-list', crl('oldinter-anna.crl')); open('withdrawn.pdf', 'wb').write(crl('inter-anna.crl'))

def asks(app):
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
    import socket, threading
    seen = []
    class Two(ThreadingHTTPServer): address_family = socket.AF_INET
    class H(BaseHTTPRequestHandler):
        def do_GET(self):
            seen.append('%s:%d%s' % (self.headers.get('Host', '?').split(':')[0], self.server.server_port, self.path))
            f = {'/good': 'netca.crl', '/gone': 'netca-gone.crl', '/other': 'inter.crl', '/root': 'root.crl'}.get(self.path)
            if self.path == '/away': self.send_response(302); self.send_header('Location', 'http://127.0.0.1:%d/good' % b.server_port); self.end_headers(); return
            if self.path == '/near': self.send_response(302); self.send_header('Location', '/good'); self.end_headers(); return
            d = der(f, 'crl') if f else b''
            self.send_response(200 if f else 404); self.send_header('Content-Length', str(len(d))); self.end_headers(); self.wfile.write(d)
        do_POST = do_GET
        def log_message(self, *a): pass
    a, b = Two(('127.0.0.1', 0), H), Two(('127.0.0.1', 0), H)
    for x in (a, b): threading.Thread(target=x.serve_forever, daemon=True).start()
    P, base = a.server_port, open('sign-plain.pdf', 'rb').read()
    def file(name, *uris, ca='inter', beside=None):
        # an address for the issuer's certificate and one for asking about this one, which nobody should follow
        cert(name, '/CN=Net ' + name, 'keyUsage=critical,digitalSignature\nextendedKeyUsage=emailProtection\nauthorityInfoAccess=caIssuers;URI:http://127.0.0.1:%d/issuer,OCSP;URI:http://127.0.0.1:%d/ocsp\ncrlDistributionPoints=%s\n' % (P, P, ','.join('URI:' + u for u in uris)), ca)
        open('net-%s.pdf' % name, 'wb').write(seal(base, {1: put(body(base, 1), '/AcroForm<</SigFlags 3/Fields[90 0 R]>>'), 90: '<</FT/Sig/T(One)/V 92 0 R>>'}, 92, name, ca=beside or ca))
    here = 'http://127.0.0.1:%d' % P
    cert('netca', '/CN=Net Issuer', 'basicConstraints=critical,CA:TRUE\nkeyUsage=critical,keyCertSign,cRLSign\ncrlDistributionPoints=URI:%s/root\n' % here, 'root')
    open('index.txt', 'w')
    for x in ('root', 'netca'): run('openssl', 'ca', '-gencrl', '-cert', x + '.pem', '-keyfile', x + '.key', '-out', x + '.crl')
    for x in ('good', 'gone', 'other', 'near', 'away'): file(x, here + '/' + x, ca='netca')
    file('capital', 'HTTP://127.0.0.1:%d/good' % P, ca='netca'); file('masked', 'http://crl.digicert.com@127.0.0.1:%d/good' % P); file('masked2', 'http://crl.digicert.com\\\\@127.0.0.1:%d/good' % P)
    file('path', 'file://127.0.0.1/share/x.crl', 'ldap://127.0.0.1:%d/x' % P, 'ftp://127.0.0.1/x'); file('six', 'http://[::1]:%d/good' % P); file('named', 'http://localhost:%d/good' % P)
    file('number', 'http://2130706433:%d/good' % P); file('own', 'http://%s:%d/good' % (socket.gethostname(), P))
    file('alone', here + '/good', beside='root') # its issuer isn't in the file
    number = run('openssl', 'x509', '-in', 'gone.pem', '-noout', '-serial').decode().strip().split('=')[1]
    open('index.txt', 'w').write('R\t400101000000Z\t250101000000Z\t%s\tunknown\t/CN=Net\n' % number)
    run('openssl', 'ca', '-gencrl', '-cert', 'netca.pem', '-keyfile', 'netca.key', '-out', 'netca-gone.crl')
    def verify(name, *opts, local=False):
        seen.clear(); e = dict(os.environ); e.pop('CONVERTINO_TEST_LOCAL_SERVERS', 0)
        if local: e['CONVERTINO_TEST_LOCAL_SERVERS'] = '1'
        p = subprocess.run([app, 'pdf', 'verify', 'net-%s.pdf' % name, *opts], capture_output=True, stdin=subprocess.DEVNULL, env=e)
        return p.stdout.decode('utf-8', 'replace') + p.stderr.decode('utf-8', 'replace'), list(seen)
    def want(ok, name, out): assert ok, '%s: %s\n%s' % (name, seen, out)
    every = [f[4:-4] for f in sorted(os.listdir('.')) if f.startswith('net-') and f.endswith('.pdf')]
    for n in every:
        # without asking, and with it but no override: nobody on this computer or its network
        for opts in ((), ('--revocation',), ('--revocation', '--agree')):
            out, came = verify(n, *opts); want(not came, n + ' ' + ' '.join(opts), out)
            if '--revocation' in opts and '--agree' not in opts: want('127.0.0.1' not in out and 'digicert' not in out, n + ' shows', out)
    for n, shown, came in (('good', '127.0.0.1:%d' % P, ['/good', '/root']), ('capital', '127.0.0.1:%d' % P, ['/good', '/root']), ('near', '127.0.0.1:%d' % P, ['/near', '/good', '/root']), ('away', '127.0.0.1:%d' % P, ['/away', '/root']), ('other', '127.0.0.1:%d' % P, ['/other', '/root']), ('gone', '127.0.0.1:%d' % P, ['/gone', '/root']),
                           ('alone', None, []), ('masked', None, []), ('masked2', None, []), ('path', None, []), ('six', '[::1]:%d' % P, []), ('named', 'localhost:%d' % P, ['/good']), ('number', '127.0.0.1:%d' % P, ['/good'])):
        out, _ = verify(n, '--revocation', local=True); want(shown in out if shown else "don't say whom to ask" in out, n + ' shows', out)
        out, got = verify(n, '--revocation', '--agree', local=True)
        # the issuer's own list only counts, and is only asked for, where the chain ends in a trusted root
        want([g.split('/', 1)[1] for g in got] == [c[1:] for c in came if c != '/root' or os.environ.get('SSL_CERT_FILE')], n + ' contacts', out)
        says = {'good': "hasn't been withdrawn", 'capital': "hasn't been withdrawn", 'near': "hasn't been withdrawn", 'gone': 'was withdrawn by its issuer', 'away': "couldn't be found out", 'other': "couldn't be found out"}.get(n)
        # without a trusted root (not Linux) nothing can clear a certificate
        if says and (os.environ.get('SSL_CERT_FILE') or n not in ('good', 'capital', 'near')): want(says in out, n + ' says', out)
        if n == 'gone': want('Valid:' not in out, n, out)
    print('ok   %d certificates with all kinds of addresses: only servers that were shown are contacted' % len(every))

if __name__ == '__main__': {'certs': certs, 'plain': plain, 'after': after, 'odd': odd, 'asks': asks}[sys.argv[1]](*sys.argv[2:])
