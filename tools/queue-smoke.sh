#!/usr/bin/env bash
# Big batches: many files on one petal, end to end.
#   tools/queue-smoke.sh <path to the convertino executable>
# One bad file among many, a retry, a crash at every point of moving a result into place, sources that vanish or change,
# pause and cancel from another process, and petals that must never be split. Needs python3 for the samples.
set -euo pipefail
export CONVERTINO_NO_OFFICE=1 CONVERTINO_LANG=en CONVERTINO_QUEUE_FROM=5
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
W="$(cd "$(mktemp -d)" && pwd -P)"; trap 'rm -rf "$W"' EXIT
export CONVERTINO_APPDATA="$W/appdata" TMPDIR="$W/tmp"; mkdir -p "$CONVERTINO_APPDATA" "$TMPDIR" "$W/w"
if command -v cygpath > /dev/null; then CONVERTINO_APPDATA="$(cygpath -w "$CONVERTINO_APPDATA")"; TMP="$(cygpath -w "$TMPDIR")"; export TMP TEMP="$TMP"; fi
Q="$W/appdata/queue"
PY="$(command -v python3 || command -v python)"
fail() { echo "FAIL: $*"; ls -la; tail -5 "$W/appdata/convertino.log" 2> /dev/null || true; exit 1; }
count() { ls -A | grep -c "$1" || true; }
is() { [ "$2" = "$3" ] || fail "$1: $2, not $3"; echo "ok   $1: $3"; }
code() { local want=$1; shift; local got=0; "$BIN" "$@" > "$W/out.log" 2>&1 || got=$?; [ "$got" = "$want" ] || { cat "$W/out.log"; fail "exit $got, not $want: $*"; }; echo "ok   exit $want: $1 $2"; }
says() { grep -q -- "$1" "$W/out.log" || { cat "$W/out.log"; fail "nothing about: $1"; }; echo "ok   says $1"; }
id() { "$BIN" queue list | tr -d '\r' | sed -n 's/^\([0-9]\{6\}-[0-9]\{6\}-[0-9a-f]\{4\}\).*/\1/p' | head -1; }
# nothing hidden left beside the files, no list, no work folder
clean() {
    [ "$(count '^\.convertino')" = 0 ] || fail "a half-moved file was left"
    [ -z "$(ls "$Q" 2> /dev/null | grep -E '\.(json|log|ask|tmp)$' || true)" ] || { ls "$Q"; fail "the list wasn't cleared"; }
    [ -z "$(ls "$Q/work" "$TMPDIR"/convertino*/batches 2> /dev/null | grep -E '^[0-9]{6}-' || true)" ] || fail "a work folder was left"
    echo "ok   nothing left behind"
}
fresh() { cd "$W"; rm -rf w; mkdir w; cd w; "$PY" "$W/make.py" "$@"; }

cat > "$W/make.py" <<'E'
import struct, sys, zlib
n, side = int(sys.argv[1]), int(sys.argv[2]) if len(sys.argv) > 2 else 40
def png(name, seed):
    raw = b''.join(b'\0' + bytes((x * seed + y * 7) & 255 for x in range(side * 3)) for y in range(side))
    c = lambda t, d: struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d))
    open(name, 'wb').write(b'\x89PNG\r\n\x1a\n' + c(b'IHDR', struct.pack('>IIBBBBB', side, side, 8, 2, 0, 0, 0)) + c(b'IDAT', zlib.compress(raw)) + c(b'IEND', b''))
for i in range(1, n + 1): png('p%03d.png' % i, i)
E

part() { [ -z "${ONLY:-}" ] || [ "$ONLY" = "$1" ]; }
if [ -z "${ONLY:-}" ]; then
echo "== one bad file doesn't stop the rest"
fresh 12
echo "not a picture" > p005.png
cp p001.png "ağac & \$(touch pwned) 'x'.png"
code 1 convert ./*.png --to webp
says "error: p005.png:"
says "12 of 13 done, 1 failed"
is "results" "$(count '\.webp$')" 12
[ ! -e pwned ] || fail "a name ran as a command"
code 0 queue list
says "failed: 1"
says "p005.png:"
cp p006.png p005.png
code 0 queue retry
is "results after the retry" "$(count '\.webp$')" 13
is "duplicates" "$(count '(2)')" 0
code 0 queue list
says "the queue is empty"
clean

echo "== few files, the same way, without a list"
fresh 3
echo nope > p002.png
code 1 convert p001.png p002.png p003.png --to jpg
says "error: p002.png:"
is "results" "$(count '\.jpg$')" 2
clean

echo "== a crash at every step of the move"
for at in moving:3 staged:3 half:3 moved:3; do
    fresh 8
    if CONVERTINO_QUEUE_CRASH=$at "$BIN" convert ./*.png --to webp > /dev/null 2>&1; then fail "it should have died at $at"; fi
    code 0 queue list
    says "interrupted"
    [ "$(count '\.webp$')" -lt 8 ] || fail "died too late"
    code 0 queue resume
    is "results after a crash at $at" "$(count '\.webp$')" 8
    is "duplicates" "$(count '(2)')" 0
    for f in *.webp; do [ -s "$f" ] || fail "$f is empty"; done
    clean
done

echo "== a folder as a result, cut in the middle"
fresh 6
"$BIN" convert p001.png p002.png p003.png --to pdf > /dev/null   # three pages in one
for i in 1 2 3 4 5 6; do cp "p001 +2.pdf" "doc$i.pdf"; done
if CONVERTINO_QUEUE_CRASH=staged:4 "$BIN" convert doc?.pdf --to png > /dev/null 2>&1; then fail "it should have died"; fi
code 0 queue resume
is "folders of pages" "$(count '^doc. (PNG)$')" 6
for i in 1 2 3 4 5 6; do is "pages of doc$i" "$(ls "doc$i (PNG)" | wc -l | tr -d ' ')" 3; done
clean

echo "== sources that went or changed since"
fresh 8
if CONVERTINO_QUEUE_CRASH=moving:2 CONVERTINO_QUEUE_SLOTS=1 "$BIN" convert ./*.png --to webp > /dev/null 2>&1; then fail "it should have died"; fi
rm p007.png
"$PY" -c "open('p008.png','ab').write(b'x')"
code 1 queue resume
says "error: p007.png: The file is gone"
says "error: p008.png: The file has changed since the drop"
is "results" "$(count '\.webp$')" 6
code 1 queue retry      # the changed one as it is now; the other is still gone
is "results after the retry" "$(count '\.webp$')" 7
code 0 queue cancel
clean

echo "== results with the same name"
fresh 6
for i in 1 2 3 4 5 6; do "$BIN" convert "p00$i.png" --to jpg > /dev/null; done
code 0 convert ./*.png ./*.jpg --to webp
is "results" "$(count '\.webp$')" 12
is "numbered" "$(count '(2)\.webp$')" 6

echo "== cancel: the ready ones stay, unless told otherwise"
fresh 8
if CONVERTINO_QUEUE_CRASH=moving:5 CONVERTINO_QUEUE_SLOTS=1 "$BIN" convert ./*.png --to webp > /dev/null 2>&1; then fail "it should have died"; fi
code 0 queue cancel
is "results after cancel" "$(count '\.webp$')" 4
clean
if CONVERTINO_QUEUE_CRASH=moving:5 CONVERTINO_QUEUE_SLOTS=1 "$BIN" convert ./*.png --to gif > /dev/null 2>&1; then fail "it should have died"; fi
echo mine > p001.gif        # changed since it was made: not ours to delete
code 0 queue cancel --delete-results
is "results after cancel --delete-results" "$(count '\.gif$')" 1
clean

echo "== pause and resume from another process"
fresh 40 700
CONVERTINO_QUEUE_SLOTS=1 "$BIN" convert ./*.png --to avif > "$W/run.log" 2>&1 &
PID=$!
for i in $(seq 100); do [ "$(count '\.avif$')" -ge 2 ] && break; sleep .1; done
code 0 queue pause
wait $PID || { cat "$W/run.log"; fail "the paused run"; }
n="$(count '\.avif$')"
[ "$n" -lt 40 ] || fail "it wasn't paused"
code 0 queue list
says "/40"
code 0 queue resume
is "results" "$(count '\.avif$')" 40
is "duplicates" "$(count '(2)')" 0
clean

if ! command -v cygpath > /dev/null; then
    echo "== Ctrl+C leaves a list to go on with"
    fresh 40 700
    # a script's background jobs ignore SIGINT; python gives it back
    CONVERTINO_QUEUE_SLOTS=1 "$PY" -c "import signal, subprocess, sys, time, glob
signal.signal(signal.SIGINT, signal.SIG_DFL)
p = subprocess.Popen(sys.argv[1:], stdout=open('$W/run.log', 'w'))
while len(glob.glob('*.avif')) < 2: time.sleep(.05)
p.send_signal(signal.SIGINT)
sys.exit(p.wait())" "$BIN" convert ./*.png --to avif && fail "exit 0 after Ctrl+C" || [ $? = 130 ] || fail "not 130"
    grep -q "Go on with: convertino queue resume" "$W/run.log" || { cat "$W/run.log"; fail "no word of how to go on"; }
    code 0 queue resume
    is "results" "$(count '\.avif$')" 40
    clean
fi

echo "== where results go"
fresh 6
code 0 convert ./*.png --to webp --out Web
is "results in Web" "$(ls Web | grep -c '\.webp$')" 6
is "results beside" "$(count '\.webp$')" 0
clean

echo "== petals that need all files together are never split"
code 0 convert ./*.png --to pdf
is "PDFs" "$(count '\.pdf$')" 1
code 0 run zip ./*.png
is "ZIPs" "$(count '\.zip$')" 1
code 0 run sheet ./*.png
is "contact sheets" "$(count '^Contact sheet')" 1
code 0 run cbz ./*.png
is "comics" "$(count '\.cbz$')" 1
"$BIN" recipe add Bound --steps fithd,to-pdf > /dev/null
code 0 recipe run Bound ./*.png
is "PDFs of a recipe" "$(count 'Bound')" 1

echo "== a recipe whose steps are all per file"
"$BIN" recipe add Small --steps half,to-webp > /dev/null
if CONVERTINO_QUEUE_CRASH=staged:3 "$BIN" recipe run Small ./*.png > /dev/null 2>&1; then fail "it should have died"; fi
code 0 queue resume
is "recipe results" "$(count '(Small)\.webp$')" 6
if CONVERTINO_QUEUE_CRASH=staged:3 "$BIN" recipe run Small ./*.png > /dev/null 2>&1; then fail "it should have died"; fi
"$BIN" recipe remove Small > /dev/null; "$BIN" recipe add Small --steps gray > /dev/null
code 1 queue resume
says "The recipe has changed since"
code 0 queue cancel
clean

echo "== several files handed to one program at a time (Microsoft Office), and one of them bad"
fresh 11
echo nope > p004.png
CONVERTINO_QUEUE_TOGETHER=4 code 1 convert ./*.png --to jpg
says "error: p004.png:"
is "results" "$(count '\.jpg$')" 10
code 0 queue cancel
clean

echo "== a mixed drop: what is that format already is left alone"
fresh 1
for i in 1 2 3 4 5; do echo "{\"a\": $i}" > "j$i.json"; echo "a: $i" > "y$i.yaml"; done
code 0 convert y?.yaml j?.json --to json
is "json files" "$(count '\.json$')" 10
clean

echo "== a list that was tampered with"
mkdir -p "$Q"
echo '{ broken' > "$Q/990101-000000-aaaa.json"
echo '{"Id":"990101-000000-bbbb","Action":"to-webp","Files":[{"Path":"../../etc/passwd"}]}' > "$Q/990101-000000-bbbb.json"
printf '{"Id":"x","Files":[]}' > "$Q/x y.json"
code 0 queue list
says "the queue is empty"
code 2 queue cancel ../x
code 2 queue dance

FF="$(command -v ffmpeg || true)"
if [ -n "$FF" ]; then
    echo "== video on the graphics chip, and what happens when it lets us down"
    fresh 1
    "$FF" -v error -nostdin -y -f lavfi -i testsrc2=s=640x360:r=30:d=2 -c:v mpeg4 -q:v 4 clip.avi
    enc() { "$FF" -hide_banner -nostdin -i "$1" 2>&1 | tr -d '\r' | grep -oE 'Lavc[0-9.]+ [a-z0-9_]+' | head -1 | cut -d' ' -f2 || true; }
    code 0 run 720p clip.avi
    echo "     this machine uses $(enc "clip (720p).mp4")"
    [ -s "$W/appdata/video-encoder.json" ] || fail "the answer wasn't kept"
    rm "clip (720p).mp4"
    # an encoder that ffmpeg may list but can't run: the video is made all the same
    CONVERTINO_HWVIDEO=h264_nvenc code 0 run 720p clip.avi
    [ -s "clip (720p).mp4" ] || fail "no video after the encoder failed"
    rm "clip (720p).mp4"
    CONVERTINO_HWVIDEO=0 code 0 run 720p clip.avi
    is "encoder when it's off" "$(enc "clip (720p).mp4")" libx264
    code 0 run vcompress clip.avi
    is "encoder of Compress" "$(enc "clip (compressed).mp4")" libx264
    code 0 run fit-1 clip.avi
fi
fi

# ---- what a review found; ONLY=<name> runs one of these alone ----

cat > "$W/plant.py" <<'E'
# a list as a crash leaves it: plant.py <queue folder> <id> <petal> <journal lines as JSON> <files...>
import hashlib, json, os, sys
q, name, act, lines, files = sys.argv[1], sys.argv[2], sys.argv[3], json.loads(sys.argv[4]), [os.path.abspath(f) for f in sys.argv[5:]]
os.makedirs(q, exist_ok=True)
ticks = lambda f: os.stat(f).st_mtime_ns // 100 + 621355968000000000
def newest(p): return max([newest(os.path.join(p, n)) for n in os.listdir(p)] or [0]) if os.path.isdir(p) else ticks(p)
def stamp(p):   # as Landing.Print has it, so that only the place can give a path away
    of = lambda f: hashlib.sha256(open(f, 'rb').read()).hexdigest()
    if not os.path.exists(p): return {"Print": "0" * 64, "Time": 0}
    if os.path.isdir(p): return {"Print": "d" + hashlib.sha256(b''.join(('f/%s\0%s\n' % (n, of(os.path.join(p, n)))).encode() for n in sorted(os.listdir(p)))).hexdigest(), "Time": newest(p)}
    return {"Print": of(p), "Time": ticks(p)}
for l in lines:
    for m in (l.get("to") or []) + (l.get("out") or []):
        if not m: continue
        m.update({k: v.replace('/', os.sep) for k, v in m.items() if k in ("Part", "To", "Path")})
        m.update({**stamp(m["Path"] if "Path" in m else m["Part"] if os.path.exists(m["Part"]) else m["To"]), **m})
json.dump({"Id": name, "Action": act, "EnglishVerb": "Convert to WEBP", "Place": "beside", "From": "cli", "Created": "2026-12-25T10:00:00", "Files": [{"Path": f, "Size": os.path.getsize(f), "Time": ticks(f)} for f in files]}, open(os.path.join(q, name + '.json'), 'w'))
open(os.path.join(q, name + '.log'), 'w').write('\n'.join(json.dumps(l) for l in lines) + '\n')
E
native() { if command -v cygpath > /dev/null; then cygpath -m "$1"; else echo "$1"; fi; }
plant() { "$PY" "$W/plant.py" "$(native "$Q")" 261225-100000-abcd "$@"; }
P=.convertino-261225-100000-abcd
rm -rf "$Q"   # the broken lists from above

if part paths; then
    echo "== a journal that names somebody else's files"
    for verb in resume cancel; do
        fresh 6; H="$(native "$W/w")"
        mkdir -p victim sub/deep; echo precious > victim/a; echo precious > sub/deep/a; echo precious > sub/file; echo precious > other.txt; echo precious > "sub/$P-1-0.part"; echo precious > "$P-9-0.part"
        n="$(wc -c < other.txt | tr -d ' ')"
        plant to-webp "[{\"s\":\"moving\",\"i\":0,\"to\":[{\"Part\":\"$H/victim\",\"To\":\"$H/nothing\",\"Size\":0}]},
            {\"s\":\"moving\",\"i\":1,\"to\":[{\"Part\":\"$H/sub/$P-1-0.part\",\"To\":\"$H/nothing\",\"Size\":0}]},
            {\"s\":\"moving\",\"i\":2,\"to\":[{\"Part\":\"$H/$P-2-0.part\",\"To\":\"$H/other.txt\",\"Print\":\"$(printf '%064d' 1)\",\"Size\":$n},{\"Part\":\"$H/$P-2-1.part\",\"To\":\"$H/no\",\"Size\":1}]},
            {\"s\":\"done\",\"i\":3,\"out\":[{\"Path\":\"$H/sub/deep\",\"Size\":9},{\"Path\":\"$H/sub/../sub/file\",\"Size\":9},{\"Path\":\"$H/p005.png\",\"Size\":9}]},
            {\"s\":\"moving\",\"i\":4,\"to\":[null]}, {\"s\":\"done\",\"i\":5,\"out\":[null]}]" p00?.png
        if [ $verb = resume ]; then code 0 queue resume; else code 0 queue cancel --delete-results; fi
        for f in victim/a sub/deep/a sub/file p005.png other.txt "sub/$P-1-0.part" "$P-9-0.part"; do [ -s "$f" ] || fail "queue $verb took $f away"; done
        [ $verb = resume ] || { code 2 queue cancel; }
        rm -f "$P-9-0.part"; clean
    done
    echo "== a journal that takes a source for a result, and one with empty paths"
    for verb in resume cancel; do
        fresh 6; H="$(native "$W/w")"; mkdir box; mv p006.png box; cp p001.png want.png
        plant to-webp "[{\"s\":\"moving\",\"i\":0,\"to\":[{\"Part\":\"$H/$P-0-0.part\",\"To\":\"$H/p001.png\"},{\"Part\":\"$H/$P-0-1.part\",\"To\":\"$H/no\"}]},
            {\"s\":\"moving\",\"i\":1,\"to\":[{\"Part\":\"$H/$P-1-0.part\",\"To\":\"$H/box\"},{\"Part\":\"$H/$P-1-1.part\",\"To\":\"$H/no\"}]},
            {\"s\":\"moving\",\"i\":2,\"to\":[{\"Part\":\"\",\"To\":\"\"}]}, {\"s\":\"done\",\"i\":3,\"out\":[{\"Path\":\"\"},{\"Path\":\"a\\u0000b\"}]},
            {\"s\":\"done\",\"i\":4,\"out\":[{\"Path\":\"$H/box\"}]}]" p00[1-5].png box/p006.png
        if [ $verb = resume ]; then code 0 queue resume; else code 0 queue cancel --delete-results; fi
        cmp p001.png want.png || fail "queue $verb took the source"
        [ -s box/p006.png ] || fail "queue $verb took the folder of a source"
        clean
    done
    echo "== a hidden half that is a link"
    fresh 6; H="$(native "$W/w")"; mkdir victim; echo precious > victim/a
    if command -v cygpath > /dev/null; then cmd //c mklink //J "$P-0-0.part" victim > /dev/null; else ln -s victim "$P-0-0.part"; fi
    plant to-webp "[{\"s\":\"moving\",\"i\":0,\"to\":[{\"Part\":\"$H/$P-0-0.part\",\"To\":\"$H/no\",\"Size\":0}]}]" p00?.png
    code 0 queue resume
    [ -s victim/a ] || fail "followed a link"
    is "results" "$(count '\.webp$')" 6
fi

if part own; then
    echo "== what a person made themselves is not deleted"
    fresh 6
    if CONVERTINO_QUEUE_CRASH=moving:3 CONVERTINO_QUEUE_SLOTS=1 "$BIN" convert ./*.png --to webp > /dev/null 2>&1; then fail "it should have died"; fi
    "$BIN" convert p003.png --to webp > /dev/null
    code 0 queue cancel --delete-results
    is "the hand-made one and no other" "$(ls | grep webp)" p003.webp
    clean
    echo "== a page changed inside a finished folder"
    fresh 6
    "$BIN" convert p001.png p002.png p003.png --to pdf > /dev/null
    for i in 1 2 3 4 5 6; do cp "p001 +2.pdf" "doc$i.pdf"; done
    if CONVERTINO_QUEUE_CRASH=moving:4 CONVERTINO_QUEUE_SLOTS=1 "$BIN" convert doc?.pdf --to png > /dev/null 2>&1; then fail "it should have died"; fi
    page="$(ls -d "doc2 (PNG)"/* | head -1)"
    "$PY" -c "import sys; f = open(sys.argv[1], 'r+b'); f.seek(-3, 2); f.write(b'me!')" "$page"
    code 0 queue cancel --delete-results
    says "doc2 (PNG)"
    is "folders left" "$(ls -d doc*PNG*)" "doc2 (PNG)"
    echo "== a folder made again by hand"
    rm -r doc*PNG*
    if CONVERTINO_QUEUE_CRASH=moving:4 CONVERTINO_QUEUE_SLOTS=1 "$BIN" convert doc?.pdf --to png > /dev/null 2>&1; then fail "it should have died"; fi
    rm -r "doc2 (PNG)"; "$BIN" convert doc2.pdf --to png > /dev/null
    code 0 queue cancel --delete-results
    says "doc2 (PNG)"
    is "folders left" "$(ls -d doc*PNG*)" "doc2 (PNG)"
    echo "== an empty file somebody put under a result's name"
    for way in atomic link reserve; do
        if command -v cygpath > /dev/null && [ $way != atomic ]; then continue; fi
        fresh 6; [ $way = atomic ] || export CONVERTINO_QUEUE_RENAME=$way
        if CONVERTINO_QUEUE_CRASH=staged:3 CONVERTINO_QUEUE_SLOTS=1 "$BIN" convert ./*.png --to webp > /dev/null 2>&1; then fail "it should have died"; fi
        : > p003.webp
        code 0 queue resume
        [ -e p003.webp ] && [ ! -s p003.webp ] && [ -s "p003 (2).webp" ] || fail "the empty file was taken ($way)"
        is "webp files" "$(count '\.webp$')" 7
        clean
    done
    if ! command -v cygpath > /dev/null; then
        echo "== our own empty file, where a name is taken in two steps"
        fresh 6
        if CONVERTINO_QUEUE_CRASH=held:3 CONVERTINO_QUEUE_SLOTS=1 "$BIN" convert ./*.png --to webp > /dev/null 2>&1; then fail "it should have died"; fi
        [ -e p003.webp ] && [ ! -s p003.webp ] || fail "nothing held the name"
        code 0 queue resume
        is "webp files" "$(count '\.webp$')" 6
        [ -s p003.webp ] || fail "p003.webp is empty"
        clean
    fi
    unset CONVERTINO_QUEUE_RENAME
fi

if part rights; then
    echo "== results belong to the folder they land in"
    fresh 6; mkdir in; mv p*.png in
    if command -v cygpath > /dev/null; then
        icacls in //grant "*S-1-5-32-546:(OI)(CI)(R)" > /dev/null
        for f in in/*.png; do icacls "$(cygpath -w "$f")" //inheritance:r //grant "*S-1-1-0:F" > /dev/null; done
        "$BIN" convert in/p001.png in/p002.png --to webp > /dev/null
        "$BIN" convert in/*.png --to jpg > /dev/null
        for f in in/p001.webp in/p006.jpg; do
            icacls "$(cygpath -w "$f")" /save "$(cygpath -w "$W/acl")" > /dev/null 2>&1 || icacls "$(cygpath -w "$f")" //save "$(cygpath -w "$W/acl")" > /dev/null
            tr -d '\0' < "$W/acl" | grep -q ';ID;0x1200a9;;;BG)\|;ID;FR;;;BG)' || { icacls "$(cygpath -w "$f")"; fail "$f didn't take the folder's rights"; }
        done
    else
        g="$(command id -G | tr ' ' '\n' | grep -v "^$(command id -g)\$" | head -1 || true)"
        if [ -n "$g" ]; then
            chgrp "$g" in; [ "$(uname)" = Darwin ] || chmod g+s in
            "$BIN" convert in/p001.png in/p002.png --to webp > /dev/null
            "$BIN" convert in/*.png --to jpg > /dev/null
            for f in in/p001.webp in/p006.jpg; do is "group of $f" "$(ls -ln "$f" | awk '{print $4}')" "$g"; done
        fi
    fi
    echo "ok   rights"
fi

if part hang && ! command -v cygpath > /dev/null; then
    echo "== a document LibreOffice never finishes"
    fresh 1; mkdir "$W/fake" 2> /dev/null || true
    cat > "$W/fake/soffice" <<'E'
#!/bin/sh
for a; do src="$a"; done
while [ $# -gt 0 ]; do [ "$1" = --outdir ] && out="$2"; shift; done
case "$src" in *bad*) sleep 1000;; esac
echo "%PDF-1.4 made" > "$out/$(basename "${src%.*}").pdf"
E
    chmod +x "$W/fake/soffice"
    for i in 1 2 4 5 6; do echo "text $i" > "d$i.odt"; done; echo x > d3bad.odt
    ( export PATH="$W/fake:$PATH" CONVERTINO_OFFICE_SECONDS=3; unset CONVERTINO_NO_OFFICE; code 1 convert ./*.odt --to pdf; says "error: d3bad.odt: "; says "5 of 6 done, 1 failed" )
    is "PDFs" "$(count '\.pdf$')" 5
    code 0 queue cancel; clean
fi

if part crasher; then
    echo "== a file that ends the program every time"
    fresh 8
    export CONVERTINO_QUEUE_CRASH=file:p003.png
    "$BIN" convert ./*.png --to webp > /dev/null 2>&1 && fail "it should have died"
    tries=0
    until "$BIN" queue resume > "$W/out.log" 2>&1; do tries=$((tries + 1)); [ $tries -lt 5 ] || fail "still stuck after $tries starts"; grep -q "p003.png:" "$W/out.log" && break; done
    code 0 queue list
    says "p003.png: Convertino closed twice while working on this file"
    is "the others" "$(count '\.webp$')" 7
    unset CONVERTINO_QUEUE_CRASH
    code 0 queue retry
    is "all of them" "$(count '\.webp$')" 8
    clean
    echo "== pausing or stopping isn't a crash"
    fresh 6
    plant to-webp '[{"s":"start","i":0},{"s":"stopped"},{"s":"start","i":0},{"s":"stopped"}]' p00?.png
    code 0 queue resume
    is "results" "$(count '\.webp$')" 6
fi

if part small; then
    echo "== many small texts at once, cut and gone on with"
    for at in staged:20 half:20 moved:20; do
        fresh 1; for i in $(seq 60); do echo "{\"a\": $i}" > "t$i.json"; echo "{\"b\": $i}" > "t$i.yaml"; done
        if CONVERTINO_QUEUE_CRASH=$at "$BIN" convert ./*.json --to yaml > /dev/null 2>&1; then fail "it should have died"; fi
        code 0 queue resume
        is "results after $at" "$(count ' (2)\.yaml$')" 60
        is "duplicates" "$(count '(3)')" 0
        for i in $(seq 60); do grep -q "a: $i\b" "t$i (2).yaml" && grep -q '"b"' "t$i.yaml" || fail "t$i is wrong"; done
        clean
    done
fi

if part memory; then
    echo "== pictures that take more than their file says"
    fresh 1
    "$PY" - <<'E'
import struct
# 300 x 300, 120 frames, a few KB: LZW codes that only ever say "clear" and one colour would do, a tiny valid stream does as well
def lzw(n):
    bits, out, acc = [], bytearray(), 0
    for i in range(n):
        if i % 2 == 0: bits.append(4)
        bits.append(0)
    bits.append(5); k = 0
    for b in bits:
        acc |= b << k; k += 3
        while k >= 8: out.append(acc & 255); acc >>= 8; k -= 8
    if k: out.append(acc & 255)
    return b''.join(bytes([len(out[i:i+255])]) + bytes(out[i:i+255]) for i in range(0, len(out), 255)) + b'\0'
side, frames = 300, 120
one = b'\x21\xf9\x04\x04\x05\0\0\0' + b'\x2c' + struct.pack('<HHHHB', 0, 0, 20, 20, 0) + b'\x02' + lzw(400)
for i in range(6): open('g%d.gif' % i, 'wb').write(b'GIF89a' + struct.pack('<HHBBB', side, side, 0xf1, 0, 0) + bytes([i * 9, 0, 0, 255, 255, 255, 0, 255, 0, 0, 0, 255]) + one * frames + b';')
E
    rm p001.png; : > "$W/appdata/convertino.log"
    CONVERTINO_QUEUE_ROOM=60 CONVERTINO_QUEUE_SLOTS=6 code 0 convert ./*.gif --to webp
    grep -q "at most 1 at once" "$W/appdata/convertino.log" || { grep "at once" "$W/appdata/convertino.log"; fail "animations ran side by side"; }
    fresh 6 700; "$BIN" convert ./*.png --to avif > /dev/null; rm ./*.png; : > "$W/appdata/convertino.log"
    CONVERTINO_QUEUE_ROOM=10 CONVERTINO_QUEUE_SLOTS=6 code 0 convert ./*.avif --to jpg
    grep -q "at most 1 at once" "$W/appdata/convertino.log" || fail "AVIF counted by its file size"
    CONVERTINO_QUEUE_ROOM=2000 CONVERTINO_QUEUE_SLOTS=6 code 0 convert ./*.avif --to gif
    if grep "at once" "$W/appdata/convertino.log" | tail -1 | grep -q "at most 1 at once"; then fail "nothing runs side by side any more"; fi
    echo "ok   memory"
fi

if part cell; then
    echo "== a spreadsheet cell that unpacks to millions of elements"
    fresh 1
    "$PY" - <<'E'
import zipfile
ns = 'xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"'; t = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
def book(name, inside):
    with zipfile.ZipFile(name, 'w', zipfile.ZIP_DEFLATED) as z:
        z.writestr('[Content_Types].xml', t + '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>')
        z.writestr('_rels/.rels', t + '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>')
        z.writestr('xl/workbook.xml', t + '<workbook %s xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="A" sheetId="1" r:id="rId1"/></sheets></workbook>' % ns)
        z.writestr('xl/_rels/workbook.xml.rels', t + '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>')
        with z.open('xl/worksheets/sheet1.xml', 'w', force_zip64=True) as s:
            s.write((t + '<worksheet %s><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>Good morning, everyone</t>' % ns).encode())
            inside(s)
            s.write(b'</is></c></row></sheetData></worksheet>')
import random
random.seed(4)
def many(s):
    for i in range(400): s.write(b''.join(b'<r a="%d"/>' % random.randrange(10 ** 6) for _ in range(5000)))
def long(s):
    s.write(b'<t>')
    for i in range(60): s.write(bytes(random.choice(b'abcdefgh') for _ in range(20000)) * 50)
    s.write(b'</t>')
book('many.xlsx', many); book('long.xlsx', long)
E
    for f in many long; do
        got=0; CONVERTINO_GOOGLE_URL=http://127.0.0.1:9 CONVERTINO_GOOGLE_KEY=x "$BIN" translate $f.xlsx --to ru --engine google --agree > "$W/out.log" 2>&1 || got=$?
        [ $got != 0 ] || fail "$f went through"
        says "unpacks to more than it should"
    done
fi

if part race; then
    echo "== four at once on the same pictures"
    ways="atomic"; command -v cygpath > /dev/null || ways="atomic link reserve"   # the last two: file systems without the atomic rename
    for way in $ways; do
    [ $way = atomic ] || { export CONVERTINO_QUEUE_RENAME=$way; echo "     by $way"; }
    fresh 30
    mkdir same; for i in 1 2 3 4; do mkdir "s$i"; cp p*.png "s$i"; done
    for i in 1 2 3 4; do (cd "s$i"; "$BIN" convert ./*.png --to webp --out "$(native "$W/w/same")" > "$W/race$i.log" 2>&1 || true) & done; wait
    is "results of all four" "$(ls same | grep -c '\.webp$')" 120
    for i in 1 2 3 4; do is "results it says it made" "$(grep -c 'webp' "$W/race$i.log")" 30; done
    is "different names" "$(cat "$W"/race?.log | tr -d '\r' | grep webp | sort -u | wc -l | tr -d ' ')" 120
    [ -z "$(ls -A same | grep '^\.conv' || true)" ] || fail "halves left"
    done; unset CONVERTINO_QUEUE_RENAME
fi

if part away; then
    echo "== the results' drive is away when the list goes on"
    fresh 6; mkdir drive
    if CONVERTINO_QUEUE_CRASH=staged:3 CONVERTINO_QUEUE_SLOTS=1 "$BIN" convert ./*.png --to webp --out "$(native "$W/w/drive")" > /dev/null 2>&1; then fail "it should have died"; fi
    ls -A drive | grep -q '^\.convertino' || fail "nothing hidden to look for"
    mv drive away
    code 0 queue resume
    is "results made now" "$(ls drive | grep -c webp)" 4
    rm -r drive; mv away drive
    code 0 queue list
    [ -z "$(ls -A drive | grep '^\.convertino' || true)" ] || fail "the hidden half stays for good"
    is "what was there" "$(ls drive | grep -c webp)" 2
    is "notes of it" "$(ls "$Q" | grep -c halves || true)" 0
fi

if part stall && [ -n "$(command -v ffmpeg || true)" ] && ! command -v cygpath > /dev/null; then
    echo "== an encoder that hangs at the very end, with and without ffprobe"
    fresh 1; mkdir -p "$W/ff"
    real="$(command -v ffmpeg)"
    "$real" -v error -nostdin -y -f lavfi -i testsrc2=s=320x180:r=30:d=2 -c:v mpeg4 clip.avi
    cat > "$W/ff/ffmpeg" <<E
#!/bin/sh
case "\$*" in *h264_nvenc*) echo out_time_us=1990000; sleep 1000;; esac
exec "$real" "\$@"
E
    printf '#!/bin/sh\n%s\n' "[ -e '$W/noprobe' ] && exit 1; exec $(command -v ffprobe) \"\$@\"" > "$W/ff/ffprobe"
    chmod +x "$W/ff/ffmpeg" "$W/ff/ffprobe"
    for probe in yes no; do
        [ $probe = yes ] || : > "$W/noprobe"
        got=0; "$PY" -c "import subprocess, sys
try: sys.exit(subprocess.run(sys.argv[1:], timeout=60).returncode)
except subprocess.TimeoutExpired: sys.exit(99)" env PATH="$W/ff:$PATH" CONVERTINO_HWVIDEO=h264_nvenc CONVERTINO_HWVIDEO_PATIENCE=3 "$BIN" run 720p clip.avi > "$W/out.log" 2>&1 || got=$?
        [ $got = 0 ] || { pkill -f "$W/ff/ffmpeg" || true; cat "$W/out.log"; fail "the stalled encoder was waited for (exit $got, ffprobe: $probe)"; }
        [ -s "clip (720p).mp4" ] || fail "no video"
        rm "clip (720p).mp4"
        echo "ok   given up, ffprobe: $probe"
    done
fi

if part private && ! command -v cygpath > /dev/null; then
    echo "== the list and the work folder are nobody else's business"
    fresh 8; rm -rf "$Q"
    if CONVERTINO_QUEUE_CRASH=staged:3 "$BIN" convert ./*.png --to webp > /dev/null 2>&1; then fail "it should have died"; fi
    open="$(find "$Q" "$TMPDIR"/convertino*/batches -perm -g=r -o -perm -o=r -o -perm -g=x -o -perm -o=x 2> /dev/null | grep -v '/work/.*/\|/batches/.*/' || true)"
    [ -z "$open" ] || { ls -laR "$Q" | head -30; fail "others can read $open"; }
    code 0 queue resume
    is "a result's rights are the usual ones" "$(ls -l p001.webp | cut -c1-10)" "$(: > usual; ls -l usual | cut -c1-10)"
fi

echo "queue smoke: all good"
