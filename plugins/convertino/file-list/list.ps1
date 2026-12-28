# usage: list.ps1 <folder> <result> table|tree
param([string]$In, [string]$Out, [string]$How)
$ErrorActionPreference = 'Stop'
trap { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
$inv = [Globalization.CultureInfo]::InvariantCulture
$top = New-Object IO.DirectoryInfo $In

# Subfolders and files in it, by name. Links are listed but not followed: they could lead round in a circle.
function Get-Inside([IO.DirectoryInfo]$folder) {
    try { $all = $folder.GetFileSystemInfos() } catch { return $null } # no right to look
    $names = [string[]]@($all | ForEach-Object { $_.Name })
    [Array]::Sort($names, $all, [StringComparer]::OrdinalIgnoreCase)
    , $all
}
# folders in the cloud have the link mark too, but no LinkType
function Test-Folder($e) { ($e -is [IO.DirectoryInfo]) -and -not (($e.Attributes -band [IO.FileAttributes]::ReparsePoint) -and $e.LinkType) }
function Get-Length($e) { if ($e -is [IO.FileInfo]) { $e.Length } else { [long]0 } }
function Get-Shown([double]$n) {
    if ($n -lt 1024) { return "$n B" }
    foreach ($unit in 'KB', 'MB', 'GB', 'TB') {
        $n /= 1024
        if ($n -lt 1024 -or $unit -eq 'TB') { return $n.ToString('0.0', $inv) + " $unit" }
    }
}
# What a spreadsheet would take for a formula at the start of a cell; some split at ";" or a tab, so those get quotes too
$formula = [char[]]"=+-@`t`r`n$([char]0xff1d)$([char]0xff0b)$([char]0xff0d)$([char]0xff20)"
function Get-Cell([string]$s) { if ($s.IndexOfAny([char[]]",;`"`t`r`n") -ge 0) { '"' + $s.Replace('"', '""') + '"' } else { $s } }

if ($How -eq 'table') {
    $w = New-Object IO.StreamWriter($Out, $false, (New-Object Text.UTF8Encoding $true)) # the mark at the start tells spreadsheets it's UTF-8
    $w.NewLine = "`r`n"
    try {
        $w.WriteLine('Path,Type,Bytes,Modified')
        $todo = New-Object Collections.Stack
        $name = if ($top.Name.IndexOfAny($formula) -eq 0) { './' + $top.Name } else { $top.Name }
        $todo.Push(@($top, $name))
        while ($todo.Count) {
            $folder, $shown = $todo.Pop()
            $entries = Get-Inside $folder
            if ($null -eq $entries) { $w.WriteLine((Get-Cell "$shown/") + ",can't be opened,,"); continue }
            foreach ($e in $entries) {
                if (Test-Folder $e) { continue }
                $kind = [IO.Path]::GetExtension($e.Name).TrimStart('.').ToLowerInvariant()
                if ($kind.IndexOfAny($formula) -eq 0) { $kind = ".$kind" }
                $w.WriteLine((Get-Cell "$shown/$($e.Name)") + ',' + (Get-Cell $kind) + ',' + (Get-Length $e) + ',' + $e.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss', $inv))
            }
            for ($i = $entries.Length - 1; $i -ge 0; $i--) { if (Test-Folder $entries[$i]) { $todo.Push(@($entries[$i], "$shown/$($entries[$i].Name)")) } }
        }
    }
    finally { $w.Dispose() }
}
else {
    $script:folders = 0; $script:files = 0; $script:bytes = [long]0
    $lines = New-Object Collections.Generic.List[string]
    $corner = "$([char]0x2514)$([char]0x2500) "; $branch = "$([char]0x251c)$([char]0x2500) "; $bar = "$([char]0x2502)  "
    function Add-Tree([IO.DirectoryInfo]$folder, [string]$indent, [int]$depth) {
        $entries = Get-Inside $folder
        if ($null -eq $entries) { $lines.Add("$indent$corner(can't be opened)"); return }
        for ($i = 0; $i -lt $entries.Length; $i++) {
            $e = $entries[$i]
            $last = $i -eq $entries.Length - 1
            $row = $indent + $(if ($last) { $corner } else { $branch }) + $e.Name
            if (Test-Folder $e) {
                $script:folders++
                $lines.Add("$row/")
                if ($depth -lt 100) { Add-Tree $e ($indent + $(if ($last) { '   ' } else { $bar })) ($depth + 1) }
            }
            else {
                $n = Get-Length $e
                $script:files++
                $script:bytes += $n
                $lines.Add("$row  $(Get-Shown $n)")
            }
        }
    }
    Add-Tree $top '' 0
    $head = "$($top.Name)/  ($script:folders folders, $script:files files, $(Get-Shown $script:bytes))"
    [IO.File]::WriteAllText($Out, (($head, $lines.ToArray() | ForEach-Object { $_ }) -join "`n") + "`n", (New-Object Text.UTF8Encoding $false))
}
