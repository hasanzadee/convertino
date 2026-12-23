#!/bin/sh
# usage: count.sh <text file> <report to write>
set -eu
in=$1 out=$2
{
  printf 'Lines:      %s\n' "$(wc -l < "$in" | tr -d ' ')"
  printf 'Words:      %s\n' "$(wc -w < "$in" | tr -d ' ')"
  printf 'Characters: %s\n' "$(wc -m < "$in" | tr -d ' ')"
  printf '\nMost used words\n'
  # one word per line, small letters, the ten most frequent
  tr -s '[:space:][:punct:]' '\n' < "$in" | tr '[:upper:]' '[:lower:]' | sed '/^$/d' | sort | uniq -c | sort -k1,1nr -k2 | head -n 10
} > "$out"
