# usage: tidy.ps1 <text> <result> tidy|sort|unique
param([string]$In, [string]$Out, [string]$How)
$ErrorActionPreference = 'Stop'
trap { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }

# the text and the encoding to write it back in; what isn't UTF-8 keeps its bytes
$raw = [IO.File]::ReadAllBytes($In)
$skip = 0; $old = $false
if ($raw.Length -ge 2 -and (($raw[0] -eq 255 -and $raw[1] -eq 254) -or ($raw[0] -eq 254 -and $raw[1] -eq 255))) { $encoding = New-Object Text.UnicodeEncoding(($raw[0] -eq 254), $true); $skip = 2 }
else {
    $mark = $raw.Length -ge 3 -and $raw[0] -eq 0xEF -and $raw[1] -eq 0xBB -and $raw[2] -eq 0xBF
    if ($mark) { $skip = 3 }
    $encoding = New-Object Text.UTF8Encoding($mark, $true)
}
try { $text = $encoding.GetString($raw, $skip, $raw.Length - $skip) }
catch { $encoding = [Text.Encoding]::GetEncoding(28591); $text = $encoding.GetString($raw); $old = $true }

$end = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
$text = $text.Replace("`r`n", "`n").Replace("`r", "`n")
if ($How -eq 'tidy') {
    if (-not $old) { # in an older encoding these could be letters
        $text = [regex]::Replace($text, '[\u200b\u2060\ufeff\u00ad]', '')
        $text = [regex]::Replace($text, '[\u00a0\u2000-\u200a\u202f\u205f\u3000]', ' ')
    }
    $text = [regex]::Replace("$text`n", '[ \t]+\n', "`n")
    $text = [regex]::Replace($text, '\n{3,}', "`n`n").Trim([char]10) + "`n"
}
else {
    $lines = $text.Split([char]10)
    $n = $lines.Length
    if ($lines[$n - 1].Length -eq 0) { $n-- }
    $seen = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    $kept = New-Object Collections.Generic.List[string]
    for ($i = 0; $i -lt $n; $i++) { if ($(if ($How -eq 'sort') { $lines[$i].Trim().Length } else { $seen.Add($lines[$i]) })) { $kept.Add($lines[$i]) } }
    if ($How -eq 'sort') {
        # by letters whatever their case, and by case only between equals
        $kept.Sort([StringComparer]::Ordinal)
        $sorted = [Linq.Enumerable]::OrderBy([Collections.Generic.IEnumerable[string]]$kept, [Func[string, string]] { param($s) $s }, [Collections.Generic.IComparer[string]][StringComparer]::OrdinalIgnoreCase)
        $kept = New-Object Collections.Generic.List[string] (, [string[]]@($sorted))
    }
    $text = -join ($kept | ForEach-Object { "$_`n" })
}
if (-not "$text".Trim()) { throw "There's no text in it" }
[IO.File]::WriteAllText($Out, $text.Replace("`n", $end), $encoding)
