# usage: shift.ps1 <subtitles> <result> later|earlier <milliseconds>
# Bytes, not letters: only the times are touched, so the text keeps whatever encoding it has.
param([string]$In, [string]$Out, [string]$Way, [long]$By)
$ErrorActionPreference = 'Stop'
trap { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
$bytes = [Text.Encoding]::GetEncoding(28591)
$text = $bytes.GetString([IO.File]::ReadAllBytes($In)) # ReadAllText would look for a mark at the start and switch
if ($text.StartsWith("$([char]255)$([char]254)") -or $text.StartsWith("$([char]254)$([char]255)")) { throw "It's in UTF-16: save it as UTF-8 first" }
if ($Way -ne 'later') { $By = -$By }
$script:found = 0
# "01:02:03,450" moved; hours stay left out where they were
function Get-Moved([string]$t) {
    $mark = if ($t.Contains(',')) { ',' } else { '.' }
    $p = $t -split '[:,.]'
    $n = $p.Length
    $ms = [long]$p[$n - 1].PadRight(3, '0') + 1000 * [long]$p[$n - 2] + 60000 * [long]$p[$n - 3] + $By
    if ($n -gt 3) { $ms += 3600000 * [long]$p[0] }
    if ($ms -lt 0) { $ms = 0 }
    $h = [Math]::Floor($ms / 3600000)
    $hours = if ($n -gt 3 -or $h -gt 0) { '{0:00}:' -f $h } else { '' }
    '{0}{1:00}:{2:00}{3}{4:000}' -f $hours, ([Math]::Floor($ms / 60000) % 60), ([Math]::Floor($ms / 1000) % 60), $mark, ($ms % 1000)
}
$time = '((?:[0-9]+:)?[0-9]+:[0-9]+[,.][0-9]+)'
$line = [regex]::new("(?m)^[ \t]*$time[ \t]*-->[ \t]*$time")
$text = $line.Replace($text, [Text.RegularExpressions.MatchEvaluator] {
    param($m)
    $script:found++
    "$(Get-Moved $m.Groups[1].Value) --> $(Get-Moved $m.Groups[2].Value)"
})
if ($script:found -eq 0) { throw 'No subtitle times in it' }
[IO.File]::WriteAllText($Out, $text, $bytes)
