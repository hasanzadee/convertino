# usage: sums.py <folder> <list to write>
# "hash  folder/file" per line, as sha256sum writes it: check it from the folder above. Links are left out.
import hashlib, os, sys

top, out = sys.argv[1:3]
top = os.path.normpath(top)


def fail(e):  # a list that quietly lacks a file would be worse than none
    raise e


try:
    names = []
    for folder, folders, files in os.walk(top, onerror=fail):
        for f in files:
            path = os.path.join(folder, f)
            if not os.path.islink(path):
                names.append(os.path.relpath(path, os.path.dirname(top)).replace(os.sep, "/"))
    if not names:
        sys.exit("There are no files in it")
    names.sort()
    with open(out, "xb") as w:
        for name in names:
            h = hashlib.sha256()
            with open(os.path.join(os.path.dirname(top), name), "rb") as f:
                while block := f.read(1 << 20):
                    h.update(block)
            # sha256sum's own way for names with a backslash or a line break
            odd = "\\" in name or "\n" in name
            plain = name.replace("\\", "\\\\").replace("\n", "\\n") if odd else name
            w.write(("\\" if odd else "").encode() + h.hexdigest().encode() + b"  " + os.fsencode(plain) + b"\n")
except OSError as e:
    sys.exit(str(e))
