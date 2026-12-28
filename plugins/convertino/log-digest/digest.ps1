# usage: digest.ps1 <log> <report>
param([string]$In, [string]$Out)
$ErrorActionPreference = 'Stop'
trap { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
$o = [Text.RegularExpressions.RegexOptions]'IgnoreCase, ECMAScript, Compiled'
$level = [regex]::new('\b(?:(FATAL|CRITICAL|CRIT|EMERG|PANIC)|(ERROR|ERR|SEVERE)|(WARNING|WARN)|(INFO|NOTICE)|(DEBUG|TRACE|VERBOSE))\b', $o)
$when = [regex]::new('[0-9]{4}-[0-9]{2}-[0-9]{2}[T ][0-9]{2}:[0-9]{2}:[0-9]{2}', $o)
# what differs between two reports of the same thing: ids, addresses, numbers
$varies = [regex]::new('\b(?:0x[0-9a-f]+|[0-9a-f]{8}-[0-9a-f-]{27}|[0-9a-f]{16,}|[0-9]+)\b|[0-9]+', $o)
$most = 200000 # different messages kept apart
$lines = 0; $levels = @(0, 0, 0, 0, 0); $first = $null; $last = $null
$groups = New-Object 'Collections.Generic.Dictionary[string,object]' ([StringComparer]::Ordinal)
$stream = [IO.File]::Open($In, 'Open', 'Read', 'ReadWrite') # a program may still be writing it
$reader = New-Object IO.StreamReader($stream, (New-Object Text.UTF8Encoding $false), $true)
try {
    while ($null -ne ($line = $reader.ReadLine())) {
        $lines++
        if ($line.Length -gt 2000) { $line = $line.Substring(0, 2000) }
        $m = $when.Match($line)
        if ($m.Success) { if (-not $first) { $first = $m.Value }; $last = $m.Value }
        $m = $level.Match($line)
        if (-not $m.Success) { continue }
        $l = 0
        while (-not $m.Groups[$l + 1].Success) { $l++ }
        $levels[$l]++
        if ($l -gt 2) { continue }
        $key = $varies.Replace($line, '#').Trim()
        $g = $null
        if ($groups.TryGetValue($key, [ref]$g)) { $g.N++ }
        elseif ($groups.Count -lt $most) { $groups[$key] = [pscustomobject]@{ N = 1; At = $lines; Line = $line.Trim() } }
    }
}
finally { $reader.Dispose() }
if ($lines -eq 0) { throw 'The log is empty' }

$report = New-Object Collections.Generic.List[string]
$report.Add("Lines:     $lines")
if ($first) { $report.Add("From:      $first"); $report.Add("To:        $last") }
$names = 'Fatal', 'Errors', 'Warnings', 'Info', 'Debug'
for ($i = 0; $i -lt 5; $i++) { if ($levels[$i]) { $report.Add(('{0,-10} {1}' -f ($names[$i] + ':'), $levels[$i])) } }
$report.Add('')
if ($groups.Count) {
    $report.Add('Errors and warnings that repeat most (numbers and ids count as the same)')
    foreach ($g in $groups.Values | Sort-Object @{ Expression = 'N'; Descending = $true }, At | Select-Object -First 20) {
        $report.Add('')
        $report.Add("$($g.N) x, first in line $($g.At)")
        $report.Add("   $($g.Line.Substring(0, [Math]::Min(300, $g.Line.Length)))")
    }
}
else { $report.Add('No errors or warnings in it') }
[IO.File]::WriteAllText($Out, ($report -join "`n") + "`n", (New-Object Text.UTF8Encoding $false))
