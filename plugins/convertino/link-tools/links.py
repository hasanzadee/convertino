# usage: links.py <text> <result> list|clean
# Bytes, not letters: links are plain ASCII, so the text around them keeps whatever encoding it has.
import re, sys

source, out, how = sys.argv[1:4]
LINK = re.compile(rb"https?://[^\x00-\x20<>\"'`\\]+", re.I)
TRACKER = re.compile(rb"(?:utm_[a-z_]+|fbclid|gclid|gclsrc|gbraid|wbraid|dclid|msclkid|yclid|ysclid|ymclid|ttclid|twclid|li_fat_id|igshid|igsh|mc_cid|mc_eid|_hsenc|_hsmi|mkt_tok|vero_id|oly_enc_id|oly_anon_id|_openstat|s_cid|_ga|_gl)(?:=|\Z)", re.I)
YOUTUBE = re.compile(rb"https?://(?:[a-z]+\.)?(?:youtube\.com|youtu\.be)/", re.I)


def ends(link):
    """Without the full stop or bracket of the sentence around it."""
    while link:
        if link[-1:] in b".,;:!?*_|" or link[-1:] == b")" and link.count(b")") > link.count(b"(") or link[-1:] == b"]" and link.count(b"]") > link.count(b"["):
            link = link[:-1]
        else:
            break
    return link


def cleaned(link):
    head, mark, rest = link.partition(b"?")
    if not mark:
        return link
    query, hash_, tail = rest.partition(b"#")
    between = b"&amp;" if b"&amp;" in query else b"&"
    kept = [p for p in query.split(between) if not TRACKER.match(p) and not (YOUTUBE.match(link) and p.startswith(b"si="))]
    return head + (b"?" + between.join(kept) if kept else b"") + hash_ + tail


try:
    with open(source, "rb") as f:
        text = f.read()
    if text[:2] in (b"\xff\xfe", b"\xfe\xff"):
        sys.exit("It's in UTF-16: save it as UTF-8 first")
    if how == "list":
        links = list(dict.fromkeys(ends(m[0]).replace(b"&amp;", b"&") for m in LINK.finditer(text)))
        if not links:
            sys.exit("No web links in it")
        result = b"".join(link + b"\n" for link in links)
    else:
        result = LINK.sub(lambda m: cleaned(ends(m[0])) + m[0][len(ends(m[0])):], text)
        if result == text:
            sys.exit("Its links have no tracking parts")
    with open(out, "xb") as f:
        f.write(result)
except OSError as e:
    sys.exit(str(e))
