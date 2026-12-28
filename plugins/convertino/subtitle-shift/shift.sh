#!/bin/sh
# usage: shift.sh <subtitles> <result> later|earlier <milliseconds>
# Bytes, not letters: only the times are touched, so the text keeps whatever encoding it has.
set -eu
LC_ALL=C; export LC_ALL
case "$(head -c 2 "$1" | od -An -tx1 | tr -d ' \n')" in
    fffe|feff) echo "It's in UTF-16: save it as UTF-8 first" >&2; exit 1 ;;
esac
by="$4"; [ "$3" = later ] || by="-$4"
awk -v by="$by" '
# "01:02:03,450" moved; hours stay left out where they were
function moved(t,    p, n, mark, ms, h) {
    mark = index(t, ",") ? "," : "."
    n = split(t, p, /[:,.]/)
    while (length(p[n]) < 3) p[n] = p[n] "0"
    ms = p[n] + 1000 * p[n - 1] + 60000 * p[n - 2] + by
    if (n > 3) ms += 3600000 * p[1]
    if (ms < 0) ms = 0
    h = int(ms / 3600000)
    return (n > 3 || h > 0 ? sprintf("%02d:", h) : "") sprintf("%02d:%02d%s%03d", int(ms / 60000) % 60, int(ms / 1000) % 60, mark, ms % 1000)
}
/^[ \t]*([0-9]+:)?[0-9]+:[0-9]+[,.][0-9]+[ \t]*-->[ \t]*([0-9]+:)?[0-9]+:[0-9]+[,.][0-9]+/ {
    at = index($0, "-->"); a = substr($0, 1, at - 1); b = substr($0, at + 3)
    gsub(/[ \t]/, "", a)
    match(b, /[0-9:]+[,.][0-9]+/)
    print moved(a) " --> " moved(substr(b, RSTART, RLENGTH)) substr(b, RSTART + RLENGTH)
    found++; next
}
# karaoke: <00:01.500> inside a line says when the next word comes
{
    done = ""
    while (match($0, /<([0-9]+:)?[0-9]+:[0-9]+\.[0-9]+>/)) {
        done = done substr($0, 1, RSTART) moved(substr($0, RSTART + 1, RLENGTH - 2)) ">"
        $0 = substr($0, RSTART + RLENGTH)
    }
    print done $0
}
END { if (!found) { print "No subtitle times in it" > "/dev/stderr"; exit 1 } }
' "$1" > "$2"
