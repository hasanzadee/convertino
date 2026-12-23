$ErrorActionPreference = 'Stop'

$package = @{
  packageName    = 'convertino'
  fileType       = 'exe'
  softwareName   = 'Convertino*'
  url64bit       = 'https://github.com/hasanzadee/convertino/releases/download/v1.7.0/Convertino-Setup.exe'
  checksum64     = '24bfd04e8384a3829632053c5a4c2dd9225f8744984171ee6aee3401a897437e'
  checksumType64 = 'sha256'
  silentArgs     = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-'
  validExitCodes = @(0)
}
Install-ChocolateyPackage @package
