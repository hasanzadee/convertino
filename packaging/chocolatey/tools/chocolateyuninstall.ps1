$ErrorActionPreference = 'Stop'

[array]$keys = Get-UninstallRegistryKey -SoftwareName 'Convertino*'
if ($keys.Count -ne 1) { Write-Warning "Found $($keys.Count) Convertino installations, expected one: nothing was removed."; return }
$package = @{
  packageName    = 'convertino'
  fileType       = 'exe'
  file           = $keys[0].UninstallString.Trim('"')
  silentArgs     = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
  validExitCodes = @(0)
}
Uninstall-ChocolateyPackage @package
