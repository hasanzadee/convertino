# usage: check.py <table> <result> report|unique
import csv, os, re, sys
from collections import Counter
from decimal import ROUND_HALF_EVEN, Decimal

source, out, how = sys.argv[1:4]
csv.field_size_limit(1 << 30)
LINE = re.compile("([^\r\n]*)(\r\n|\n|\r|(?<=[^\r\n])\\Z)")
NUMBER = re.compile(r"-?[0-9]{1,15}([.,][0-9]{1,9})?")


def read(path):
    """The text and the encoding to write it back in; what isn't UTF-8 keeps its bytes."""
    if os.path.getsize(path) > 100 << 20:
        sys.exit("The table is over 100 MB: too big for this")
    with open(path, "rb") as f:
        raw = f.read()
    if raw[:2] in (b"\xff\xfe", b"\xfe\xff"):
        return raw.decode("utf-16", "replace"), "utf-16"
    try:
        return raw.decode("utf-8-sig"), "utf-8-sig" if raw[:3] == b"\xef\xbb\xbf" else "utf-8"
    except UnicodeDecodeError:
        return raw.decode("latin-1"), "latin-1"


def rows_of(text):
    """(first line's number, the row as written, its line end); a line break inside quotes doesn't end a row. Blank ones too."""
    part, start, quotes = [], 1, 0
    for at, m in enumerate(LINE.finditer(text), 1):
        if not part:
            start = at
        part.append(m[0])
        quotes += m[0].count('"')
        if quotes % 2 == 0:
            yield start, "".join(part)[:-len(m[2]) or None], m[2]
            part, quotes = [], 0
    if part:
        sys.exit(f"A quote that opens in line {start} is never closed")


def separator(first):
    bare = re.sub('"[^"]*"', "", first)
    return max(",;\t|", key=bare.count)


def cells(row, by):
    if '"' not in row:
        return row.split(by)
    return next(csv.reader([re.sub("\r\n|\n|\r", " ", row)], delimiter=by))


def number(s):
    return Decimal(s.replace(",", "."))


def plain(d):
    s = f"{d.quantize(Decimal('0.0001'), ROUND_HALF_EVEN):f}"
    return s.rstrip("0").rstrip(".")


text, encoding = read(source)
everything = list(rows_of(text))
rows = [(at, row) for at, row, _ in everything if row.strip()]
if not rows:
    sys.exit("The table is empty")

if how == "unique":
    seen, kept = set(), []
    for _, row, end in everything:
        if row not in seen:
            if row.strip():
                seen.add(row)
            kept.append(row + end)
    if len(seen) == len(rows):
        sys.exit("No row repeats: nothing to drop")
    with open(out, "x", encoding=encoding, newline="") as f:
        f.write("".join(kept))
    sys.exit()

by = separator(rows[0][1])
head = cells(rows[0][1], by)
body = [(at, cells(row, by)) for at, row in rows[1:]]
repeated = len(rows) - 1 - len({row for _, row in rows[1:]})
odd = [at for at, c in body if len(c) != len(head)]
names = {",": "comma", ";": "semicolon", "\t": "tab", "|": "vertical bar"}
report = [
    f"Rows:      {len(body)} and the first one with the names",
    f"Columns:   {len(head)}, separated by {names[by]}",
    f"Repeated:  {repeated}",
    f"Broken:    {len(odd)}" + (f" (another number of columns, first in line {odd[0]})" if odd else ""),
]
for i, name in enumerate(head):
    values = [c[i].strip() for _, c in body if i < len(c) and c[i].strip()]
    count = Counter(values)
    report += ["", f"{i + 1}. {name.strip() or '(no name)'}", f"   filled {len(values)} of {len(body)}, {len(count)} different"]
    if values and all(NUMBER.fullmatch(v) for v in values):
        n = [number(v) for v in values]
        report.append(f"   smallest {plain(min(n))}, largest {plain(max(n))}, sum {plain(sum(n))}, average {plain(sum(n) / len(n))}")
    elif count:
        value, times = min(count.items(), key=lambda x: (-x[1], x[0]))
        if times > 1:
            report.append(f"   most often: {value[:60]} ({times})")
with open(out, "x", encoding="utf-8", newline="\n") as f:
    f.write("\n".join(report) + "\n")
