# usage: tidy.py <text> <result> tidy|sort|unique
import re, sys

source, out, how = sys.argv[1:4]


def read(path):
    """The text and the encoding to write it back in; what isn't UTF-8 keeps its bytes."""
    with open(path, "rb") as f:
        raw = f.read()
    if raw[:2] in (b"\xff\xfe", b"\xfe\xff"):
        return raw.decode("utf-16", "replace"), "utf-16"
    try:
        return raw.decode("utf-8-sig"), "utf-8-sig" if raw[:3] == b"\xef\xbb\xbf" else "utf-8"
    except UnicodeDecodeError:
        return raw.decode("latin-1"), "latin-1"


try:
    text, encoding = read(source)
    end = "\r\n" if "\r\n" in text else "\n"
    text = text.replace("\r\n", "\n").replace("\r", "\n")
    if how == "tidy":
        if encoding != "latin-1":  # in an older encoding these could be letters
            text = re.sub("[\u200b\u2060\ufeff\u00ad]", "", text)
            text = re.sub("[\u00a0\u2000-\u200a\u202f\u205f\u3000]", " ", text)
        text = re.sub("[ \t]+\n", "\n", text + "\n")
        text = re.sub("\n{3,}", "\n\n", text).strip("\n") + "\n"
    else:
        lines = text.split("\n")
        if lines[-1] == "":
            lines.pop()
        if how == "sort":
            lines = sorted((s for s in lines if s.strip()), key=lambda s: (s.upper(), s))
        else:
            lines = list(dict.fromkeys(lines))
        text = "".join(s + "\n" for s in lines)
    if not text.strip():
        sys.exit("There's no text in it")
    with open(out, "x", encoding=encoding, newline="") as f:
        f.write(text.replace("\n", end))
except OSError as e:
    sys.exit(str(e))
