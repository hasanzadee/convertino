#!/usr/bin/env python3
"""The plugin catalogue: packs plugins/convertino/* and plugins/community/* into plugins/packages and writes plugins/index.json.

    tools/plugins-index.py build                    after a change: new packages, new index
    tools/plugins-index.py check [--base <commit>]  fails when sources, packages and index disagree, or a rule is broken
    tools/plugins-index.py build --out <folder> --url http://127.0.0.1:8000/   a catalogue to try or test with, elsewhere

The same sources give the same bytes on every system and Python: line endings are made LF, the .zip is stored without
compression, with fixed dates and names in order. A package that was published never changes: other content needs another
version. With --base (the branch it goes into) check also makes sure of that, and that no version or serial goes back.
Needs only Python 3.8 or newer.
"""
import argparse, hashlib, io, json, os, re, subprocess, sys, unicodedata, zipfile

ROOT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "plugins")
URL = "https://raw.githubusercontent.com/hasanzadee/convertino/main/plugins/"
MAX_BYTES, MAX_FILES = 1 << 20, 100
SYSTEMS = ("windows", "linux", "mac")
SHELLS = ("sh", "powershell", "powershell.exe")
LICENCES = {"MIT", "MIT-0", "0BSD", "BSD-2-Clause", "BSD-3-Clause", "Apache-2.0", "MPL-2.0", "ISC", "Zlib", "Unlicense", "CC0-1.0",
            "GPL-2.0-only", "GPL-2.0-or-later", "GPL-3.0-only", "GPL-3.0-or-later", "LGPL-2.1-or-later", "LGPL-3.0-or-later", "AGPL-3.0-only", "AGPL-3.0-or-later"}
FIELDS = {"id", "name", "version", "author", "licence", "description", "needs", "network", "petals"}
PETAL = {"id", "name", "for", "icon", "output", "timeout", "run"}
# Not a scanner, which would only be a promise nobody can keep: these are for the reviewer, and an honest plugin has none of them.
REFUSED = [
    (r"-e(?:nc|ncodedcommand)\b", "an encoded command"),
    (r"frombase64string|b64decode|base64\s+(?:-d|--decode)", "decoding something hidden in base64"),
    (r"invoke-expression|\biex\b|\beval\b|\bexec\s*\(", "running text as code"),
    (r"executionpolicy\W+(?:bypass|unrestricted)", "PowerShell's execution policy switched off"),
    (r"add-type", "code compiled while it runs"),
    (r"\bsudo\b|\brunas\b", "asking for administrator rights"),
]
ONLINE = r"invoke-webrequest|invoke-restmethod|net\.webclient|net\.http|\bcurl\b|\bwget\b|\burllib\b|\brequests\b|\bsocket\b|start-bitstransfer"


class Refused(Exception):
    pass


def need(ok, what):
    if not ok:
        raise Refused(what)


def invisible(s):
    """Anything that would be in a name without being seen; the same rule as Plugins.Invisible in the app."""
    before = 0
    for ch in s:
        c = ord(ch)
        if 0xFE00 <= c <= 0xFE0F or 0xE0100 <= c <= 0xE01EF or c in (0x180B, 0x180C, 0x180D, 0x180F):  # picks a look for what comes before it
            math = before > 0x7F and unicodedata.category(chr(before)) == "Sm"
            if c in (0xFE0E, 0xFE0F):  # emoji
                takes = math or chr(before) in "0123456789#*\u203c\u2049\u2139\u3030\u303d" or before > 0x7F and unicodedata.category(chr(before)) == "So"
            elif c < 0x1810:  # Mongolian
                takes = 0x1820 <= before <= 0x18AA
            else:  # Chinese characters, wide punctuation, a zero with a stroke
                takes = not 0xFE02 < c < 0xFE0E and (
                    0x3400 <= before <= 0x9FFF or 0xF900 <= before <= 0xFAFF or 0x20000 <= before <= 0x3FFFF
                    or c == 0xFE00 and (math or chr(before) == "0") or c in (0xFE00, 0xFE01) and chr(before) in "\u3001\u3002\uff01\uff0c\uff0e\uff1a\uff1b\uff1f")
            if not takes:
                return True
        elif (unicodedata.category(ch) in ("Cc", "Cf", "Cs", "Zl", "Zp") or 0x180B <= c <= 0x180F or 0xFFF0 <= c <= 0xFFF8 or 0xE0000 <= c <= 0xE0FFF
              or c in (0x034F, 0x115F, 0x1160, 0x17B4, 0x17B5, 0x2065, 0x2800, 0x3164, 0xFFA0)):
            return True
        before = c
    return False


def plain(s, what, longest):
    need(isinstance(s, str) and 0 < len(s) <= longest and s == s.strip(), f'"{what}" is missing or longer than {longest} characters')
    need(not invisible(s), f'"{what}" has invisible characters')
    return s


def files_of(folder):
    """[(name, content)] in order; text with LF whatever the checkout made of it."""
    found = []
    for at, folders, names in os.walk(folder):
        for name in folders + names:
            need(not os.path.islink(os.path.join(at, name)), f"{name} is a link")
        for name in names:
            path = os.path.join(at, name)
            rel = os.path.relpath(path, folder).replace(os.sep, "/")
            need(re.fullmatch(r"[A-Za-z0-9_-][A-Za-z0-9._-]*(/[A-Za-z0-9_-][A-Za-z0-9._-]*)*", rel), f"{rel}: names are plain letters, digits, dots and dashes")
            with open(path, "rb") as f:
                raw = f.read(MAX_BYTES + 1)
            try:
                text = raw.decode("utf-8")
            except UnicodeDecodeError:
                raise Refused(f"{rel} isn't text: only sources that can be read are taken, no programs or archives")
            text = text.replace("\r\n", "\n")
            odd = next((c for c in text if c not in "\n\t" and unicodedata.category(c) in ("Cc", "Cf")), None)
            need(odd is None, f"{rel} has an invisible character (U+{ord(odd or ' '):04X})")
            need(max(map(len, text.split("\n"))) <= 1000, f"{rel} has a line of over 1000 characters: nobody can review that")
            found.append((rel, text.encode("utf-8")))
    need(len(found) <= MAX_FILES and sum(len(c) for _, c in found) <= MAX_BYTES, f"more than {MAX_FILES} files or {MAX_BYTES >> 20} MB")
    need(len({n.lower() for n, _ in found}) == len(found), "two names that differ only in capitals")
    return sorted(found)


def package(files):
    out = io.BytesIO()
    with zipfile.ZipFile(out, "w", zipfile.ZIP_STORED) as z:
        for name, content in files:
            info = zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0))
            info.create_system, info.external_attr = 3, 0o100644 << 16
            z.writestr(info, content)
    return out.getvalue()


def entry(folder, ours, url):
    """(index entry, package) of one plugin, or Refused."""
    files = files_of(folder)
    manifest = dict(files).get("plugin.json")
    need(manifest, "there's no plugin.json")
    try:
        m = json.loads(manifest)
    except ValueError as e:
        raise Refused(f"plugin.json: {e}")
    need(isinstance(m, dict) and set(m) <= FIELDS, f"plugin.json: unknown fields {sorted(set(m) - FIELDS)}")
    id_ = m.get("id")
    need(isinstance(id_, str) and re.fullmatch(r"[a-z0-9][a-z0-9-]{1,39}", id_) and id_ == os.path.basename(folder), '"id" is small letters, digits and dashes, and the name of the folder')
    need(isinstance(m.get("version"), str) and re.fullmatch(r"(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}", m["version"]), '"version" is three numbers, like 1.0.0')
    for field, longest in (("name", 40), ("author", 60), ("licence", 40), ("description", 200)):
        plain(m.get(field), field, longest)
    need(m["licence"] in LICENCES, f'"licence" is one of {", ".join(sorted(LICENCES))}')
    need((m["author"] == "Convertino") == ours, "the author is Convertino for the project's own plugins, and only for those")
    need(ours or "convertino" not in (m["name"] + id_).lower(), "a plugin by someone else doesn't have Convertino in its name")
    if "network" in m:
        plain(m["network"], "network", 200)

    petals, systems, needs = m.get("petals"), None, {s: set() for s in SYSTEMS}
    need(isinstance(petals, list) and 1 <= len(petals) <= 20, "1 to 20 petals")
    names = dict(files)
    for p in petals:
        need(isinstance(p, dict) and set(p) <= PETAL and isinstance(p.get("run"), dict) and p["run"], f"a petal has only {sorted(PETAL)}")
        plain(p.get("name"), "petals.name", 30)
        need(isinstance(p.get("for"), list) and p["for"], f"{p['name']}: \"for\" says which files it takes")
        here = set(SYSTEMS) if "any" in p["run"] else set(p["run"])
        need(here <= set(SYSTEMS), f"{p['name']}: runs on {SYSTEMS} or any")
        systems = here if systems is None else systems
        need(systems == here, "all petals are for the same systems")
        for s in here:
            run = p["run"].get(s, p["run"].get("any"))
            program, args = run.get("program"), run.get("args", [])
            need(isinstance(program, str) and isinstance(args, list) and all(isinstance(a, str) for a in args), f"{p['name']}: \"program\" and \"args\"")
            need(not program.startswith("{plugin}/"), f"{p['name']}: starts a file directly; name its interpreter")
            if program not in SHELLS:
                needs[s].add(program)
            for a in args:
                if a.startswith("{plugin}/"):
                    need(a[9:] in names, f"{p['name']}: there's no {a[9:]}")
    for s, programs in (m.get("needs") or {}).items():
        need(s in SYSTEMS + ("any",) and isinstance(programs, list), '"needs" lists programs for windows, linux, mac or any')
        for system in systems if s == "any" else {s} & systems:
            if s != "any" or system not in m["needs"]:
                needs[system] |= set(programs)
    for name, content in files:
        text = content.decode()
        for pattern, what in REFUSED:
            hit = re.search(pattern, text, re.I)
            need(not hit, f"{name}: {what} ({hit and hit[0]}) isn't taken")
        hit = re.search(ONLINE, text, re.I)
        need(not hit or "network" in m, f"{name}: looks like it goes online ({hit and hit[0]}): \"network\" has to say what it sends where")

    zipped = package(files)
    e = {"id": id_, "name": m["name"], "version": m["version"], "author": m["author"], "licence": m["licence"], "description": m["description"],
         "madeBy": "convertino" if ours else "other"}
    if "network" in m:
        e["network"] = m["network"]
    e.update(systems=[s for s in SYSTEMS if s in systems], needs={s: sorted(needs[s]) for s in SYSTEMS if needs[s]},
             petals=[{"name": p["name"], "for": p["for"]} for p in petals], size=len(zipped), url=f"{url}packages/{id_}-{m['version']}.zip", sha256=hashlib.sha256(zipped).hexdigest())
    return e, zipped


def collect(root, url):
    entries, packages, wrong, seen = [], {}, [], {}
    for kind, ours in (("convertino", True), ("community", False)):
        top = os.path.join(root, kind)
        for name in sorted(os.listdir(top)) if os.path.isdir(top) else []:
            if not os.path.isdir(os.path.join(top, name)):
                continue
            try:
                e, zipped = entry(os.path.join(top, name), ours, url)
                need(e["id"] not in seen, f"there's one called that in plugins/{seen.get(e['id'])} already")
                seen[e["id"]] = kind
                entries.append(e)
                packages[f"{e['id']}-{e['version']}.zip"] = zipped
            except Refused as why:
                wrong.append(f"plugins/{kind}/{name}: {why}")
            except (KeyError, TypeError, AttributeError) as why:
                wrong.append(f"plugins/{kind}/{name}: plugin.json isn't in the shape docs/PLUGINS.md describes ({why!r})")
    return sorted(entries, key=lambda e: e["id"]), packages, wrong


def text_of(serial, entries):
    return json.dumps({"format": 1, "serial": serial, "plugins": entries}, ensure_ascii=False, indent=1) + "\n"


def load(path):
    try:
        with open(path, encoding="utf-8") as f:
            return json.load(f)
    except FileNotFoundError:
        return {"serial": 0, "plugins": []}


def number(version):
    return tuple(map(int, version.split(".")))


def against(root, base, index):
    """What may not happen between the published index and this one."""
    git = ["git", "-C", root]
    shown = subprocess.run(git + ["show", f"{base}:./index.json"], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if shown.returncode:
        known = subprocess.run(git + ["rev-parse", "--verify", "--quiet", base + "^{commit}"], stdout=subprocess.PIPE)
        return [] if known.returncode == 0 else [f"there's no commit {base} to compare with"]
    old, wrong = json.loads(shown.stdout.decode("utf-8")), []
    if old["plugins"] != index["plugins"] and index["serial"] <= old["serial"] or index["serial"] < old["serial"]:
        wrong.append(f"the serial has to be over {old['serial']}: run tools/plugins-index.py build on top of {base}")
    now = {e["id"]: e for e in index["plugins"]}
    for e in old["plugins"]:
        n = now.get(e["id"])
        if n and number(n["version"]) < number(e["version"]):
            wrong.append(f"{e['id']} goes back from {e['version']} to {n['version']}")
        if n and n["version"] == e["version"] and n["sha256"] != e["sha256"]:
            wrong.append(f"{e['id']} changed but is still {e['version']}: give it a new version")
        if n and n["madeBy"] != e["madeBy"]:
            wrong.append(f"{e['id']} was made by \"{e['madeBy']}\": another maker needs another id")
    return wrong


def build(root, out, url):
    entries, packages, wrong = collect(root, url)
    if wrong:
        return wrong
    path, folder = os.path.join(out, "index.json"), os.path.join(out, "packages")
    os.makedirs(folder, exist_ok=True)
    fresh = []
    for name, content in packages.items():
        file = os.path.join(folder, name)
        if not os.path.exists(file):
            fresh.append((file, content))
            continue
        with open(file, "rb") as f:
            if f.read() != content:
                wrong.append(f"{name} exists with other content: give the plugin a new version (or delete that file if it was never pushed)")
    if wrong:
        return wrong
    for file, content in fresh:
        with open(file, "wb") as f:
            f.write(content)
    old = load(path)
    serial = old["serial"] if old["plugins"] == entries else old["serial"] + 1
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(text_of(serial, entries))
    print(f"serial {serial}, {len(entries)} plugins, {sum(map(len, packages.values()))} bytes")
    return []


def check(root, base):
    entries, packages, wrong = collect(root, URL)
    path = os.path.join(root, "index.json")
    index = load(path)
    if not wrong:
        with open(path, encoding="utf-8", newline="") as f:
            if f.read().replace("\r\n", "\n") != text_of(index.get("serial", 0), entries):
                wrong.append("plugins/index.json isn't what the sources give: run tools/plugins-index.py build")
    there = set(os.listdir(os.path.join(root, "packages")))
    for name, content in packages.items():
        if name not in there:
            wrong.append(f"plugins/packages/{name} is missing: run tools/plugins-index.py build")
        else:
            with open(os.path.join(root, "packages", name), "rb") as f:
                if f.read() != content:
                    wrong.append(f"plugins/packages/{name} isn't what the sources give: a changed plugin needs a new version")
    # an earlier version may stay for a while, for lists fetched before; anything else has no business here
    versions = {e["id"]: number(e["version"]) for e in entries}
    for name in sorted(there - set(packages)):
        m = re.fullmatch(r"([a-z0-9][a-z0-9-]*)-([0-9]+\.[0-9]+\.[0-9]+)\.zip", name)
        if not wrong and (not m or m[1] not in versions or number(m[2]) >= versions[m[1]]):
            wrong.append(f"plugins/packages/{name} belongs to no plugin")
    if base and not wrong:
        wrong += against(root, base, index)
    if not wrong:
        print(f"plugins: serial {index['serial']}, {len(entries)} plugins; sources, packages and index agree")
    return wrong


def main():
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument("what", choices=("build", "check"))
    a.add_argument("--base", help="the commit it's going to be merged into")
    a.add_argument("--root", default=ROOT, help="another folder with convertino/ and community/ in it (tests)")
    a.add_argument("--out", help="write the index and packages there instead")
    a.add_argument("--url", default=URL, help="where that folder will be served")
    a = a.parse_args()
    if (a.url == URL) != (a.out is None):
        sys.exit("--url and --out go together: the index in the repository is for the repository's address")
    wrong = build(a.root, a.out or a.root, a.url) if a.what == "build" else check(a.root, a.base)
    for w in wrong:
        print("error:", w, file=sys.stderr)
    sys.exit(1 if wrong else 0)


main()
