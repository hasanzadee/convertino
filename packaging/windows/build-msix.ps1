# The Microsoft Store package from a published app. Installs nothing, signs nothing, changes nothing outside -Out.
#   dotnet publish src/Convertino.Windows -c Release -r win-x64 --self-contained -o dist/win-x64
#   powershell -ExecutionPolicy Bypass -File packaging/windows/build-msix.ps1 -Name ... -Publisher ... -PublisherDisplayName ...
# The three names are in Partner Center under "View app identity details" (STORE.md). Without them it builds a package
# to look at, with made-up names, that the Store would refuse. The Store signs what is uploaded, so it stays unsigned.
param(
    [string]$Name, [string]$Publisher, [string]$PublisherDisplayName, [string]$DisplayName = 'Convertino',
    [string]$Version,              # x.y.z; the project's version if left out
    [string]$App,                  # the published folder; dist\win-x64 if left out
    [string]$Out,                  # dist\msix if left out
    [string]$Tools,                # a folder with makeappx.exe and makepri.exe; the newest Windows SDK here if left out
    [switch]$DownloadTools,        # no SDK here: take them from Microsoft's NuGet package. That accepts its licence: https://aka.ms/WinSDKLicenseURL
    [switch]$NoPluginCatalogue     # leave the plugin catalogue out, should certification ask for it
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
if (-not $App) { $App = Join-Path $root 'dist\win-x64' }
if (-not $Out) { $Out = Join-Path $root 'dist\msix' }
if (-not (Test-Path -LiteralPath (Join-Path $App 'Convertino.exe'))) { throw "There's no Convertino.exe in ${App}: publish the app first" }

# ---------- names and version ----------

$given = @($Name, $Publisher, $PublisherDisplayName | Where-Object { $_ })
if ($given.Count -notin 0, 3) { throw '-Name, -Publisher and -PublisherDisplayName go together' }
$made = $given.Count -eq 0
if ($made) { $Name = 'Placeholder.Convertino'; $Publisher = 'CN=00000000-0000-0000-0000-000000000000'; $PublisherDisplayName = 'Placeholder' }
if ($Name -cnotmatch '^[A-Za-z0-9.-]{3,50}$') { throw "-Name: 3 to 50 letters, digits, dots and dashes, not `"$Name`"" }
if ($Publisher -notmatch '^CN=.+') { throw '-Publisher starts with CN=, exactly as Partner Center shows it' }
if (-not $Version) { $Version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'src\Directory.Build.props'))).SelectSingleNode('//Version').InnerText }
# the Store keeps the fourth number for itself: 1.8.0 is 1.8.0.0
if ($Version -notmatch '^([1-9]\d{0,4})\.(\d{1,5})\.(\d{1,5})$') { throw "The version has to be three numbers and not start with 0: $Version" }
if (@($Version.Split('.') | Where-Object { [int]$_ -gt 65535 }).Count) { throw "No part of the version can be over 65535: $Version" }
$four = "$Version.0"

# ---------- makeappx, makepri ----------

function Get-Tools {
    if ($Tools) { return $Tools }
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $sdk = @(Get-ChildItem -Path (Join-Path $kits '10.*\x64') -Directory -ErrorAction SilentlyContinue |
        Where-Object { (Test-Path (Join-Path $_ 'makeappx.exe')) -and (Test-Path (Join-Path $_ 'makepri.exe')) } | Sort-Object { [version]$_.Parent.Name })
    if ($sdk.Count) { return $sdk[-1].FullName }
    if (-not $DownloadTools) { throw 'No Windows SDK here. Install it, or add -DownloadTools (Microsoft.Windows.SDK.BuildTools from nuget.org, 22 MB; licence: https://aka.ms/WinSDKLicenseURL)' }
    # pinned: another version needs its own hash, from https://api.nuget.org/v3/registration5-gz-semver2/microsoft.windows.sdk.buildtools/index.json
    $v = '10.0.26100.9457'
    $sha512 = 'bVwznDT8AETSle4ePhMLXMFrjvLjHje6AoHzX0cZgJ7nhBfixZID1t5GJvpiNANNbndO58BbLv9VfMHUbQ9mTA=='
    $dir = Join-Path $Out "sdk-$v"
    if (-not (Test-Path $dir)) {
        New-Item -ItemType Directory -Force $Out | Out-Null
        $zip = Join-Path $Out 'sdk.zip'
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        (New-Object Net.WebClient).DownloadFile("https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/$v/microsoft.windows.sdk.buildtools.$v.nupkg", $zip)
        $f = [IO.File]::OpenRead($zip)
        try { $got = [Convert]::ToBase64String([Security.Cryptography.SHA512]::Create().ComputeHash($f)) } finally { $f.Dispose() }
        if ($got -cne $sha512) { Remove-Item -LiteralPath $zip; throw "The SDK package from nuget.org isn't the expected one: thrown away" }
        Expand-Archive -LiteralPath $zip -DestinationPath $dir
        Remove-Item -LiteralPath $zip
    }
    $exe = Get-ChildItem -LiteralPath (Join-Path $dir 'bin') -Recurse -Filter makeappx.exe | Where-Object { $_.Directory.Name -eq 'x64' } | Select-Object -First 1
    if (-not $exe) { throw 'No makeappx.exe in the SDK package' }
    $exe.DirectoryName
}
function Invoke-Tool([string]$exe, [string[]]$with) {
    $said = & (Join-Path $bin $exe) @with
    if ($LASTEXITCODE -ne 0) { $said | Select-Object -Last 15 | Write-Host; throw "$exe failed ($LASTEXITCODE)" }
}
$bin = Get-Tools
Write-Host "makeappx: $bin"

# ---------- logos, from the app's own icon ----------

Add-Type -AssemblyName System.Drawing
function Write-Logo([Drawing.Image]$icon, [string]$file, [int]$w, [int]$h, [double]$fill) {
    $b = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($b)
    try {
        $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
        $side = [Math]::Max(1, [Math]::Round([Math]::Min($w, $h) * $fill))
        $g.DrawImage($icon, (New-Object Drawing.Rectangle ([int](($w - $side) / 2)), ([int](($h - $side) / 2)), ([int]$side), ([int]$side)))
        $b.Save($file, [Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $g.Dispose(); $b.Dispose() }
}
$work = Join-Path $Out 'work'
if (Test-Path -LiteralPath $work) { Remove-Item -Recurse -Force -LiteralPath $work }
$art = Join-Path $work 'art'; $layout = Join-Path $work 'layout'
New-Item -ItemType Directory -Force (Join-Path $art 'Assets'), $layout | Out-Null
$icon = [Drawing.Image]::FromFile((Join-Path $root 'packaging\linux\icons\convertino-512.png'))
try {
    $scales = 100, 125, 150, 200, 400
    # tiles keep a margin, the small ones fill their square
    foreach ($t in @('StoreLogo', 50, 50, 1.0), @('Square44x44Logo', 44, 44, 1.0), @('Square71x71Logo', 71, 71, 0.72), @('Square150x150Logo', 150, 150, 0.6), @('Wide310x150Logo', 310, 150, 0.6), @('Square310x310Logo', 310, 310, 0.6)) {
        foreach ($s in $scales) { Write-Logo $icon (Join-Path $art "Assets\$($t[0]).scale-$s.png") ([Math]::Ceiling($t[1] * $s / 100)) ([Math]::Ceiling($t[2] * $s / 100)) $t[3] }
    }
    # taskbar, Start and Alt+Tab take these; "unplated" is the icon itself without a coloured square behind it
    foreach ($px in 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256) {
        foreach ($form in '', '_altform-unplated', '_altform-lightunplated') { Write-Logo $icon (Join-Path $art "Assets\Square44x44Logo.targetsize-$px$form.png") $px $px 1.0 }
    }
    Write-Logo $icon (Join-Path $Out 'store-tile-300.png') 300 300 0.86 # for the listing, uploaded by hand
}
finally { $icon.Dispose() }

# ---------- the package ----------

$xml = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'AppxManifest.xml'))
foreach ($p in @{ Name = $Name; Publisher = $Publisher; PublisherDisplayName = $PublisherDisplayName; DisplayName = $DisplayName; Version = $four }.GetEnumerator()) {
    $xml = $xml.Replace('{' + $p.Key + '}', [Security.SecurityElement]::Escape($p.Value))
}
$rest = [regex]::Match($xml, '(?s)<Identity.*').Value
if ($rest -match '\{[A-Za-z]+\}') { throw "Nothing filled in $($Matches[0]) in AppxManifest.xml" }
$manifest = Join-Path $work 'AppxManifest.xml'
[IO.File]::WriteAllText($manifest, $xml, (New-Object Text.UTF8Encoding $false))
# the index that finds Logo.scale-200.png when the manifest says Logo.png
$config = Join-Path $work 'priconfig.xml'
Invoke-Tool makepri.exe @('createconfig', '/cf', $config, '/dq', 'en-US', '/pv', '10.0.0', '/o')
# one index for all sizes: makepri would split them up for a bundle, and a single package only reads resources.pri
$pri = [xml](Get-Content -Raw -LiteralPath $config)
$split = $pri.resources.SelectSingleNode('packaging')
if ($split) { [void]$pri.resources.RemoveChild($split); $pri.Save($config) }
Invoke-Tool makepri.exe @('new', '/pr', $art, '/cf', $config, '/mn', $manifest, '/of', (Join-Path $art 'resources.pri'), '/o')

robocopy $App $layout /E /XF *.pdb createdump.exe unins000.* /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "copy failed ($LASTEXITCODE)" }
Copy-Item -Recurse -Force (Join-Path $art '*') $layout
Copy-Item -LiteralPath $manifest $layout
if ($NoPluginCatalogue) { New-Item -ItemType File (Join-Path $layout 'no-plugin-catalogue') | Out-Null }

$file = Join-Path $Out "Convertino-$Version-x64$(if ($made) { '-placeholder' }).msix"
# deleted first: replacing one that something still looks at (a virus scanner) can leave makeappx waiting for good
if (Test-Path -LiteralPath $file) { Remove-Item -Force -LiteralPath $file }
Invoke-Tool makeappx.exe @('pack', '/d', $layout, '/p', $file, '/o') # checks the manifest against its schema and that every file it names is there
Remove-Item -Recurse -Force -LiteralPath $work
Write-Host "$file  ($([Math]::Round((Get-Item -LiteralPath $file).Length / 1MB)) MB, $Name $four)"
if ($made) { Write-Host 'With made-up names, only to look at. The real ones come from Partner Center: see STORE.md' -ForegroundColor Yellow }
