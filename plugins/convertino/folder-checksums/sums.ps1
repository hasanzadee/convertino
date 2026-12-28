# usage: sums.ps1 <folder> <list to write>
# "hash  folder/file" per line, as sha256sum writes it: check it from the folder above. Links are left out.
param([string]$In, [string]$Out)
$ErrorActionPreference = 'Stop'
trap { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
$top = New-Object IO.DirectoryInfo $In
$paths = New-Object 'Collections.Generic.Dictionary[string,string]' ([StringComparer]::Ordinal) # @{} takes names that only look alike for one
$todo = New-Object Collections.Stack
$todo.Push(@($top, $top.Name))
while ($todo.Count) {
    $folder, $shown = $todo.Pop()
    foreach ($e in $folder.GetFileSystemInfos()) { # no right to look: it stops, a list that quietly lacks a file would be worse than none
        $isLink = ($e.Attributes -band [IO.FileAttributes]::ReparsePoint) -and $e.LinkType
        if ($isLink) { continue }
        if ($e -is [IO.DirectoryInfo]) { $todo.Push(@($e, "$shown/$($e.Name)")) } else { $paths["$shown/$($e.Name)"] = $e.FullName }
    }
}
if ($paths.Count -eq 0) { throw 'There are no files in it' }
$names = [string[]]@($paths.Keys)
[Array]::Sort($names, [StringComparer]::Ordinal)
$sha = [Security.Cryptography.SHA256]::Create()
$w = New-Object IO.StreamWriter($Out, $false, (New-Object Text.UTF8Encoding $false))
$w.NewLine = "`n"
try {
    foreach ($name in $names) {
        $f = [IO.File]::Open($paths[$name], 'Open', 'Read', 'ReadWrite')
        try { $hash = $sha.ComputeHash($f) } finally { $f.Dispose() }
        $w.WriteLine([BitConverter]::ToString($hash).Replace('-', '').ToLowerInvariant() + "  $name")
    }
}
finally { $w.Dispose() }
