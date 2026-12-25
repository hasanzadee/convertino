# usage: check.ps1 <table> <result> report|unique
param([string]$In, [string]$Out, [string]$How)
$ErrorActionPreference = 'Stop'
trap { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
$inv = [Globalization.CultureInfo]::InvariantCulture

# the text and the encoding to write it back in; what isn't UTF-8 keeps its bytes
if ((New-Object IO.FileInfo $In).Length -gt 100MB) { throw 'The table is over 100 MB: too big for this' }
$raw = [IO.File]::ReadAllBytes($In)
$skip = 0
if ($raw.Length -ge 2 -and (($raw[0] -eq 255 -and $raw[1] -eq 254) -or ($raw[0] -eq 254 -and $raw[1] -eq 255))) { $encoding = New-Object Text.UnicodeEncoding(($raw[0] -eq 254), $true); $skip = 2 }
else {
    $mark = $raw.Length -ge 3 -and $raw[0] -eq 0xEF -and $raw[1] -eq 0xBB -and $raw[2] -eq 0xBF
    if ($mark) { $skip = 3 }
    $encoding = New-Object Text.UTF8Encoding($mark, $true)
}
try { $text = $encoding.GetString($raw, $skip, $raw.Length - $skip) }
catch { $encoding = [Text.Encoding]::GetEncoding(28591); $text = $encoding.GetString($raw) }

# rows as written, and the blank lines and line ends after each; a line break inside quotes doesn't end a row
$rows = New-Object Collections.Generic.List[string]
$after = New-Object Collections.Generic.List[string]
$starts = New-Object Collections.Generic.List[int]
$breaks = [char[]]"`r`n"
$open = $false; $at = 0; $start = 0; $from = 0; $pos = 0; $lead = ''; $size = $text.Length
while ($pos -lt $size) {
    $at++
    if (-not $open) { $start = $at; $from = $pos }
    $to = $text.IndexOfAny($breaks, $pos)
    if ($to -lt 0) { $to = $size }
    $next = [Math]::Min($size, $to + 1)
    if ($next -lt $size -and $text[$to] -eq [char]13 -and $text[$next] -eq [char]10) { $next++ }
    $quotes = 0
    for ($q = $text.IndexOf([char]'"', $pos, $to - $pos); $q -ge 0; $q = $text.IndexOf([char]'"', $q + 1, $to - $q - 1)) { $quotes++ }
    $pos = $next
    if ($quotes % 2) { $open = -not $open }
    if ($open) { continue }
    $row = $text.Substring($from, $to - $from)
    if ($at -ne $start -or $row.Trim().Length) { $rows.Add($row); $after.Add($text.Substring($to, $next - $to)); $starts.Add($start) }
    elseif ($rows.Count) { $after[$rows.Count - 1] += $text.Substring($from, $next - $from) }
    else { $lead += $text.Substring($from, $next - $from) }
}
if ($open) { throw "A quote that opens in line $start is never closed" }
if ($rows.Count -eq 0) { throw 'The table is empty' }

if ($How -eq 'unique') {
    $seen = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    $line = [regex]::new('\A(?:\r\n|\n|\r)')
    $kept = New-Object Text.StringBuilder $lead
    for ($r = 0; $r -lt $rows.Count; $r++) {
        if ($seen.Add($rows[$r])) { [void]$kept.Append($rows[$r]).Append($after[$r]) }
        else { [void]$kept.Append($line.Replace($after[$r], '')) } # its own line goes, blank ones after it stay
    }
    if ($seen.Count -eq $rows.Count) { throw 'No row repeats: nothing to drop' }
    [IO.File]::WriteAllText($Out, $kept.ToString(), $encoding)
    exit 0
}

$bare = [regex]::Replace($rows[0], '"[^"]*"', '')
$by = ','; $most = -1
foreach ($c in ',', ';', "`t", '|') { $n = $bare.Split([char]$c).Length - 1; if ($n -gt $most) { $most = $n; $by = $c } }
$cell = [regex]::new('\G(?:"((?:[^"]|"")*)"([^' + [regex]::Escape($by) + ']*)|([^' + [regex]::Escape($by) + ']*))(' + [regex]::Escape($by) + '|\z)')
function Get-Cells([string]$row) {
    if ($row.IndexOf('"') -lt 0) { return , $row.Split([char]$by) }
    $list = New-Object Collections.Generic.List[string]
    $m = $cell.Match([regex]::Replace($row, '\r\n|\n|\r', ' '))
    while ($m.Success) {
        $list.Add($(if ($m.Groups[1].Success) { $m.Groups[1].Value.Replace('""', '"') + $m.Groups[2].Value } else { $m.Groups[3].Value }))
        if ($m.Groups[4].Length -eq 0) { break }
        $m = $m.NextMatch()
    }
    , $list.ToArray()
}
function Get-Plain([decimal]$d) { [Math]::Round($d, 4).ToString('0.####', $inv) }

$head = Get-Cells $rows[0]
$body = $rows.Count - 1
$values = @(foreach ($h in $head) { , (New-Object Collections.Generic.List[string]) })
$different = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
$odd = 0; $first = 0
for ($r = 1; $r -le $body; $r++) {
    [void]$different.Add($rows[$r])
    $cells = Get-Cells $rows[$r]
    if ($cells.Length -ne $head.Length) { $odd++; if ($odd -eq 1) { $first = $starts[$r] } }
    for ($i = 0; $i -lt $head.Length -and $i -lt $cells.Length; $i++) { $v = $cells[$i].Trim(); if ($v) { $values[$i].Add($v) } }
}
$names = @{ ',' = 'comma'; ';' = 'semicolon'; "`t" = 'tab'; '|' = 'vertical bar' }
$report = New-Object Collections.Generic.List[string]
$report.Add("Rows:      $body and the first one with the names")
$report.Add("Columns:   $($head.Length), separated by $($names[$by])")
$report.Add("Repeated:  $($body - $different.Count)")
$report.Add("Broken:    $odd" + $(if ($odd) { " (another number of columns, first in line $first)" }))
for ($i = 0; $i -lt $head.Length; $i++) {
    $count = New-Object 'Collections.Generic.Dictionary[string,int]' ([StringComparer]::Ordinal)
    $numbers = $true; $sum = [decimal]0; $min = $null; $max = $null
    foreach ($v in $values[$i]) {
        $count[$v] = 1 + $(if ($count.ContainsKey($v)) { $count[$v] } else { 0 })
        if ($numbers -and $v -match '\A-?[0-9]{1,15}([.,][0-9]{1,9})?\z') {
            $d = [decimal]::Parse($v.Replace(',', '.'), $inv)
            $sum += $d
            if ($null -eq $min -or $d -lt $min) { $min = $d }
            if ($null -eq $max -or $d -gt $max) { $max = $d }
        }
        else { $numbers = $false }
    }
    $name = $head[$i].Trim()
    $report.Add('')
    $report.Add("$($i + 1). $(if ($name) { $name } else { '(no name)' })")
    $report.Add("   filled $($values[$i].Count) of $body, $($count.Count) different")
    if ($count.Count -eq 0) { continue }
    if ($numbers) { $report.Add("   smallest $(Get-Plain $min), largest $(Get-Plain $max), sum $(Get-Plain $sum), average $(Get-Plain ($sum / $values[$i].Count))"); continue }
    $times = 0; $value = ''
    foreach ($k in $count.Keys) { if ($count[$k] -gt $times -or ($count[$k] -eq $times -and [string]::CompareOrdinal($k, $value) -lt 0)) { $times = $count[$k]; $value = $k } }
    if ($times -gt 1) { $report.Add("   most often: $($value.Substring(0, [Math]::Min(60, $value.Length))) ($times)") }
}
[IO.File]::WriteAllText($Out, ($report -join "`n") + "`n", (New-Object Text.UTF8Encoding $false))
