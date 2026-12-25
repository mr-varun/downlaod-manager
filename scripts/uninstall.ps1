<#
  Removes Saathi (was VDM) for the current user. Your downloaded files are never touched.
  Add -RemoveData to also delete its settings and download list.
#>
param([switch]$RemoveData)
$ErrorActionPreference = 'Continue'
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\VDM'
$dataDir    = Join-Path $env:LOCALAPPDATA 'VDM'
$hostName   = 'com.varun.vdm'

$running = @(Get-Process -Name 'VDM', 'VDM.NativeHost' -ErrorAction SilentlyContinue)
$running | Stop-Process -Force
$running | ForEach-Object { $_.WaitForExit(10000) | Out-Null } # its files can't be deleted until it has ended
foreach ($key in @(
    'HKCU:\Software\Google\Chrome\NativeMessagingHosts',
    'HKCU:\Software\Microsoft\Edge\NativeMessagingHosts',
    'HKCU:\Software\BraveSoftware\Brave-Browser\NativeMessagingHosts',
    'HKCU:\Software\Chromium\NativeMessagingHosts')) {
    Remove-Item -Path (Join-Path $key $hostName) -Recurse -Force -ErrorAction SilentlyContinue
}
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'VDM' -ErrorAction SilentlyContinue
foreach ($name in 'Saathi.lnk', 'VDM.lnk') { # VDM.lnk: from before the program was renamed
    Remove-Item (Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\$name") -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) $name) -Force -ErrorAction SilentlyContinue
}
Remove-Item (Join-Path $dataDir "$hostName.json") -Force -ErrorAction SilentlyContinue
if ($RemoveData) { Remove-Item $dataDir -Recurse -Force -ErrorAction SilentlyContinue }
Set-Location $env:TEMP
Remove-Item $installDir -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "If you used Dev Pad: the Windows Firewall rule 'Saathi phone link' stays (removing it needs an administrator)."
Write-Host "Saathi was removed. Remove the extension from chrome://extensions or edge://extensions as well."
