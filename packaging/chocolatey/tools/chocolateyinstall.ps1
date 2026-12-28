$ErrorActionPreference = 'Stop'

# The setup refuses older systems (MinVersion in setup.iss) with a bare exit code 1: say why instead.
$build = [int](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuildNumber
if ($build -lt 19041) { throw "Convertino needs Windows 10 version 2004 (build 19041), Windows Server 2022 or newer. This is build $build." }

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
