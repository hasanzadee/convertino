#!/usr/bin/env bash
# Recipes, custom commands and "Save results" through the CLI (Linux and macOS CI):  tools/recipes-smoke.sh path/to/convertino
# Saves recipes (and refuses broken ones), runs them, runs commands with hostile file names, checks that only final
# results land and the work folders go. Works in a temporary folder with its own settings and recipes.json
# (CONVERTINO_APPDATA), so the real ones are never touched.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
C="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
W="$(cd "$(mktemp -d)" && pwd -P)"   # the real path (macOS: /private/var/…), as the app reports it
export CONVERTINO_APPDATA="$W/appdata"
TMP="${TMPDIR:-/tmp}"
cd "$W"
cp "$ROOT/packaging/linux/icons/convertino-256.png" photo.png
fail() { echo "FAIL: $*"; exit 1; }
no_work_left() { test -z "$(ls -d "$TMP"/convertino*/recipe-* 2>/dev/null)" || fail "a recipe work folder was left in $TMP/convertino"; }

# commands only ever come from recipes.json, written by hand (comments allowed)
mkdir -p "$CONVERTINO_APPDATA"
cat > "$CONVERTINO_APPDATA/recipes.json" <<'JSON'
{
  // your own programs as petals
  "commands": [
    { "name": "Copy", "for": ["png", "webp"], "program": "cp", "args": ["{in}", "{out}"], "output": "{name} (copy).{ext}" },
    { "name": "Fails", "program": "sh", "args": ["-c", "echo boom >&2; exit 3"] },
    { "name": "Slow", "program": "sleep", "args": ["30"], "timeout": 1 },
    { "name": "Missing", "program": "convertino-no-such-program", "args": ["{in}"] },
    { "name": "Echo", "program": "echo", "args": ["echoed", "{in}"] },
    // results have to be new: these three are refused before anything runs
    { "name": "InPlace", "for": ["txt"], "program": "cp", "args": ["{in}", "{dir}/x.bak"], "output": "{name}.{ext}" },
    { "name": "WholeDir", "for": ["txt"], "program": "true", "args": [], "output": "{dir}" },
    { "name": "Existing", "for": ["txt"], "program": "touch", "args": ["{dir}/keep.me"], "output": "keep.me" },
  ],
}
JSON

echo "== a recipe is checked when it's saved"
"$C" recipe add Web-ready --steps fithd,to-webp,meta | tee add.log
grep -q "for images" add.log
if "$C" recipe add Broken --steps path,to-webp; then fail "a clipboard step in the middle was saved"; fi
if "$C" recipe add Broken --steps to-pdf,square; then fail "Square after PDF was saved"; fi
if "$C" recipe add Broken --steps fithd,crop; then fail "an editor was saved as a step"; fi
if "$C" recipe add Broken --steps no-such-petal; then fail "an unknown petal was saved"; fi
if "$C" recipe add Broken --steps to-jpg,square --for pdf; then fail "a step after PDF pages (a picture or a folder) was saved"; fi
"$C" recipe list | tee list.log
grep -q "Full HD → WEBP → Clean" list.log
grep -q "convertino-no-such-program not found" list.log
"$C" actions photo.png | tee actions.log
grep -q "recipes: recipe-web-ready" actions.log
grep -q "cmd-copy" actions.log

echo "== only the final result lands, and the work folder goes"
"$C" recipe run Web-ready photo.png
test -s "photo (Web-ready).webp"
test "$(ls | grep -c '\.webp$')" -eq 1 || fail "intermediate files next to the original"
no_work_left
"$C" run recipe-web-ready photo.png
test -s "photo (Web-ready) (2).webp"

echo "== a recipe's own results folder"
"$C" recipe add "Insta square" --steps square,to-jpg --out Squares
"$C" recipe run "Insta square" photo.png
test -s "Squares/photo (Insta square).jpg"

echo "== custom commands: arguments go over one by one, never through a shell"
cp photo.png 'x;touch pwned.png'
cp photo.png '$(touch pwned2).png'
cp photo.png ./-rf.png
"$C" run cmd-copy 'x;touch pwned.png' '$(touch pwned2).png' ./-rf.png
test -s 'x;touch pwned (copy).png'
test -s '$(touch pwned2) (copy).png'
test -s ./'-rf (copy).png'
test ! -e pwned && test ! -e pwned.png && test ! -e pwned2 || fail "a file name ran as a command"
if out=$("$C" run cmd-fails photo.png); then fail "a failing command passed"; fi
echo "$out"; echo "$out" | grep -q "boom"
if out=$("$C" run cmd-missing photo.png); then fail "a missing program passed"; fi
echo "$out"; echo "$out" | grep -q "not found"
start=$(date +%s)
if out=$("$C" run cmd-slow photo.png); then fail "the timeout didn't stop it"; fi
echo "$out"; echo "$out" | grep -q "took too long"
test $(( $(date +%s) - start )) -lt 20

echo "== a command's result is always new: never the file, its folder or something already there"
printf 'x' > note.txt
printf 'mine' > keep.me
if out=$("$C" run cmd-inplace note.txt); then fail "a command writing over its own file ran"; fi
echo "$out"; echo "$out" | grep -q "is the file itself"
if out=$("$C" run cmd-wholedir note.txt); then fail "a command whose result is the folder ran"; fi
echo "$out"; echo "$out" | grep -q "folder the file is in"
if out=$("$C" run cmd-existing note.txt); then fail "a command writing over an existing file ran"; fi
echo "$out"; echo "$out" | grep -q "already there"
test "$(cat note.txt)" = x && test "$(cat keep.me)" = mine && test ! -e x.bak || fail "a refused command touched files"

echo "== a command as a step, and a step that fails"
"$C" recipe add Copy-webp --steps cmd-copy,to-webp
"$C" recipe run Copy-webp photo.png
test -s "photo (Copy-webp).webp"
"$C" recipe add Boom --steps to-webp,cmd-fails
if out=$("$C" recipe run Boom photo.png); then fail "a recipe with a failing step passed"; fi
echo "$out"; echo "$out" | grep -q "stopped at step 2"
test ! -e "photo (Boom).webp"
no_work_left

# the log has the path as the system writes it: C:\… on Windows, where $W is /tmp/…
echoed() { local p="$1"; if command -v cygpath > /dev/null; then p="$(cygpath -m "$p")"; fi; tr '\\' / < "$CONVERTINO_APPDATA/convertino.log" > echoed.log; grep -qF "echoed $p" echoed.log; }
echo "== a last step that makes no file gets the real files; nothing changed, nothing made"
"$C" recipe add Webp-echo --steps to-webp,cmd-echo
"$C" recipe run Webp-echo photo.png
test -s "photo (Webp-echo).webp"
echoed "$W/photo (Webp-echo).webp" || fail "the last step didn't get the final file"
"$C" recipe add Echo-only --steps cmd-echo --for png
"$C" recipe run Echo-only photo.png
echoed "$W/photo.png" || fail "a recipe that changes nothing didn't hand on the original"
test ! -e "photo (Echo-only).png"
"$C" recipe add Webp --steps to-webp
cp "photo (Web-ready).webp" again.webp
"$C" recipe run Webp again.webp | tee same.log
grep -q "nothing to change" same.log
test ! -e "again (Webp).webp"
no_work_left

echo "== Save results: the panel's setting is for drops; on the command line --out says where"
echo '{ "SaveTo": "subfolder", "SaveSubfolder": "Results" }' > "$CONVERTINO_APPDATA/settings.json"
"$C" convert photo.png --to avif
test -s photo.avif && test ! -e Results
"$C" convert photo.png --to gif --out Results
test -s Results/photo.gif
mkdir -p "$W/fixed"
"$C" recipe run Web-ready photo.png --out "$W/fixed"
test -s "$W/fixed/photo (Web-ready).webp"
cp photo.png "$W/fixed/pic.png"
"$C" convert "$W/fixed/pic.png" --to webp --out "$W/fixed"
test -s "$W/fixed/pic.webp" && test ! -e "$W/fixed/pic (2).webp" || fail "a result already in the folder was renamed"
if "$C" convert photo.png --to webp --out ../up; then fail "--out took a relative path"; fi
rm "$CONVERTINO_APPDATA/settings.json"

echo "== an unreadable recipes.json is kept, not overwritten"
echo '{ "recipes": [ broken' > "$CONVERTINO_APPDATA/recipes.json"
"$C" recipe list | grep -q "can't be read"
"$C" recipe add Again --steps to-webp
ls "$CONVERTINO_APPDATA" | grep -q 'recipes.json.bad-'
"$C" recipe remove Again
if "$C" recipe remove Again; then fail "removed a recipe twice"; fi

echo "recipes smoke: all good"
