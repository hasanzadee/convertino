$ErrorActionPreference = 'Stop'

$package = @{
  packageName    = 'convertino'
  fileType       = 'exe'
  softwareName   = 'Convertino*'
  url64bit       = 'https://github.com/hasanzadee/convertino/releases/download/v1.5.0/Convertino-Setup.exe'
  checksum64     = 'bd6606f0a67da5ce140eccb276986bdb9aed41704ff5ae1a20f9fabc1f0a85a6'
  checksumType64 = 'sha256'
  silentArgs     = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-'
  validExitCodes = @(0)
}
Install-ChocolateyPackage @package
