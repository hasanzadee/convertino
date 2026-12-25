# usage: links.ps1 <text> <result> list|clean
# Bytes, not letters: links are plain ASCII, so the text around them keeps whatever encoding it has. links.py has the same patterns.
param([string]$In, [string]$Out, [string]$How)
$ErrorActionPreference = 'Stop'
trap { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
$bytes = [Text.Encoding]::GetEncoding(28591)
$options = [Text.RegularExpressions.RegexOptions]'IgnoreCase, CultureInvariant, Compiled'
$stop = '\x00-\x20<>"''`\\'
$quoted = '&(?:quot|apos|lt|gt|nbsp|#[0-9]+|#x[0-9a-f]+);' # a quote or bracket as HTML writes it
$marks = '\xc2[\xa0\xbb]|\xe2\x80[\x80-\xa6]|\xe3\x80[\x80-\x91]|\xef\xbc[\x81\x88\x89\x8c\x8e\x9a\x9b\x9f]|\xef\xbd[\x9d\xa1\xa3]' # wide and curly punctuation in UTF-8

$raw = [IO.File]::ReadAllBytes($In) # ReadAllText would look for a mark at the start and switch
if ($raw.Length -ge 2 -and (($raw[0] -eq 255 -and $raw[1] -eq 254) -or ($raw[0] -eq 254 -and $raw[1] -eq 255))) { throw "It's in UTF-16: save it as UTF-8 first" }
$text = $bytes.GetString($raw)

if ($How -eq 'list') {
    # up to a bracket that was opened outside, a quote, or the next link
    $char = "(?:(?!$quoted|$marks|[,;|]https?://)[^$stop()\[\]])"
    $link = [regex]::new("https?://(?:$char|\((?:$char|\($char*\))*\)|\[$char*\]|[(\[])+", $options)
    $after = [char[]]'.,;:!?*_|'
    $seen = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    $result = New-Object Text.StringBuilder
    for ($m = $link.Match($text); $m.Success; $m = $m.NextMatch()) {
        $one = $m.Value.TrimEnd($after).Replace('&amp;', '&')
        if ($seen.Add($one)) { [void]$result.Append($one).Append("`n") }
    }
    if ($seen.Count -eq 0) { throw 'No web links in it' }
    $result = $result.ToString()
}
else {
    # only "name=value" goes, and only where the value clearly ends; whatever comes after it stays
    $and = '&(?:amp;)?(?!(?:amp|quot|apos|lt|gt|nbsp|#[0-9]+|#x[0-9a-f]+);)'
    $names = 'utm_[a-z_]+|fbclid|gclid|gclsrc|gbraid|wbraid|dclid|msclkid|yclid|ysclid|ymclid|ttclid|twclid|li_fat_id|igshid|igsh|mc_cid|mc_eid|_hsenc|_hsmi|mkt_tok|vero_id|oly_enc_id|oly_anon_id|_openstat|s_cid|_ga'
    $end = "(?=\z|[\x00-\x20<>`"``]|'(?![a-z0-9\x80-\xff])|$quoted|$marks|(?!\.\.)[.,;:!?)\]}*]+(?:\z|[\x00-\x20<>`"'``\[]|(?<=\])\(|$quoted|$marks))"
    function Get-Pattern([string]$names) {
        $glue = '_gl=[a-z0-9%._~+*-]*[a-z0-9.](?![a-z0-9%._~+*-])' # its values have * and end with dots
        $inner = "(?:(?:$names)(?:=[a-z0-9%._~+-]*)?|$glue)"
        $last = "(?:(?:$names)(?:=(?:[a-z0-9%._~+-]*[a-z0-9%+-])?)?$end|$glue$end|$inner(?=\#))"
        "(?:\?(?:$inner$and)*$last|(\?)(?:$inner$and)+|$and(?:$inner(?=$and)|$last))"
    }
    $before = "(?:(?!https?://)[^$stop#])*"
    $tracker = [regex]::new("(?=[?&](?:amp;)?(?:$names|_gl|si)(?![a-z0-9]))(?:(?<=https?://(?:[a-z]+\.)?(?:youtube\.com|youtu\.be)/$before)$(Get-Pattern "$names|si")|(?<=https?://$before)$(Get-Pattern $names))", $options)
    $result = $tracker.Replace($text, '$1$2')
    if ($result -ceq $text) { throw 'Its links have no tracking parts' }
}
[IO.File]::WriteAllText($Out, $result, $bytes)
