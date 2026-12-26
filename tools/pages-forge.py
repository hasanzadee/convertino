#!/usr/bin/env python3
"""Files for tools/pages-smoke.sh, and outside judges of what the app signed.
Needs Python and openssl; pyHanko judges too where it is installed. All of it is made for the test; no certificate here is worth anything.

pages-forge.py odd                PDFs with something unusual about their pages, for arranging them
pages-forge.py form               form.pdf, with an empty signature field called Later; shared.pdf, the same with every list an object of its own and the pages turned
pages-forge.py certs              a test root and people it vouches for, in the current folder
pages-forge.py holds <pdf> <n>    it has n signatures; each one's bytes are as they were signed, says openssl, and the newest covers the whole file
pages-forge.py hanko <pdf> <root.pem>  the same by pyHanko, which also looks at what each later signature added
pages-forge.py servers <convertino>  whom signing contacts, by a server that writes down who came"""
import os, re, subprocess, sys

def run(*a, data=None):
    p = subprocess.run(a, input=data, capture_output=True, env={**os.environ, 'OPENSSL_CONF': os.path.abspath('req.cnf'), 'MSYS_NO_PATHCONV': '1'})
    if p.returncode: raise SystemExit('%s\n%s' % (' '.join(a), p.stderr.decode(errors='replace')))
    return p.stdout

def cert(name, subject, ext, ca=None, md='sha256', bits=2048):
    open('ext.cnf', 'w').write(ext)
    run('openssl', 'req', '-new', '-newkey', 'rsa:%d' % bits, '-nodes', '-keyout', name + '.key', '-out', name + '.csr', '-subj', subject, '-utf8')
    run('openssl', 'x509', '-req', '-in', name + '.csr', '-days', '3000', '-' + md, '-extfile', 'ext.cnf', '-out', name + '.pem', *(['-CA', ca + '.pem', '-CAkey', ca + '.key', '-CAcreateserial'] if ca else ['-signkey', name + '.key']))
    if ca: run('openssl', 'pkcs12', '-export', '-inkey', name + '.key', '-in', name + '.pem', '-certfile', ca + '.pem', '-out', name + '.p12', '-passout', 'env:CONVERTINO_CERT_PASSWORD')

def certs():
    open('req.cnf', 'w').write('[req]\ndistinguished_name=d\nstring_mask=utf8only\n[d]\n[tsa]\ndefault_tsa=t\n[t]\nserial=ts.srl\ndefault_policy=1.2.3.4\ndigests=sha256\nsigner_digest=sha256\ness_cert_id_alg=sha256\ncerts=inter.pem\n')
    open('ts.srl', 'w').write('01\n')
    ca, person = 'basicConstraints=critical,CA:TRUE\nkeyUsage=critical,keyCertSign,cRLSign\n', 'keyUsage=critical,digitalSignature,nonRepudiation\nextendedKeyUsage=%s\n'
    cert('root', '/CN=Smoke Root', ca)
    cert('inter', '/CN=Smoke Issuer', ca, 'root')
    cert('anna', '/CN=Anna Signer', person % '1.3.6.1.5.5.7.3.36', 'inter')
    cert('ben', '/CN=Ben Signer', person % 'emailProtection', 'inter')
    cert('clock', '/CN=Smoke Clock', 'keyUsage=critical,digitalSignature\nextendedKeyUsage=critical,timeStamping\n', 'inter')
    cert('shop', '/CN=www.some-shop.example', person % 'serverAuth,clientAuth', 'inter')

# ---------- writing PDFs ----------

b8 = lambda v: v if isinstance(v, bytes) else v.encode('latin-1')
def build(name, objs):
    out, at = b'%PDF-1.7\n%\xe2\xe3\xcf\xd3\n', {}
    for k in sorted(objs): at[k] = len(out); out += b'%d 0 obj\n' % k + b8(objs[k]) + b'\nendobj\n'
    x, n = len(out), max(at) + 1
    out += b'xref\n0 %d\n0000000000 65535 f \n' % n + b''.join(b'%010d 00000 n \n' % at[k] if k in at else b'0000000000 65535 f \n' for k in range(1, n))
    open(name, 'wb').write(out + b'trailer\n<</Size %d/Root 1 0 R/ID[<01><02>]>>\nstartxref\n%d\n%%%%EOF\n' % (n, x))
def stream(s, more=''): return b8('<<%s/Length %d>>stream\n' % (more, len(b8(s)))) + b8(s) + b'\nendstream'
line = lambda s: 'BT /F 24 Tf 60 700 Td (%s) Tj ET' % s
def two(name, extra={}, cat='', page='', res=''):
    o = {1: '<</Type/Catalog/Pages 2 0 R%s>>' % cat, 2: '<</Type/Pages/Count 2/Kids[4 0 R 5 0 R]>>', 3: '<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>',
         4: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 6 0 R/Resources<</Font<</F 3 0 R>>%s>>%s>>' % (res, page),
         5: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 7 0 R/Resources<</Font<</F 3 0 R>>>>>>', 6: stream(line('Pay 100 EUR')), 7: stream(line('Terms and conditions'))}
    o.update(extra); build(name, o)

# ---------- the files ----------

def odd():
    """Pages that are listed twice, can't be read, or are said to be more than there are; and an added file with things that exist once."""
    one = {8: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 9 0 R/Resources<</Font<</F 3 0 R>>>>>>'}
    mark = lambda n: stream('BT /F 24 Tf 60 700 Td (Mark %s) Tj 0 -40 Td (This is the text of a page that has enough words on it to be read as text.) Tj ET' % n)
    m = {6: mark('T1'), 7: mark('T2'), 9: mark('T3'), **one}
    two('twice-page.pdf', {**m, 2: '<</Type/Pages/Count 3/Kids[4 0 R 5 0 R 4 0 R]>>'})
    two('no-page.pdf', {**m, 2: '<</Type/Pages/Count 3/Kids[4 0 R 77 0 R 8 0 R]>>'})
    two('stream-page.pdf', {**m, 2: '<</Type/Pages/Count 3/Kids[4 0 R 5 0 R 78 0 R]>>', 78: stream('x', '/Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]')})
    two('more-pages.pdf', {**m, 2: '<</Type/Pages/Count 1/Kids[4 0 R 5 0 R 8 0 R]>>'})
    two('loop.pdf', {**m, 2: '<</Type/Pages/Count 3/Kids[4 0 R 5 0 R 2 0 R]>>'})
    two('extras.pdf', {**m, 10: '<</Type/StructTreeRoot/K 11 0 R>>', 11: '<</Type/StructElem/S/P/P 10 0 R/Pg 4 0 R/K 0>>', 12: '<</F 13 0 R>>', 13: '<</T 12 0 R/P 4 0 R/R[0 0 9 9]/N 13 0 R/V 13 0 R>>'}, '/StructTreeRoot 10 0 R/Threads[12 0 R]/Names<</JavaScript<</Names[(a)<</S/JavaScript/JS(1)>>]>>>>')

def form():
    two('form.pdf', {9: '<</Type/Annot/Subtype/Widget/FT/Sig/T(Later)/F 4/Rect[50 50 250 100]/P 5 0 R>>', 5: '<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 7 0 R/Annots[9 0 R]/Resources<</Font<</F 3 0 R>>>>>>'}, '/AcroForm<</Fields[9 0 R]>>')
    page = '<</Type/Page/Parent 2 0 R/Rotate %d/MediaBox[0 0 595 842]/Contents %d 0 R/Annots %d 0 R/Resources<</Font<</F 3 0 R>>>>>>'
    two('shared.pdf', {4: page % (0, 6, 12), 5: page % (90, 7, 13), 9: '<</Type/Annot/Subtype/Widget/FT/Sig/T(Later)/F 4/Rect[50 50 250 100]/P 5 0 R>>', 10: '<</Fields 11 0 R>>', 11: '[9 0 R]', 12: '[]', 13: '[9 0 R]'}, '/AcroForm 10 0 R')

# ---------- judges ----------

def holds(name, count):
    b = open(name, 'rb').read(); ends = []
    for m in re.finditer(rb'/ByteRange ?\[ ?(\d+) (\d+) (\d+) (\d+)', b):
        a, i, j, n = (int(x) for x in m.groups())
        h = b[i:j]; assert a == 0 and h[:1] == b'<' and h[-1:] == b'>' and j + n <= len(b), 'the range'
        d = bytes.fromhex(h[1:-1].decode()); k = 2 + (d[1] & 127); d = d[:k + int.from_bytes(d[2:k], 'big')]
        open('sig.der', 'wb').write(d); open('content.bin', 'wb').write(b[:i] + b[j:j + n])
        run('openssl', 'cms', '-verify', '-binary', '-inform', 'DER', '-in', 'sig.der', '-content', 'content.bin', '-noverify', '-out', 'verified.bin')
        ends.append(j + n)
    assert len(ends) == int(count) and max(ends) == len(b), '%s: %s of %d' % (name, ends, len(b))

def hanko(name, root):
    from pyhanko.keys import load_cert_from_pemder
    from pyhanko.pdf_utils.reader import PdfFileReader
    from pyhanko.sign.validation import validate_pdf_signature
    from pyhanko.sign.diff_analysis import ModificationLevel
    from pyhanko_certvalidator import ValidationContext
    with open(name, 'rb') as f:
        every = PdfFileReader(f).embedded_signatures
        assert every
        for s in every:
            v = validate_pdf_signature(s, ValidationContext(trust_roots=[load_cert_from_pemder(root)]))
            assert v.intact and v.valid and v.trusted and v.modification_level in (None, ModificationLevel.NONE, ModificationLevel.LTA_UPDATES, ModificationLevel.FORM_FILLING), '%s: %s' % (s.field_name, v.summary())

def servers(app):
    from http.server import BaseHTTPRequestHandler, HTTPServer
    import threading
    seen = []
    class H(BaseHTTPRequestHandler):
        def do_POST(self):
            q = self.rfile.read(int(self.headers.get('Content-Length', 0))); seen.append(self.path)
            if self.path == '/away': self.send_response(302); self.send_header('Location', '/time'); self.send_header('Content-Length', '0'); self.end_headers(); return
            open('q.tsq', 'wb').write(q); d = b'no'
            if self.path == '/time': run('openssl', 'ts', '-reply', '-queryfile', 'q.tsq', '-signer', 'clock.pem', '-inkey', 'clock.key', '-section', 't', '-config', 'req.cnf', '-out', 'q.tsr'); d = open('q.tsr', 'rb').read()
            self.send_response(200); self.send_header('Content-Type', 'application/timestamp-reply'); self.send_header('Content-Length', str(len(d))); self.end_headers(); self.wfile.write(d)
        def do_GET(self): seen.append(self.path); self.send_response(404); self.send_header('Content-Length', '0'); self.end_headers()
        def log_message(self, *a): pass
    s = HTTPServer(('127.0.0.1', 0), H); threading.Thread(target=s.serve_forever, daemon=True).start()
    at = '127.0.0.1:%d' % s.server_port
    # the certificate names servers for its issuer, for lists and for questions about it: nobody asks them
    cert('net', '/CN=Net Signer', 'keyUsage=critical,digitalSignature\nextendedKeyUsage=emailProtection\nauthorityInfoAccess=caIssuers;URI:http://%s/issuer,OCSP;URI:http://%s/ocsp\ncrlDistributionPoints=URI:http://%s/list\n' % (at, at, at), 'inter')
    run('openssl', 'pkcs12', '-export', '-inkey', 'net.key', '-in', 'net.pem', '-out', 'net.p12', '-passout', 'env:CONVERTINO_CERT_PASSWORD') # its issuer isn't in the file
    two('net.pdf')
    def sign(clock=None):
        seen.clear(); p = subprocess.run([app, 'pdf', 'sign', 'net.pdf', '--cert', 'net.p12', *(['--timestamp', clock] if clock else [])], capture_output=True, stdin=subprocess.DEVNULL)
        return p.returncode, (p.stdout + p.stderr).decode('utf-8', 'replace'), list(seen)
    def want(ok, got): assert ok, got
    g = sign(); want(g[0] == 0 and not g[2], g)
    g = sign('http://%s/time' % at); want(g[0] == 0 and g[2] == ['/time'] and '127.0.0.1' in g[1], g); holds('net (signed) (2).pdf', 1)
    g = sign('http://%s/away' % at); want(g[0] and g[2] == ['/away'] and 'For safety' in g[1], g)
    g = sign('http://%s/junk' % at); want(g[0] and 'no usable answer' in g[1], g)
    g = sign('http://time.example.com@%s/time' % at); want(g[0] and not g[2] and 'For safety' in g[1], g)
    for bad in ('file://127.0.0.1/x', 'ldap://%s/x' % at): g = sign(bad); want(g[0] and not g[2], g)
    left = sorted(f for f in os.listdir('.') if f.startswith('net') and f.endswith('.pdf') or f.endswith('.part'))
    want(left == ['net (signed) (2).pdf', 'net (signed).pdf', 'net.pdf'], left)

if __name__ == '__main__': {'certs': certs, 'odd': odd, 'form': form, 'holds': holds, 'hanko': hanko, 'servers': servers}[sys.argv[1]](*sys.argv[2:])
