#!/usr/bin/env bash
# The plugin catalogue end to end from the command line: the index script and its rules, a catalogue on 127.0.0.1 that
# behaves and one that doesn't, installing, updating, and every plugin of the project against known results.
#   tools/plugins-smoke.sh <path to the convertino executable>
# Needs python3, and ffmpeg for two of the plugins (skipped without). Works in a settings folder of its own; nothing leaves the computer.
set -euo pipefail
export CONVERTINO_LANG=en PYTHONIOENCODING=utf-8 PYTHONUTF8=1 PYTHONDONTWRITEBYTECODE=1
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
HERE="$(cd "$(dirname "$0")/.." && pwd)"
W="$(mktemp -d)"; PID=
trap '[ -z "$PID" ] || kill $PID 2>/dev/null || true; rm -rf "$W"' EXIT
cd "$W"
native() { if command -v cygpath > /dev/null; then cygpath -m "$1"; else echo "$1"; fi; }
export CONVERTINO_APPDATA="$(native "$W")/settings"
unset CONVERTINO_HOME CONVERTINO_PLUGIN_INDEX
fail() { echo "FAIL: $*"; exit 1; }
ok() { echo "ok   $*"; }
no() { if "$@" > no.txt 2>&1 < /dev/null; then cat no.txt; fail "should have refused: ${*:2}"; fi; }
says() { tr -d '\r' < "$2" | grep -qF -- "$1" || { cat "$2"; fail "$3: it doesn't say \"$1\""; }; ok "$3"; }
PY="$(command -v python3 || command -v python)"
if ! "$PY" -c 1 2> /dev/null; then PY="$(command -v python)"; fi
INDEX="$(native "$HERE")/tools/plugins-index.py"
"$BIN" plugin list > /dev/null || fail "plugin list"

echo "== the index in the repository"
"$PY" "$INDEX" check > out.txt 2>&1 || { cat out.txt; fail "index check"; }; ok "$(tr -d '\r' < out.txt)"
"$BIN" plugin check-index "$(native "$HERE")/plugins/index.json" > out.txt || { cat out.txt; fail "the app doesn't accept the index"; }; ok "the app reads it: $(tr -d "\r" < out.txt | tail -n 1)"

echo "== the script: same bytes everywhere, and what it refuses"
fresh() { rm -rf "$1"; mkdir "$1"; cp -R "$HERE/plugins/convertino" "$HERE/plugins/community" "$HERE/plugins/packages" "$HERE/plugins/index.json" "$1/"; }
fresh repo
"$PY" - <<'E'
# a checkout with Windows line endings
import os
for at, _, names in os.walk("repo/convertino"):
    for n in names:
        p = os.path.join(at, n); b = open(p, "rb").read().replace(b"\r\n", b"\n").replace(b"\n", b"\r\n"); open(p, "wb").write(b)
E
"$PY" "$INDEX" check --root repo > out.txt 2>&1 || { cat out.txt; fail "line endings change the packages"; }; ok "a checkout with other line endings gives the same packages"
broken() { # what, python that breaks it, what the check says
    fresh repo; (cd repo && "$PY" -c "$2")
    no "$PY" "$INDEX" check --root repo; tr -d '\r' < no.txt | grep -q -- "$3" || { cat no.txt; fail "$1: wrong reason"; }; ok "refused: $1"
}
J='import json; p="convertino/text-tidy/plugin.json"; m=json.load(open(p,encoding="utf-8"));'
S='; json.dump(m,open(p,"w",encoding="utf-8"),indent=1)'
broken "a source that changed" 'open("convertino/text-tidy/tidy.py","a").write("# more\n")' "isn't what the sources give"
broken "a package that changed" 'open("packages/text-tidy-1.0.0.zip","ab").write(b"x")' "isn't what the sources give"
broken "an index that changed" 's=open("index.json").read(); open("index.json","w").write(s.replace("Text tidy","Text tidier"))' "isn't what the sources give"
broken "a package of no plugin" 'open("packages/other-1.0.0.zip","w").write("x")' "belongs to no plugin"
broken "a program file" 'open("convertino/text-tidy/tool.dat","wb").write(b"MZ\x90\0\xff")' "isn't text"
broken "a hidden character" 'open("convertino/text-tidy/tidy.py","a",encoding="utf-8").write("# \u202e\n")' "invisible character"
broken "an encoded command" "${J}m['petals'][0]['run']['windows']['args'][0]='-enc'$S" "encoded command"
broken "going online unsaid" 'open("convertino/text-tidy/tidy.py","a").write("import urllib.request\n")' "goes online"
broken "someone else as Convertino" 'import os; os.rename("convertino/text-tidy","community/text-tidy")' "only for those"
broken "a version that isn't one" "${J}m['version']='1.0'$S" "three numbers"
broken "a licence nobody knows" "${J}m['licence']='Free for friends'$S" "licence"
if command -v git > /dev/null; then
    fresh repo
    g() { git -C repo -c user.name=t -c user.email=t@example.invalid -c commit.gpgsign=false -c core.autocrlf=false "$@"; }
    g init -q; g add -A 2> /dev/null; g commit -qm one
    "$PY" "$INDEX" check --root repo --base HEAD > /dev/null || fail "against itself"
    echo '# more' >> repo/convertino/text-tidy/tidy.py; rm repo/packages/text-tidy-1.0.0.zip; "$PY" "$INDEX" build --root repo > /dev/null
    no "$PY" "$INDEX" check --root repo --base HEAD; says "still 1.0.0" no.txt "refused: new content under an old version"
    g checkout -q .; "$PY" -c 's=open("repo/index.json",encoding="utf-8").read(); open("repo/index.json","w",encoding="utf-8",newline="\n").write(s.replace("\"serial\": ","\"serial\": 9",1))'; g commit -qam two
    "$PY" -c 's=open("repo/index.json",encoding="utf-8").read(); open("repo/index.json","w",encoding="utf-8",newline="\n").write(s.replace("\"serial\": 9","\"serial\": ",1))'
    no "$PY" "$INDEX" check --root repo --base HEAD; says "serial has to be over" no.txt "refused: a serial that goes back"
fi

echo "== catalogues to test with, on 127.0.0.1"
cat > server.py <<'E'
import functools, http.server, sys, time
class H(http.server.SimpleHTTPRequestHandler):
    def do_GET(self):
        with open("asked.txt", "a") as f: f.write(f"{self.path} {self.headers.get('User-Agent')} {self.headers.get('Cookie')}\n")
        if self.path.startswith("/moved/"):
            self.send_response(302); self.send_header("Location", self.path.replace("/moved/", "/good/")); self.end_headers(); return
        if self.path.startswith("/endless/"):
            self.send_response(200); self.end_headers()
            try:
                while True: self.wfile.write(b" " * 65536)
            except OSError: return
        super().do_GET()
    def log_message(self, *a): pass
s = http.server.ThreadingHTTPServer(("127.0.0.1", 0), functools.partial(H, directory="www"))
open("port.txt", "w").write(str(s.server_port))
s.serve_forever()
E
mkdir www; "$PY" server.py & PID=$!
for i in 1 2 3 4 5 6 7 8 9 10; do [ -s port.txt ] && break; sleep 0.5; done
AT="http://127.0.0.1:$(cat port.txt)"
fresh repo
mkdir repo/community/echo-path
cat > repo/community/echo-path/plugin.json <<'E'
{ "id": "echo-path", "name": "Echo path", "version": "1.0.0", "author": "Somebody Else", "licence": "MIT", "description": "Says where a file is.", "network": "Nothing really, this is a test.",
  "needs": { "any": ["no-such-program-here"] },
  "petals": [ { "id": "say", "name": "Say", "for": ["txt"], "run": { "windows": { "program": "powershell", "args": ["-NoProfile", "-Command", "exit 0"] }, "any": { "program": "sh", "args": ["-c", "true"] } } } ] }
E
publish() { mkdir -p "www/$1"; "$PY" "$INDEX" build --root repo --out "www/$1" --url "$AT/$1/" > build.txt || { cat build.txt; fail "building the catalogue"; }; }
use() { export CONVERTINO_PLUGIN_INDEX="$AT/$1/index.json"; }
publish good; use good

echo "== nothing is asked without a yes"
no "$BIN" plugin search; says "GitHub" no.txt "it says who is asked"
no "$BIN" plugin install text-tidy
[ ! -s asked.txt ] || fail "a request before the yes: $(cat asked.txt)"; ok "no request before the yes"
[ ! -d settings/plugins/text-tidy ] || fail "installed without a yes"
"$BIN" plugin search --yes > out.txt || { cat out.txt; fail search; }
says "TEST catalogue ($AT/good/), not the real one" out.txt "a test's catalogue says so"
grep -q "^/good/index.json Convertino/[0-9.]* None$" asked.txt || { cat asked.txt; fail "more in the request than expected"; }; ok "the request says nothing but Convertino's version"
[ "$(wc -l < asked.txt | tr -d ' ')" = 1 ] || fail "more than one request"

echo "== where the list may come from"
bad() { CONVERTINO_PLUGIN_INDEX="$1" no "$BIN" plugin search --yes; tr -d '\r' < no.txt | grep -q "for Convertino's own tests" || { cat no.txt; fail "took $1"; }; }
: > asked.txt; P="${AT#http://}"
for u in "https://example.invalid/index.json" "http://example.invalid/index.json" "http://192.0.2.1/index.json" "https://$P/good/index.json" "http://localhost.example.invalid/index.json" \
    "http://127.0.0.1@example.invalid/index.json" "http://user@$P/good/index.json" "$AT/good/index.json?x" "$AT/good/other.json" "file:///etc/passwd" "nonsense"; do bad "$u"; done
ok "another address in CONVERTINO_PLUGIN_INDEX stops it"
( export CONVERTINO_HOME="$(native "$W")/settings2"; unset CONVERTINO_APPDATA; bad "$AT/good/index.json" ); ok "and so does one without a settings folder for tests"
[ ! -s asked.txt ] || fail "asked anyway"

echo "== search"
"$BIN" plugin search subtitles > out.txt; says "subtitle-shift 1.0.0" out.txt "finds by word"
[ "$(grep -c '^[a-z]' out.txt)" = 1 ] || { cat out.txt; fail "found too much"; }
"$BIN" plugin search echo-path > out.txt; says "by Somebody Else, not by the Convertino project" out.txt "says whose it is"
says "missing here: no-such-program-here" out.txt "says which program is missing"; says "goes online: Nothing really" out.txt "says what goes online"

echo "== install: the same card as for a file"
no "$BIN" plugin install text-tidy; says "nothing installed: add --yes" no.txt "waits for the yes"
[ -z "$(ls -A settings/plugins)" ] || fail "leftovers: $(ls -A settings/plugins)"
"$BIN" plugin install text-tidy --yes > out.txt || { cat out.txt; fail install; }
says "Made by the Convertino project" out.txt "whose it is"; says "tidy.p" out.txt "the commands"; says "with your rights" out.txt "the warning"
"$BIN" plugin install echo-path --yes > out.txt; says "made by Somebody Else and not by the Convertino project" out.txt "someone else's says so"; says "someone else's program" out.txt "with the full warning"
"$BIN" plugin install text-tidy --yes > out.txt; says "already installed" out.txt "not twice"
no "$BIN" plugin install no-such-plugin; says "no plugin called" no.txt "an unknown id"
cp -R repo/convertino/link-tools mine
"$BIN" plugin install ./mine --yes > out.txt; says "not from the catalogue" out.txt "a folder that calls itself Convertino's isn't believed"
"$BIN" plugin search link-tools > out.txt; says "you have one from a file" out.txt "and gets no updates"

echo "== update"
"$BIN" plugin update > out.txt; says "up to date" out.txt "nothing new"
printf 'a\nb\n' > t.txt
"$PY" - <<'E'
import json
p = "repo/convertino/text-tidy/plugin.json"; m = json.load(open(p, encoding="utf-8"))
m["version"] = "1.0.1"; json.dump(m, open(p, "w", encoding="utf-8"), indent=1)
open("repo/convertino/text-tidy/tidy.py", "a").write("# newer\n")
E
publish good
"$BIN" plugin search tidy > out.txt; says "update: you have 1.0.0" out.txt "the list names the update"
no "$BIN" plugin update; says "nothing installed: add --yes" no.txt "an update waits for a yes too"
says "The commands are the same as in version 1.0.0. 2 files are different." no.txt "what is different"
"$BIN" plugin list | grep "^text-tidy" | grep -q " 1.0.0 .* on " || fail "the old one should still be on"
"$BIN" plugin update --yes > /dev/null || fail update; "$BIN" plugin list | grep -q "^text-tidy  *1.0.1 " || fail "not updated"; ok "updated"
"$PY" - <<'E'
import json
p = "repo/convertino/text-tidy/plugin.json"; m = json.load(open(p, encoding="utf-8"))
m["version"] = "1.0.10"; m["petals"][0]["run"] = {"any": {"program": "other", "args": ["{in}", "{out}", "all"]}}; m["petals"][1]["id"] = "sorted2"
json.dump(m, open(p, "w", encoding="utf-8"), indent=1)
E
publish good
no "$BIN" plugin update text-tidy
says "The commands aren't the same" no.txt "changed commands are announced"; says "changed, it was: " no.txt "with what it ran before"; says "<- new" no.txt "a new petal is marked"; says "No longer there: Sorted lines" no.txt "one that goes is named"
says "needs other, which isn't here" no.txt "and the missing program"
echo x >> settings/plugins/text-tidy/tidy.py
no "$BIN" plugin install text-tidy; says "nothing to compare with" no.txt "a tampered copy isn't compared with"
"$BIN" plugin search tidy > out.txt; says "its files changed" out.txt "and shows in the list"
"$BIN" plugin remove text-tidy > /dev/null

echo "== going back"
cp -R www/good www/older; "$PY" - <<'E'
import json
i = json.load(open("www/good/index.json", encoding="utf-8")); i["serial"] -= 1
i["plugins"] = [p for p in i["plugins"] if p["id"] != "file-list"]
json.dump(i, open("www/good/index.json", "w", encoding="utf-8"))
E
"$BIN" plugin search file-list > out.txt; says "older list" out.txt "an older list isn't used"; says "file-list 1.0.0" out.txt "the newer one stays"
"$PY" - <<'E'
import json
i = json.load(open("www/good/index.json", encoding="utf-8")); i["serial"] += 1
json.dump(i, open("www/good/index.json", "w", encoding="utf-8"))
E
"$BIN" plugin search file-list > out.txt; says "older list" out.txt "nor another one with the same number"
rm -rf www/good; mv www/older www/good
"$BIN" plugin install csv-check --yes > /dev/null
"$PY" - <<'E'
import json
p = "repo/convertino/csv-check/plugin.json"; m = json.load(open(p, encoding="utf-8")); m["version"] = "0.9.0"; json.dump(m, open(p, "w", encoding="utf-8"), indent=1)
E
publish good
"$BIN" plugin update --yes > out.txt; says "up to date" out.txt "a lower version is no update"
no "$BIN" plugin install csv-check --yes; says "newer CSV check than the catalogue" no.txt "and can't be installed over it"
"$BIN" plugin remove csv-check > /dev/null

echo "== a catalogue that lies"
"$PY" - "$AT" <<'E'
import copy, json, os, shutil, sys
good = json.load(open("www/good/index.json", encoding="utf-8")); at = sys.argv[1]
def make(name, change):
    d = "www/" + name; shutil.copytree("www/good", d); i = copy.deepcopy(good)
    for p in i["plugins"]: p["url"] = p["url"].replace("/good/", f"/{name}/")
    r = change(i, next(p for p in i["plugins"] if p["id"] == "log-digest")); json.dump(i if r is None else r, open(d + "/index.json", "w", encoding="utf-8"))
def edit(**k): return lambda i, p: p.update(k)
def top(**k): return lambda i, p: i.update(k)
bad = {
    "url-other": edit(url="https://example.invalid/packages/log-digest-1.0.0.zip"), "url-user": edit(url=at.replace("//", "//x@") + "/url-user/packages/log-digest-1.0.0.zip"),
    "url-up": edit(url=at + "/url-up/packages/../packages/log-digest-1.0.0.zip"), "id-path": edit(id="../../x"), "id-newline": edit(id="log-digest\n"), "id-device": edit(id="con"), "version-text": edit(version="latest"),
    "version-four": edit(version="1.0.0.0"), "version-zero": edit(version="01.0.0"), "bidi": edit(name="Log \u202etsegid"), "newline": edit(author="Convertino\nmade by us"), "long": edit(description="x" * 5000),
    "size-huge": edit(size=1 << 40), "size-minus": edit(size=-1), "size-text": edit(size="10"), "hash-short": edit(sha256="abc"), "hash-none": lambda i, p: p.pop("sha256") and None, "maker": edit(madeBy="microsoft"),
    "system": edit(systems=["dos"]), "system-none": edit(systems=[]), "needs-path": edit(needs={"windows": ["../x"], "linux": ["../x"], "mac": ["../x"]}), "petals-none": edit(petals=[]), "petals-odd": edit(petals="many"),
    "twice": lambda i, p: i["plugins"].append(p), "serial": top(serial=0), "serial-huge": top(serial=1 << 62), "format": top(format="1"), "list": lambda i, p: [1, 2], "none": top(plugins=None),
    "many": lambda i, p: i.update(plugins=[dict(p, id=f"p{n}", url=f"{at}/many/packages/p{n}-1.0.0.zip") for n in range(501)]),
}
for n, c in bad.items(): make(n, c)
os.makedirs("www/deep"); open("www/deep/index.json", "w").write("[" * 100000)
os.makedirs("www/html"); open("www/html/index.json", "w").write("<!doctype html>")
os.makedirs("www/empty"); open("www/empty/index.json", "w").close()
open("bad.txt", "w", newline="\n").write("\n".join([*bad, "deep", "html", "empty"]) + "\n")
make("newer", top(format=2))
make("wrong-hash", edit(sha256="0" * 64)); make("wrong-size", lambda i, p: p.update(size=p["size"] - 1)); make("wrong-more", lambda i, p: p.update(size=p["size"] + 1))
make("wrong-name", edit(name="Something nicer")); make("wrong-author", edit(author="Convertino Project")); make("wrong-network", edit(network="Never"))
make("gone", lambda i, p: os.remove("www/gone/packages/log-digest-1.0.0.zip"))
make("withdrawn", lambda i, p: i["plugins"].remove(next(x for x in i["plugins"] if x["id"] == "echo-path")))
E
for n in $(cat bad.txt); do use "$n"; no "$BIN" plugin search; tr -d '\r' < no.txt | grep -q "damaged" || { cat no.txt; fail "$n: wrong reason"; }; done; ok "$(wc -l < bad.txt | tr -d ' ') damaged lists, nothing taken from any"
use newer; no "$BIN" plugin search; says "newer Convertino" no.txt "a list for a later version says so"
for n in wrong-hash wrong-size wrong-more wrong-name wrong-author wrong-network gone; do use $n; no "$BIN" plugin install log-digest --yes; ok "$n: $(tr -d '\r' < no.txt | tail -n 1)"; done
[ ! -d settings/plugins/log-digest ] || fail "installed one of them"
[ -z "$(ls -A settings/plugins | grep '^\.' || true)" ] || fail "leftovers: $(ls -A settings/plugins)"; ok "no leftovers"
use moved; : > asked.txt; no "$BIN" plugin search; says "answered 302" no.txt "a redirect isn't followed"; if grep -q good asked.txt; then fail "followed it"; fi
use endless; no "$BIN" plugin search; says "more than expected" no.txt "an endless answer is cut off"
use withdrawn; "$BIN" plugin update > out.txt; says "echo-path isn't in the catalogue any more" out.txt "one that was taken out is pointed at"

echo "== every plugin of the project does what it says"
publish all; use all
# back to the versions of the repository
rm -rf www/all; fresh repo; publish all
"$BIN" plugin remove link-tools > /dev/null
for p in subtitle-shift file-list folder-checksums csv-check log-digest link-tools text-tidy sound-picture playback-speed; do "$BIN" plugin install $p --yes > out.txt 2>&1 || { cat out.txt; fail "$p"; }; done; ok "all installed"
D="It's [1] & Ünï (x)"; mkdir -p "$D"; cd "$D"
run() { "$BIN" run "plugin-$1" "$2" > "$W/run.txt" 2>&1 || { cat "$W/run.txt"; fail "$1 on $2"; }; }
wont() { if "$BIN" run "plugin-$1" "$2" > "$W/run.txt" 2>&1; then cat "$W/run.txt"; fail "$1 should have failed on $2"; fi; tr -d '\r' < "$W/run.txt" | grep -q "$3" || { cat "$W/run.txt"; fail "$1: wrong reason"; }; [ ! -e "$4" ] || fail "$1 left $4"; ok "$1: \"$3\""; }
"$PY" - <<'E'
import os
def w(n, b): open(n, "wb").write(b)
w("a'b [2] ü.srt", "1\r\n00:00:00,500 --> 00:00:02,000\r\nПривет --> мир\r\n\r\n2\r\n01:59:59,900 --> 02:00:01,050 X1:40\r\nend\r\n".encode("cp1251"))
w("v.vtt", b"WEBVTT\n\n00:59.900 --> 01:00.100 align:start\nhi\n\n59:59.900 --> 01:00:00.000\nho\n")
w("none.srt", b"nothing\n"); w("u16.srt", "1\n00:00:01,000 --> 00:00:02,000\nx\n".encode("utf-16"))
os.makedirs("Pics/Ä sub/empty"); w("Pics/b.TXT", b"12345"); w("Pics/a, \u00fc.bin", b"x" * 2048); w("Pics/Ä sub/=1+1.csv", b""); w("Pics/_z", b"abc")
for r, d, f in os.walk("Pics"):
    for n in f: os.utime(os.path.join(r, n), (1700000000, 1700000000))
w("t [1].csv", "\ufeffName,Amount,Note\r\nBakı,1.50,\"a \"\"q\"\", b\r\nsecond line\"\r\nBakı,2,x\r\nGəncə,-3.25,x\r\nBakı,2,x\r\n,10,x,extra\r\n\r\n".encode())
w("semi.csv", "Имя;Сумма\nА;1,5\nБ;2,5\nА;1,5\n".encode("cp1251")); w("open.csv", b'a,b\n1,"x\n2,y\n'); w("once.csv", b"a,b\n1,2\n")
w("tab.tsv", b"a\tb\n1\t2\n1\t2\n")
w("app.log", "\n".join(["2026-01-02 03:04:05 INFO start"] + [f"2026-01-02 03:05:{i:02d} ERROR user {i} can't log in from 10.0.0.{i}" for i in range(12)] + ["2026-01-02 04:00:00 [Warning] disk 91%", "plain", "Errors were fine", "2026-01-02 05:00:00 debug x"]).encode() + b"\n")
w("calm.log", b"all good\n")
w("l.md", "\ufeffSee [a](https://Example.com/p?utm_source=x&id=5&fbclid=1#top), (https://example.com/a_(b)). Тест https://youtu.be/abc?si=zz&t=5!\nhttps://example.com/?gclid=1\nhttps://example.com/p?q=utm_source\n".encode())
w("l.html", b'<a href="https://example.com/?a=1&amp;utm_medium=m&amp;b=2">x</a>\n'); w("clean.txt", b"https://example.com/?a=1\n")
w("m.txt", "\ufeffone\u00a0two\u200b  \r\n\r\n\r\n\r\nthree\u00ad\t\r\n\r\n".encode()); w("old.txt", "\u0420\u0430\u0434 \u0430\u00a0\u0431  \nx\n".encode("cp1251")); w("s.txt", "b\nB\na\n\nÄ\nä\nb\n_\nZ\n".encode()); w("blank.txt", b" \n\n")
E
same() { "$PY" - "$1" "$2" <<'E' || fail "$1"
import sys
got, want = open(sys.argv[1], "rb").read(), eval(sys.argv[2])
if got != want: print("got   ", got, "\nwanted", want); sys.exit(1)
E
ok "${3:-$1}"; }
run subtitle-shift.srt-later-1000 "a'b [2] ü.srt"
same "a'b [2] ü (Later 1 s).srt" '"1\r\n00:00:01,500 --> 00:00:03,000\r\nПривет --> мир\r\n\r\n2\r\n02:00:00,900 --> 02:00:02,050 X1:40\r\nend\r\n".encode("cp1251")'
run subtitle-shift.srt-earlier-1000 "a'b [2] ü.srt"
same "a'b [2] ü (Earlier 1 s).srt" '"1\r\n00:00:00,000 --> 00:00:01,000\r\nПривет --> мир\r\n\r\n2\r\n01:59:58,900 --> 02:00:00,050 X1:40\r\nend\r\n".encode("cp1251")'
run subtitle-shift.vtt-later-200 v.vtt
same "v (Later 0.2 s).vtt" 'b"WEBVTT\n\n01:00.100 --> 01:00.300 align:start\nhi\n\n01:00:00.100 --> 01:00:00.200\nho\n"'
wont subtitle-shift.srt-later-1000 none.srt "No subtitle times" "none (Later 1 s).srt"; wont subtitle-shift.srt-later-1000 u16.srt "UTF-16" "u16 (Later 1 s).srt"

run file-list.table Pics
"$PY" - <<'E' || fail "file list"
import csv, sys, time
t = time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(1700000000))
got = list(csv.reader(open("Pics (File list).csv", encoding="utf-8-sig", newline="")))
want = [["Path", "Type", "Bytes", "Modified"], ["Pics/_z", "", "3", t], ["Pics/a, ü.bin", "bin", "2048", t], ["Pics/b.TXT", "txt", "5", t], ["Pics/Ä sub/=1+1.csv", "csv", "0", t]]
if sorted(got[1:]) != sorted(want[1:]) or got[0] != want[0] or got[-1] != want[-1]: print(got); sys.exit(1)
E
ok "file list"
run file-list.tree Pics; "$PY" - <<'E' || fail "folder tree"
import sys
t = open("Pics (Folder tree).txt", encoding="utf-8").read()
if not (t.startswith("Pics/  (2 folders, 4 files, 2.0 KB)\n") and "a, ü.bin  2.0 KB\n" in t and "└─ Ä sub/\n   ├─ =1+1.csv  0 B\n   └─ empty/\n" in t): print(t); sys.exit(1)
E
ok "folder tree"
run folder-checksums.sha256 Pics; "$PY" - <<'E' || fail "checksums"
import hashlib, sys
lines = open("Pics (Checksums).sha256", encoding="utf-8", newline="").read().splitlines()
names = [l.split("  ", 1)[1] for l in lines]
if names != sorted(names) or len(names) != 4 or any(hashlib.sha256(open(n, "rb").read()).hexdigest() != l.split("  ", 1)[0] for l, n in zip(lines, names)): print(lines); sys.exit(1)
E
"$BIN" run verify "Pics (Checksums).sha256" > "$W/run.txt" 2>&1 || { cat "$W/run.txt"; fail "Convertino's own Verify doesn't take the list"; }; ok "checksums, and Verify reads them"
printf 'other' > Pics/b.TXT; if "$BIN" run verify "Pics (Checksums).sha256" > "$W/run.txt" 2>&1; then cat "$W/run.txt"; fail "a changed file wasn't noticed"; fi; ok "and a changed file is noticed"
mkdir "Nothing in it"; wont folder-checksums.sha256 "Nothing in it" "no files" "Nothing in it (Checksums).sha256"

run csv-check.report "t [1].csv"
same "t [1] (Table check).txt" '"""Rows:      5 and the first one with the names
Columns:   3, separated by comma
Repeated:  1
Broken:    1 (another number of columns, first in line 7)

1. Name
   filled 4 of 5, 2 different
   most often: Bakı (3)

2. Amount
   filled 5 of 5, 4 different
   smallest -3.25, largest 10, sum 12.25, average 2.45

3. Note
   filled 5 of 5, 2 different
   most often: x (4)
""".replace("\r", "").encode()'
run csv-check.unique-csv semi.csv; same "semi (No repeats).csv" '"Имя;Сумма\nА;1,5\nБ;2,5\n".encode("cp1251")'
run csv-check.unique-tsv tab.tsv; same "tab (No repeats).tsv" 'b"a\tb\n1\t2\n"'
wont csv-check.unique-csv once.csv "No row repeats" "once (No repeats).csv"; wont csv-check.report open.csv "line 2 is never closed" "open (Table check).txt"
run log-digest.digest app.log
same "app (Log digest).txt" '"""Lines:     17
From:      2026-01-02 03:04:05
To:        2026-01-02 05:00:00
Errors:    12
Warnings:  1
Info:      1
Debug:     1

Errors and warnings that repeat most (numbers and ids count as the same)

12 x, first in line 2
   2026-01-02 03:05:00 ERROR user 0 can'"'"'t log in from 10.0.0.0

1 x, first in line 14
   2026-01-02 04:00:00 [Warning] disk 91%
""".replace("\r", "").encode()'
run log-digest.digest calm.log; same "calm (Log digest).txt" 'b"Lines:     1\n\nNo errors or warnings in it\n"'
run link-tools.list l.md
same "l (Links).txt" 'b"https://Example.com/p?utm_source=x&id=5&fbclid=1#top\nhttps://example.com/a_(b)\nhttps://youtu.be/abc?si=zz&t=5\nhttps://example.com/?gclid=1\nhttps://example.com/p?q=utm_source\n"'
run link-tools.clean-md l.md
same "l (No trackers).md" '"\ufeffSee [a](https://Example.com/p?id=5#top), (https://example.com/a_(b)). Тест https://youtu.be/abc?t=5!\nhttps://example.com/\nhttps://example.com/p?q=utm_source\n".encode()'
run link-tools.clean-html l.html; same "l (No trackers).html" 'b"<a href=\"https://example.com/?a=1&amp;b=2\">x</a>\n"'
wont link-tools.clean-txt clean.txt "no tracking parts" "clean (No trackers).txt"; wont link-tools.list s.txt "No web links" "s (Links).txt"
run text-tidy.tidy m.txt; same "m (Tidy).txt" '"\ufeffone two\r\n\r\nthree\r\n".encode()'
run text-tidy.tidy old.txt; same "old (Tidy).txt" '"\u0420\u0430\u0434 \u0430\u00a0\u0431\nx\n".encode("cp1251")' "an old encoding keeps its letters"
run text-tidy.sorted s.txt; same "s (Sorted lines).txt" '"a\nB\nb\nZ\n_\nÄ\nä\n".encode()'
run text-tidy.unique s.txt; same "s (No repeats).txt" '"b\nB\na\n\nÄ\nä\n_\nZ\n".encode()'
wont text-tidy.tidy blank.txt "no text" "blank (Tidy).txt"
if command -v ffmpeg > /dev/null; then
    ffmpeg -v error -f lavfi -i testsrc=s=161x121:r=10:d=3 -f lavfi -i sine=d=3 -c:v mjpeg -c:a pcm_s16le v.avi < /dev/null
    ffmpeg -v error -f lavfi -i testsrc=s=160x120:r=10:d=3 -c:v mjpeg silent.avi < /dev/null
    ffmpeg -v error -f lavfi -i sine=d=3 -c:a pcm_s16le s.wav < /dev/null
    long() { "$PY" -c 'import re,subprocess,sys
o = subprocess.run(["ffmpeg", "-nostdin", "-i", sys.argv[1]], stderr=subprocess.PIPE).stderr.decode("utf-8", "replace"); h, m, s = re.search(r"Duration: (\d+):(\d+):([\d.]+)", o).groups()
d = int(h) * 3600 + int(m) * 60 + float(s); sys.exit(0 if abs(d - float(sys.argv[2])) < .25 else f"{sys.argv[1]} is {d} s long")' "$1" "$2" || fail "length"; ok "$1"; }
    run playback-speed.audio-1-5 s.wav; long "s (Speed 1.5x).m4a" 2
    run playback-speed.video-2 v.avi; long "v (Speed 2x).mp4" 1.5
    run playback-speed.video-1-25 silent.avi; long "silent (Speed 1.25x).mp4" 2.4
    run sound-picture.waveform s.wav; run sound-picture.spectrogram v.avi; run sound-picture.waveform v.avi
    for f in "s (Waveform).png" "v (Spectrogram).png" "v (Waveform).png"; do [ "$(head -c 4 "$f" | tail -c 3)" = PNG ] || fail "$f"; done; ok "pictures of sound"
    if "$BIN" run plugin-sound-picture.waveform silent.avi > "$W/run.txt" 2>&1; then fail "a waveform of silence"; fi; ok "a video without sound: refused"
else echo "skip playback-speed and sound-picture: no ffmpeg"; fi
cd "$W"
"$BIN" plugin list > out.txt; if grep -q "changed" out.txt; then cat out.txt; fail "a plugin wrote into its own folder"; fi; ok "no plugin changed itself"

echo "== offline"
kill $PID; wait $PID 2> /dev/null || true; PID=
"$BIN" plugin search tidy > out.txt; says "is this computer online?" out.txt "says it can't reach the list"; says "text-tidy 1.0.0" out.txt "and shows the one from last time"
"$BIN" plugin remove text-tidy > /dev/null
no "$BIN" plugin install text-tidy --yes; [ ! -d settings/plugins/text-tidy ] || fail "installed from nowhere"; ok "nothing to install offline"
if grep -rq "$AT" settings/plugins.json; then fail "plugins.json"; fi
if [ "${OS:-}" = Windows_NT ]; then
    echo "== the Microsoft Store copy"
    CONVERTINO_PRETEND_PACKAGED=1 "$BIN" update > out.txt; says "from the Microsoft Store" out.txt "it doesn't update itself, and asks nobody"
    "$BIN" --packaged-selftest none taken > out.txt; says "packaged False, real False, imported False" out.txt "this copy isn't one, and nothing comes of nothing"
    grep -q '"LaunchAtStartup":false' taken/settings.json || fail "a fresh Store copy would start with Windows unasked"; ok "a fresh one doesn't start with Windows by itself"; rm -rf taken
    mkdir -p old/models old/keys old/plugins/x old/plugins/.new-1; for f in settings.json convertino.log rename.json models/big.onnx keys/deepl.dpapi plugins/x/plugin.json plugins/.new-1/y recipes.json; do echo "$f" > "old/$f"; done
    find old -type f | xargs cat > before.txt
    "$BIN" --packaged-selftest old taken > out.txt; says "imported True" out.txt "a first start takes over the settings of a normal copy"
    [ "$(cd taken && find . -type f | LC_ALL=C sort | tr '\n' ' ')" = "./keys/deepl.dpapi ./plugins/x/plugin.json ./recipes.json ./settings.json " ] || { find taken -type f; fail "took over the wrong files"; }; ok "without models, the log and unfinished things"
    find old -type f | xargs cat | cmp -s - before.txt || fail "the normal copy's settings changed"; [ ! -e taken.new ] || fail leftovers; ok "which stay as they are"
fi
echo "plugins smoke: all good"
