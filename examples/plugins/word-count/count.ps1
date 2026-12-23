# usage: count.ps1 <text file> <report to write>
param([Parameter(Mandatory)][string]$In, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
$text = [IO.File]::ReadAllText($In)
$words = @([regex]::Matches($text.ToLowerInvariant(), "[\p{L}\p{N}']+") | ForEach-Object { $_.Value })
$report = @(
    "Lines:      $([regex]::Matches($text, "`n").Count)"
    "Words:      $($words.Count)"
    "Characters: $($text.Length)"
    ''
    'Most used words'
)
$report += $words | Group-Object | Sort-Object @{ Expression = 'Count'; Descending = $true }, Name | Select-Object -First 10 |
    ForEach-Object { '{0,7} {1}' -f $_.Count, $_.Name }
[IO.File]::WriteAllLines($Out, [string[]]$report)
