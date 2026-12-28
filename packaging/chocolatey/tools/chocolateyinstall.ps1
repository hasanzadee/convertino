$ErrorActionPreference = 'Stop'

$package = @{
  packageName    = 'convertino'
  fileType       = 'exe'
  softwareName   = 'Convertino*'
  url64bit       = 'https://github.com/hasanzadee/convertino/releases/download/v1.8.0/Convertino-Setup.exe'
  checksum64     = 'b95a0ac195837400f90c71db07518c91d853decd6daf96de50c96048f0897cad'
  checksumType64 = 'sha256'
  silentArgs     = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-'
  validExitCodes = @(0)
}
Install-ChocolateyPackage @package
