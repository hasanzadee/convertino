# usage: links.ps1 <text> <result> list|clean
# Bytes, not letters: links are plain ASCII, so the text around them keeps whatever encoding it has.
param([string]$In, [string]$Out, [string]$How)
$ErrorActionPreference = 'Stop'
trap { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
$bytes = [Text.Encoding]::GetEncoding(28591)
$link = [regex]::new('https?://[^\x00-\x20<>"''`\\]+', 'IgnoreCase')
$tracker = [regex]::new('\A(?:utm_[a-z_]+|fbclid|gclid|gclsrc|gbraid|wbraid|dclid|msclkid|yclid|ysclid|ymclid|ttclid|twclid|li_fat_id|igshid|igsh|mc_cid|mc_eid|_hsenc|_hsmi|mkt_tok|vero_id|oly_enc_id|oly_anon_id|_openstat|s_cid|_ga|_gl)(?:=|\z)', 'IgnoreCase')
$youtube = [regex]::new('\Ahttps?://(?:[a-z]+\.)?(?:youtube\.com|youtu\.be)/', 'IgnoreCase')

# without the full stop or bracket of the sentence around it
function Get-Ends([string]$s) {
    while ($s.Length) {
        $c = $s[$s.Length - 1]
        if ('.,;:!?*_|'.IndexOf($c) -ge 0 -or
            ($c -eq ')' -and $s.Split(')').Length -gt $s.Split('(').Length) -or
            ($c -eq ']' -and $s.Split(']').Length -gt $s.Split('[').Length)) { $s = $s.Substring(0, $s.Length - 1) }
        else { break }
    }
    $s
}
function Get-Cleaned([string]$s) {
    $q = $s.IndexOf('?')
    if ($q -lt 0) { return $s }
    $query = $s.Substring($q + 1); $tail = ''
    $h = $query.IndexOf('#')
    if ($h -ge 0) { $tail = $query.Substring($h); $query = $query.Substring(0, $h) }
    $between = if ($query.Contains('&amp;')) { '&amp;' } else { '&' }
    $video = $youtube.IsMatch($s)
    $kept = @($query.Split([string[]]@($between), 'None') | Where-Object { -not $tracker.IsMatch($_) -and -not ($video -and $_.StartsWith('si=', 'Ordinal')) })
    $s.Substring(0, $q) + $(if ($kept.Count) { '?' + ($kept -join $between) }) + $tail
}

$text = $bytes.GetString([IO.File]::ReadAllBytes($In)) # ReadAllText would look for a mark at the start and switch
if ($text.StartsWith("$([char]255)$([char]254)") -or $text.StartsWith("$([char]254)$([char]255)")) { throw "It's in UTF-16: save it as UTF-8 first" }
if ($How -eq 'list') {
    $seen = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    $result = New-Object Text.StringBuilder
    foreach ($m in $link.Matches($text)) {
        $one = (Get-Ends $m.Value).Replace('&amp;', '&')
        if ($seen.Add($one)) { [void]$result.Append($one).Append("`n") }
    }
    if ($seen.Count -eq 0) { throw 'No web links in it' }
    $result = $result.ToString()
}
else {
    $result = $link.Replace($text, [Text.RegularExpressions.MatchEvaluator] {
        param($m)
        $one = Get-Ends $m.Value
        (Get-Cleaned $one) + $m.Value.Substring($one.Length)
    })
    if ($result -ceq $text) { throw 'Its links have no tracking parts' }
}
[IO.File]::WriteAllText($Out, $result, $bytes)
