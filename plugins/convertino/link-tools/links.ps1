# usage: links.ps1 <text> <result> list|clean
# Bytes, not letters: links are plain ASCII, so the text around them keeps whatever encoding it has. links.py has the same patterns.
param([string]$In, [string]$Out, [string]$How)
$ErrorActionPreference = 'Stop'
trap { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
$bytes = [Text.Encoding]::GetEncoding(28591)
$options = [Text.RegularExpressions.RegexOptions]'IgnoreCase, CultureInvariant, Compiled'
$stop = '\x00-\x20<>"''`\\'
$quoted = '&(?:quot|apos|lt|gt|nbsp|#0*(?:34|39|60|62|160)|#x0*(?:22|27|3c|3e|a0));' # a quote, bracket or space as HTML writes it: no link has one
$amp = '&(?:amp|#0*38|#x0*26);'
$letter = '(?:[a-z][a-z0-9]*|#[0-9]+|#x[0-9a-f]+);' # what HTML can write after a "&": an accented letter, an arrow, anything
$marks = '\xc2[\xa0\xbb]|\xe2\x80[\x80-\xa6]|\xe3\x80[\x80-\x91]|\xef\xbc[\x81\x88\x89\x8c\x8e\x9a\x9b\x9f]|\xef\xbd[\x9d\xa1\xa3]' # wide and curly punctuation in UTF-8

$raw = [IO.File]::ReadAllBytes($In) # ReadAllText would look for a mark at the start and switch
if ($raw.Length -ge 2 -and (($raw[0] -eq 255 -and $raw[1] -eq 254) -or ($raw[0] -eq 254 -and $raw[1] -eq 255))) { throw "It's in UTF-16: save it as UTF-8 first" }
$text = $bytes.GetString($raw)

if ($How -eq 'list') {
    # up to a bracket that was opened outside, an HTML character, or the next link
    $char = "(?:(?!(?!$amp)&$letter|$marks|[,;|]https?://)[^$stop()\[\]])"
    $link = [regex]::new("https?://(?:$char|\((?:$char|\($char*\))*\)|\[$char*\]|[(\[])+", $options)
    $ampersand = [regex]::new($amp, $options)
    $after = [char[]]'.,;:!?*_|'
    $seen = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    $result = New-Object Text.StringBuilder
    for ($m = $link.Match($text); $m.Success; $m = $m.NextMatch()) {
        $one = $ampersand.Replace($m.Value, '&').TrimEnd($after)
        if ($seen.Add($one)) { [void]$result.Append($one).Append("`n") }
    }
    if ($seen.Count -eq 0) { throw 'No web links in it' }
    $result = $result.ToString()
}
else {
    # only "name=value" goes, and only where the value clearly ends; whatever comes after it stays
    $and = "(?:$amp|&)(?!$letter)"
    $names = 'utm_[a-z_]+|fbclid|gclid|gclsrc|gbraid|wbraid|dclid|msclkid|yclid|ysclid|ymclid|ttclid|twclid|li_fat_id|igshid|igsh|mc_cid|mc_eid|_hsenc|_hsmi|mkt_tok|vero_id|oly_enc_id|oly_anon_id|_openstat|s_cid|_ga'
    $end = "(?=\z|[\x00-\x20<>`"``]|'(?![a-z0-9\x80-\xff])|$quoted|$marks|(?!\.\.)[.,;:!?)\]}*]+(?:\z|[\x00-\x20<>`"'``\[]|(?<=\])\(|$quoted|$marks))"
    function Get-Pattern([string]$names) {
        $glue = '_gl=[a-z0-9%._~+*-]*[a-z0-9.](?![a-z0-9%._~+*-])' # its values have * and end with dots
        $inner = "(?:(?:$names)(?:=[a-z0-9%._~+-]*)?|$glue)"
        $last = "(?:(?:$names)(?:=(?:[a-z0-9%._~+-]*[a-z0-9%+-])?)?$end|$glue$end|$inner(?=\#))"
        "(?:\?(?:$inner$and)*$last|(\?)(?:$inner$and)+|$and(?:$inner(?=$and)|$last))"
    }
    $inside = "(?:&#(?:0*38|x0*26);|(?!https?://)[^$stop#])"
    $hint = "(?=(?:\?|$amp|&)(?:$names|_gl|si)(?![a-z0-9]))"
    $first = [regex]::new("(https?://)$inside*?$hint", $options) # a link up to the first thing in it that looks like a tracker
    $next = [regex]::new("\G$inside*?$hint", $options); $further = [regex]::new("\G$inside+?$hint", $options)
    $youtube = [regex]::new('\G(?:[a-z]+\.)?(?:youtube\.com|youtu\.be)/', $options)
    $any = [regex]::new("\G$(Get-Pattern $names)", $options); $video = [regex]::new("\G$(Get-Pattern "$names|si")", $options)
    $done = New-Object Text.StringBuilder
    $at = 0
    for ($m = $first.Match($text); $m.Success; $m = $first.Match($text, $pos)) {
        $pattern = if ($youtube.IsMatch($text, $m.Groups[1].Index + $m.Groups[1].Length)) { $video } else { $any }
        while ($m.Success) {
            $pos = $m.Index + $m.Length
            $t = $pattern.Match($text, $pos)
            if ($t.Success) {
                [void]$done.Append($text, $at, $pos - $at).Append($t.Groups[1].Value)
                $at = $pos = $pos + $t.Length
                $m = $next.Match($text, $pos)
            }
            else { $m = $further.Match($text, $pos) }
        }
    }
    if ($at -eq 0) { throw 'Its links have no tracking parts' }
    $result = $done.Append($text, $at, $text.Length - $at).ToString()
}
[IO.File]::WriteAllText($Out, $result, $bytes)
