$ErrorActionPreference = 'Stop'

$package = @{
  packageName    = 'convertino'
  fileType       = 'exe'
  softwareName   = 'Convertino*'
  url64bit       = 'https://github.com/hasanzadee/convertino/releases/download/v1.6.0/Convertino-Setup.exe'
  checksum64     = '2773d784950309e94a275fe8cccf882307df75f8931a84cf0c38890e0d234471'
  checksumType64 = 'sha256'
  silentArgs     = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-'
  validExitCodes = @(0)
}
Install-ChocolateyPackage @package
