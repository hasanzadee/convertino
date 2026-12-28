# usage: digest.py <log> <report>
import re, sys

source, out = sys.argv[1:3]
LEVEL = re.compile(r"\b(?:(FATAL|CRITICAL|CRIT|EMERG|PANIC)|(ERROR|ERR|SEVERE)|(WARNING|WARN)|(INFO|NOTICE)|(DEBUG|TRACE|VERBOSE))\b", re.I | re.A)
NAMES = ["Fatal", "Errors", "Warnings", "Info", "Debug"]
WHEN = re.compile(r"[0-9]{4}-[0-9]{2}-[0-9]{2}[T ][0-9]{2}:[0-9]{2}:[0-9]{2}")
# what differs between two reports of the same thing: ids, addresses, numbers
VARIES = re.compile(r"\b(?:0x[0-9a-f]+|[0-9a-f]{8}-[0-9a-f-]{27}|[0-9a-f]{16,}|[0-9]+)\b|[0-9]+", re.I | re.A)
MOST = 200000  # different messages kept apart

with open(source, "rb") as f:
    start = f.read(2)
encoding = "utf-16" if start in (b"\xff\xfe", b"\xfe\xff") else "utf-8-sig"
lines, levels, first, last, groups = 0, [0] * 5, None, None, {}
try:
    with open(source, encoding=encoding, errors="replace") as f:
        for line in f:
            line = line.rstrip("\r\n")
            lines += 1
            line = line[:2000]
            if m := WHEN.search(line):
                first = first or m[0]
                last = m[0]
            if not (m := LEVEL.search(line)):
                continue
            level = m.lastindex - 1
            levels[level] += 1
            if level > 2:
                continue
            key = VARIES.sub("#", line).strip()
            if key in groups:
                groups[key][0] += 1
            elif len(groups) < MOST:
                groups[key] = [1, lines, line.strip()]
except OSError as e:
    sys.exit(str(e))
if not lines:
    sys.exit("The log is empty")

report = [f"Lines:     {lines}"]
if first:
    report.append(f"From:      {first}\nTo:        {last}")
report += [f"{name + ':':<10} {n}" for name, n in zip(NAMES, levels) if n]
if groups:
    report += ["", "Errors and warnings that repeat most (numbers and ids count as the same)"]
    for n, at, line in sorted(groups.values(), key=lambda g: (-g[0], g[1]))[:20]:
        report += ["", f"{n} x, first in line {at}", f"   {line[:300]}"]
else:
    report += ["", "No errors or warnings in it"]
with open(out, "x", encoding="utf-8", newline="\n") as f:
    f.write("\n".join(report) + "\n")
