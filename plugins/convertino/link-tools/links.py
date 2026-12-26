# usage: links.py <text> <result> list|clean
# Bytes, not letters: links are plain ASCII, so the text around them keeps whatever encoding it has. links.ps1 has the same patterns.
import re, sys

source, out, how = sys.argv[1:4]
STOP = rb"\x00-\x20<>\"'`\\"
QUOTED = rb"&(?:quot|apos|lt|gt|nbsp|#0*(?:34|39|60|62|160)|#x0*(?:22|27|3c|3e|a0));"  # a quote, bracket or space as HTML writes it: no link has one
AMP = rb"&(?:amp|#0*38|#x0*26);"
LETTER = rb"(?:[a-z][a-z0-9]*|#[0-9]+|#x[0-9a-f]+);"  # what HTML can write after a "&": an accented letter, an arrow, anything
MARKS = rb"\xc2[\xa0\xbb]|\xe2\x80[\x80-\xa6]|\xe3\x80[\x80-\x91]|\xef\xbc[\x81\x88\x89\x8c\x8e\x9a\x9b\x9f]|\xef\xbd[\x9d\xa1\xa3]"  # wide and curly punctuation in UTF-8

# clean: only "name=value" goes, and only where the value clearly ends; whatever comes after it stays
AND = rb"(?:%s|&)(?!%s)" % (AMP, LETTER)
NAMES = rb"(?:utm_[a-z_]+|fbclid|gclid|gclsrc|gbraid|wbraid|dclid|msclkid|yclid|ysclid|ymclid|ttclid|twclid|li_fat_id|igshid|igsh|mc_cid|mc_eid|_hsenc|_hsmi|mkt_tok|vero_id|oly_enc_id|oly_anon_id|_openstat|s_cid|_ga%s)"
END = rb"(?=\Z|[\x00-\x20<>\"`]|'(?![a-z0-9\x80-\xff])|%s|%s|(?!\.\.)[.,;:!?)\]}*]+(?:\Z|[\x00-\x20<>\"'`\[]|(?<=\])\(|%s|%s))" % (QUOTED, MARKS, QUOTED, MARKS)


def trackers(more):
    names = NAMES % more
    glue = rb"_gl=[a-z0-9%._~+*-]*[a-z0-9.](?![a-z0-9%._~+*-])"  # its values have * and end with dots
    inner = rb"(?:%s(?:=[a-z0-9%%._~+-]*)?|%s)" % (names, glue)
    last = rb"(?:%s(?:=(?:[a-z0-9%%._~+-]*[a-z0-9%%+-])?)?%s|%s%s|%s(?=\#))" % (names, END, glue, END, inner)
    return re.compile(rb"\?(?:%s%s)*%s|(\?)(?:%s%s)+|%s(?:%s(?=%s)|%s)" % (inner, AND, last, inner, AND, AND, inner, AND, last), re.I)


ANY, VIDEO = trackers(b""), trackers(b"|si")
PART = re.compile(rb"https?://(?:&#(?:0*38|x0*26);|(?!https?://)[^%s#])*" % STOP, re.I)
HINT = re.compile(rb"(?:\?|%s|&)(?:%s|_gl|si)(?![a-z0-9])" % (AMP, NAMES % b""), re.I)
YOUTUBE = re.compile(rb"https?://(?:[a-z]+\.)?(?:youtube\.com|youtu\.be)/", re.I)

# list: up to a bracket that was opened outside, an HTML character, or the next link
CHAR = rb"(?:(?!(?!%s)&%s|%s|[,;|]https?://)[^%s()\[\]])" % (AMP, LETTER, MARKS, STOP)
LINK = re.compile(rb"https?://(?:%s|\((?:%s|\(%s*\))*\)|\[%s*\]|[(\[])+" % (CHAR, CHAR, CHAR, CHAR), re.I)


def clean(text):
    done, at = [], 0
    for m in PART.finditer(text):
        for h in HINT.finditer(m[0]):
            start = m.start() + h.start()
            t = (VIDEO if YOUTUBE.match(m[0]) else ANY).match(text, start) if start >= at else None  # in all of it: what comes after the link counts
            if t:
                done += [text[at:start], t[1] or b""]
                at = t.end()
    return b"".join(done) + text[at:]


try:
    with open(source, "rb") as f:
        text = f.read()
    if text[:2] in (b"\xff\xfe", b"\xfe\xff"):
        sys.exit("It's in UTF-16: save it as UTF-8 first")
    if how == "list":
        links = dict.fromkeys(re.sub(AMP, b"&", m[0], flags=re.I).rstrip(b".,;:!?*_|") for m in LINK.finditer(text))
        if not links:
            sys.exit("No web links in it")
        result = b"".join(link + b"\n" for link in links)
    else:
        result = clean(text)
        if result == text:
            sys.exit("Its links have no tracking parts")
    with open(out, "xb") as f:
        f.write(result)
except OSError as e:
    sys.exit(str(e))
