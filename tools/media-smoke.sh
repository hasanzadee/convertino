#!/usr/bin/env bash
# Size targets, trimming, joining, vertical video, burned subtitles and noise, end to end, on generated samples.
#   tools/media-smoke.sh <path to the convertino executable>
# Needs ffmpeg with ffprobe, and python3. Downloads nothing: the AI petals are only tried when their models are
# already in this CONVERTINO_APPDATA (and speech also needs SPEECH=<a recording>).
set -euo pipefail
export CONVERTINO_LANG=en
BIN="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
SPEECH="${SPEECH:+$(cd "$(dirname "$SPEECH")" && pwd)/$(basename "$SPEECH")}"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT
cd "$W"
if [ -z "${CONVERTINO_APPDATA:-}" ]; then CONVERTINO_APPDATA="$W/appdata"; mkdir -p "$CONVERTINO_APPDATA"; if command -v cygpath > /dev/null; then CONVERTINO_APPDATA="$(cygpath -w "$CONVERTINO_APPDATA")"; fi; export CONVERTINO_APPDATA; fi # never the real settings
PY="$(command -v python3 || command -v python)"
fail() { echo "FAIL: $*"; exit 1; }
run() { local id="$1"; shift; "$BIN" run "$id" "$@" || fail "$id $*"; }
probe() { ffprobe -v error -select_streams "$2" -show_entries "$3" -of csv=p=0 "$1" | tr -d '\r' | head -1; }
dur() { ffprobe -v error -show_entries format=duration -of csv=p=0 "$1" | tr -d '\r'; }
size() { wc -c < "$1" | tr -d ' '; }
near() { "$PY" -c "import sys; a, b, t = map(float, sys.argv[1:]); sys.exit(abs(a - b) > t)" "$1" "$2" "$3" || fail "$4: $1, expected $2 (within $3)"; echo "ok   $4: $1"; }
under() { [ -s "$1" ] || fail "no $1"; [ "$(size "$1")" -le "$2" ] || fail "$1 is $(size "$1") bytes, over $2"; echo "ok   $1: $(size "$1") <= $2"; }
is() { [ "$1" = "$2" ] || fail "$3: $1, expected $2"; echo "ok   $3: $1"; }
ff() { ffmpeg -v error -nostdin -y "$@"; }
# the colour (R G B) of one pixel of a frame
pixel() { ff -ss "$2" -i "$1" -frames:v 1 -vf "crop=2:2:$3:$4,scale=1:1" -f rawvideo -pix_fmt rgb24 px.bin; "$PY" -c "print(*open('px.bin','rb').read()[:3])"; }

# red, then green, then blue, two seconds each, a tone per colour; key frames once a second
seg() { echo "color=$1:s=$2:r=$3:d=2"; }
ff -f lavfi -i "$(seg red 640x360 25)" -f lavfi -i "$(seg green 640x360 25)" -f lavfi -i "$(seg blue 640x360 25)" -f lavfi -i "sine=440:d=6:r=44100" \
  -filter_complex "[0][1][2]concat=n=3[v]" -map "[v]" -map 3:a -c:v libx264 -g 25 -pix_fmt yuv420p -c:a aac -ac 2 rgb.mp4
ff -f lavfi -i "testsrc2=s=1280x720:r=30:d=20,noise=alls=40:allf=t" -f lavfi -i "sine=300:d=20" -c:v libx264 -preset ultrafast -crf 18 -pix_fmt yuv420p -c:a aac big.mp4

echo "== fit into a size"
run fit-3 big.mp4;  under "big (3 MB).mp4" 3000000
run fit-0.4 big.mp4; under "big (0.4 MB).mp4" 400000
near "$(dur 'big (0.4 MB).mp4')" 20 0.2 "still 20 s"
run fit-100 rgb.mp4 | tee fits.txt; grep -q "Already" fits.txt || fail "a file that fits was touched"
[ "$(ls | grep -c 'rgb (')" = 0 ] || fail "a file that fits was encoded"
if "$BIN" run fit-0.05 big.mp4 > no.txt 2>&1; then under "big (0.05 MB).mp4" 50000; else echo "ok   too small: $(tail -1 no.txt)"; [ ! -e "big (0.05 MB).mp4" ] || fail "a leftover"; fi
ff -f lavfi -i "testsrc2=s=2400x1600,noise=alls=60" -frames:v 1 photo.png
run fit-1 photo.png;   ls photo*; under "$(ls photo\ * | head -1)" 1000000
run fit-0.1 photo.png; under "$(ls photo*0.1* | head -1)" 100000
ff -i photo.png -q:v 2 p.jpg
run to-pdf p.jpg; [ -s p.pdf ] || fail "no PDF"
run fit-0.5 p.pdf; under "p (0.5 MB).pdf" 500000
CONVERTINO_NO_GS=1 run fit-0.45 p.pdf; under "p (0.45 MB).pdf" 450000

echo "== trim"
"$BIN" media trim rgb.mp4 --from 1.5 --to 0:03.5 || fail trim
near "$(dur 'rgb (trimmed).mp4')" 2 0.08 "exact"
is "$(pixel 'rgb (trimmed).mp4' 0.2 300 180 | awk '{print ($1>200 && $2<60)}')" 1 "starts red"
"$BIN" media trim rgb.mp4 --from 2 --to 4 --remove || fail "trim --remove"
near "$(dur 'rgb (trimmed) (2).mp4')" 4 0.1 "middle cut out"
is "$(pixel 'rgb (trimmed) (2).mp4' 2.5 300 180 | awk '{print ($3>200 && $2<60)}')" 1 "blue follows red"
"$BIN" media trim rgb.mp4 --from 1.6 --to 3.4 --remove --fast || fail "trim --remove --fast"
near "$(dur 'rgb (trimmed) (3).mp4')" 3.6 0.3 "fast: goes on at the key frame at 4 s"   # copied packets: a seam of a few frames
is "$(pixel 'rgb (trimmed) (3).mp4' 1.9 300 180 | awk '{print ($3>200 && $2<60)}')" 1 "fast: nothing green is left"
"$BIN" media trim rgb.mp4 --from 2 --to 4 --fast || fail "trim --fast"
near "$(dur 'rgb (trimmed) (4).mp4')" 2 0.3 "fast"
if "$BIN" media trim rgb.mp4 --from 4 --to 2 > /dev/null 2>&1; then fail "a backwards cut went through"; fi

echo "== join"
cp rgb.mp4 "it's a copy.mp4"
"$BIN" media join rgb.mp4 "it's a copy.mp4" || fail join
near "$(dur 'rgb (joined).mp4')" 12 0.15 "alike"
is "$(probe 'rgb (joined).mp4' v:0 stream=width,height)" 640,360 "alike: size"
ff -f lavfi -i "color=yellow:s=360x640:r=50:d=2" -c:v libx264 -pix_fmt yuv420p tall.mkv   # no sound at all
"$BIN" media join tall.mkv rgb.mp4 || fail "join, mixed"
near "$(dur 'tall (joined).mp4')" 8 0.15 "mixed"
near "$(ffprobe -v error -select_streams a:0 -show_entries stream=duration -of csv=p=0 'tall (joined).mp4' | tr -d '\r')" 8 0.15 "mixed: sound"
is "$(pixel 'tall (joined).mp4' 7 180 320 | awk '{print ($3>200 && $2<60)}')" 1 "mixed: ends blue"

echo "== vertical"
run reels rgb.mp4;     is "$(probe 'rgb (9x16).mp4' v:0 stream=width,height)" 1080,1920 "cropped"
run reelsblur rgb.mp4; is "$(probe 'rgb (9x16) (2).mp4' v:0 stream=width,height)" 1080,1920 "blurred"
near "$(dur 'rgb (9x16) (2).mp4')" 6 0.1 "all of it"

echo "== subtitles into the picture"
D="Kinolar [1], it's; 100%"; mkdir "$D"; cp rgb.mp4 "$D/Film, bölüm 1.mp4"
printf '1\n00:00:00,500 --> 00:00:03,000\nПривет, мир!\nSalam dünya, əla şəkil ığöüç\n' > "$D/Film, bölüm 1.srt"
if ! ffmpeg -hide_banner -filters 2>/dev/null | grep -q " ass "; then echo "this ffmpeg has no libass, skipped"; else
run burnsubs "$D/Film, bölüm 1.mp4"
O="$D/Film, bölüm 1 (subtitled).mp4"
white() { ff -ss "$2" -i "$1" -frames:v 1 -vf "crop=iw:ih/3:0:ih*2/3,format=gray" -f rawvideo fr.bin; "$PY" -c "d = open('fr.bin','rb').read(); print(sum(b > 225 for b in d))"; }
[ "$(white "$O" 1)" -gt 500 ] || fail "no letters in the picture"; is "$(white "$O" 5)" 0 "none after the cue"
cp "$D/Film, bölüm 1.srt" other.srt
run burnsubs rgb.mp4 other.srt; [ "$(white 'rgb (subtitled).mp4' 1)" -gt 500 ] || fail "dropped together: no letters"
fi

echo "== noise"
"$PY" - <<'P'
import wave, struct, math, random
random.seed(1); r = 48000
def save(n, f):
    w = wave.open(n, 'wb'); w.setnchannels(1); w.setsampwidth(2); w.setframerate(r)
    w.writeframes(b''.join(struct.pack('<h', int(max(-1, min(1, f(i / r))) * 32767)) for i in range(r * 6))); w.close()
save('noisy.wav', lambda t: (0.3 * math.sin(2 * math.pi * 220 * t) if int(t) % 2 else 0) + random.gauss(0, 0.02))
P
run denoise noisy.wav; is "$(probe 'noisy (denoised).wav' a:0 stream=codec_name)" pcm_s16le "still WAV"
"$PY" - <<'P' || fail "not quieter"
import wave, struct, math
def rms(n, a, b):
    w = wave.open(n); r = w.getframerate(); d = struct.unpack('<%dh' % (w.getnframes() * w.getnchannels()), w.readframes(w.getnframes()))
    d = d[int(a * r) * w.getnchannels():int(b * r) * w.getnchannels()]; return math.sqrt(sum(x * x for x in d) / len(d))
a, b = rms('noisy.wav', 4.3, 4.8), rms('noisy (denoised).wav', 4.3, 4.8)
print('ok   pause: %.0f -> %.0f, tone: %.0f -> %.0f' % (a, b, rms('noisy.wav', 3.2, 3.8), rms('noisy (denoised).wav', 3.2, 3.8)))
raise SystemExit(not (b < a * 0.5 and rms('noisy (denoised).wav', 3.2, 3.8) > 3000))
P
run denoise rgb.mp4; is "$(probe 'rgb (denoised).mp4' v:0 stream=codec_name)" h264 "a video keeps its picture"


echo "== sound stays in step with the picture"
# a white flash and a beep every second
ff -f lavfi -i "color=black:s=320x240:r=30:d=12,drawbox=c=white:t=fill:enable='lt(mod(t,1),0.1)'" -f lavfi -i "aevalsrc='if(lt(mod(t,1),0.1),0.9*sin(2*PI*1000*t),0)':s=44100:d=12" -c:v libx264 -g 30 -pix_fmt yuv420p -c:a aac clap.mp4
step() { "$PY" - "$1" "$2" <<'P' || fail "$3"
import subprocess, sys
def out(*a): return subprocess.run(['ffmpeg', '-v', 'error', '-nostdin', '-i', sys.argv[1], *a, '-'], capture_output=True).stdout
v = out('-map', '0:v:0', '-vf', 'fps=100,scale=1:1,format=gray', '-f', 'rawvideo'); flash = [i / 100 for i in range(1, len(v)) if v[i] > 120 >= v[i - 1]]
a = out('-map', '0:a:0', '-af', 'aresample=async=1:first_pts=0', '-ac', '1', '-ar', '8000', '-f', 'u8'); w = [max(abs(x - 128) for x in a[i:i + 80]) for i in range(0, len(a) - 80, 80)]
beep = [i / 100 for i in range(1, len(w)) if w[i] > 40 >= w[i - 1]]
last = flash[-1]; off = min(abs(b - last) for b in beep)
print('ok   last flash at %.2f s, its beep %.0f ms away' % (last, off * 1000)); raise SystemExit(len(flash) < int(sys.argv[2]) or off > 0.045)
P
}
"$BIN" media trim clap.mp4 --from 3.3 --to 6.2 --remove --fast > /dev/null || fail "fast cut"; step "clap (trimmed).mp4" 6 "a fast cut pulls the sound away"
ff -i clap.mp4 -itsoffset 1.5 -i clap.mp4 -map 0:v -map 1:a -c copy -t 10 late.mp4
ff -i late.mp4 -vn -af "aresample=async=1:first_pts=0" late.wav; run denoise late.mp4; ff -i "late (denoised).mp4" -vn -af "aresample=async=1:first_pts=0" done.wav
near "$(ffmpeg -nostdin -i done.wav -af silencedetect=n=-20dB:d=0.3 -f null - 2>&1 | sed -n 's/.*silence_end: \([0-9.]*\).*/\1/p' | head -1)" "$(ffmpeg -nostdin -i late.wav -af silencedetect=n=-20dB:d=0.3 -f null - 2>&1 | sed -n 's/.*silence_end: \([0-9.]*\).*/\1/p' | head -1)" 0.05 "a track that starts late still does after denoising"

have() { "$BIN" model list 2>/dev/null | grep -E "^ *$1 " | grep -qi "installed"; }
if have voice; then echo "== clean voice"; run cleanvoice noisy.wav; near "$(dur 'noisy (clean voice).wav')" 6 0.03 "same length"; fi
if have vocals; then echo "== vocals"; run vocals rgb.mp4; near "$(dur 'rgb (vocals).flac')" 6 0.05 "vocals"; near "$(dur 'rgb (music).flac')" 6 0.05 "music"; fi
if [ -n "$SPEECH" ]; then
  echo "== speech"; cp "$SPEECH" "said.${SPEECH##*.}"
  "$BIN" media speech "said.${SPEECH##*.}" --to txt,srt,vtt || fail speech
  cat said.txt; grep -q -- "-->" said.srt || fail "no cues"; grep -q WEBVTT said.vtt || fail "no VTT"
fi
echo "media: all good"
