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
    [ -z "$(ls "$Q/work" "$TMPDIR/convertino/batches" 2> /dev/null | grep -E '^[0-9]{6}-' || true)" ] || fail "a work folder was left"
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

echo "queue smoke: all good"
