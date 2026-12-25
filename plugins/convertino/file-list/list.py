# usage: list.py <folder> <result> table|tree
import os, sys, time

top, out, how = sys.argv[1:4]
name = os.path.basename(os.path.normpath(top)) or top


def shown(s):  # a name that isn't valid text can't stop the list
    return s.encode("utf-8", "replace").decode("utf-8")


# What a spreadsheet would take for a formula at the start of a cell; some split at ";" or a tab, so those get quotes too
FORMULA = tuple("=+-@\t\r\n\uff1d\uff0b\uff0d\uff20")


def cell(s):
    s = shown(s)
    return '"' + s.replace('"', '""') + '"' if any(c in s for c in ',;"\t\r\n') else s


def inside(folder):
    """Subfolders and files in it, by name. Links are listed but not followed: they could lead round in a circle."""
    try:
        with os.scandir(folder) as found:
            return sorted(found, key=lambda e: (e.name.upper(), e.name))
    except OSError:
        return None  # no right to look


def is_folder(e):
    return e.is_dir(follow_symlinks=False)


def size_of(n):
    if n < 1024:
        return f"{n} B"
    for unit in ("KB", "MB", "GB", "TB"):
        n /= 1024
        if n < 1024 or unit == "TB":
            return f"{n:.1f} {unit}"


def table():
    with open(out, "x", encoding="utf-8-sig", newline="") as f:  # the mark at the start tells spreadsheets it's UTF-8
        f.write("Path,Type,Bytes,Modified\r\n")
        todo = [(top, "./" + name if name.startswith(FORMULA) else name)]
        while todo:
            folder, shown_as = todo.pop()
            entries = inside(folder)
            if entries is None:
                f.write(cell(shown_as + "/") + ",can't be opened,,\r\n")
                continue
            for e in entries:
                if not is_folder(e):
                    s = e.stat(follow_symlinks=False)
                    kind = os.path.splitext(e.name)[1][1:].lower()
                    if kind.startswith(FORMULA):
                        kind = "." + kind
                    f.write(f"{cell(shown_as + '/' + e.name)},{cell(kind)},{s.st_size},{time.strftime('%Y-%m-%d %H:%M:%S', time.localtime(int(s.st_mtime)))}\r\n")
            todo += [(e.path, shown_as + "/" + e.name) for e in reversed(entries) if is_folder(e)]


def tree():
    lines, count, size = [], [0, 0], [0]

    def walk(folder, indent, depth):
        entries = inside(folder)
        if entries is None:
            lines.append(indent + "\u2514\u2500 (can't be opened)")
            return
        for i, e in enumerate(entries):
            last = i == len(entries) - 1
            row = indent + ("\u2514\u2500 " if last else "\u251c\u2500 ") + shown(e.name)
            if is_folder(e):
                count[0] += 1
                lines.append(row + "/")
                if depth < 100:
                    walk(e.path, indent + ("   " if last else "\u2502  "), depth + 1)
            else:
                n = e.stat(follow_symlinks=False).st_size
                count[1] += 1
                size[0] += n
                lines.append(f"{row}  {size_of(n)}")

    walk(top, "", 0)
    with open(out, "x", encoding="utf-8", newline="\n") as f:
        f.write(f"{shown(name)}/  ({count[0]} folders, {count[1]} files, {size_of(size[0])})\n")
        f.writelines(line + "\n" for line in lines)


try:
    table() if how == "table" else tree()
except OSError as e:
    sys.exit(str(e))
