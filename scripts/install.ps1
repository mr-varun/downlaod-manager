<#
  Saathi (was VDM - Varsha Download Manager): install for the current Windows user (no admin needed).
  Run from the unzipped VDM folder:  right-click install.cmd > Open, or
  powershell -ExecutionPolicy Bypass -File install.ps1 [-StartWithWindows] [-NoDesktopShortcut]
#>
param(
    [switch]$StartWithWindows,
    [switch]$NoDesktopShortcut
)
$ErrorActionPreference = 'Stop'

$source     = Split-Path -Parent $MyInvocation.MyCommand.Path
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\VDM'
$dataDir    = Join-Path $env:LOCALAPPDATA 'VDM'
$hostName   = 'com.varun.vdm'
$extensionId = 'apaoodacfddfjcaabmgkmnfhfmekgikb'

if (-not (Test-Path (Join-Path $source 'VDM.exe'))) {
    throw "VDM.exe wasn't found next to install.ps1. Run this from the unzipped VDM folder."
}

# Close a running copy so its files can be replaced.
# Closing the window may only hide it in the tray, so it's stopped if it's still there after a moment.
Get-Process -Name 'VDM' -ErrorAction SilentlyContinue | ForEach-Object {
    $_.CloseMainWindow() | Out-Null
    if (-not $_.WaitForExit(800)) { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
    if (-not $_.WaitForExit(10000)) { throw "Saathi is still running. Exit it from the tray icon, then run the installer again." }
}
Get-Process -Name 'VDM.NativeHost' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

# Windows can keep an exe locked for a moment after its program ends (antivirus scans too), so try for a while.
function Copy-Exe([string]$name) {
    for ($try = 1; ; $try++) {
        try { Copy-Item (Join-Path $source $name) $installDir -Force; return }
        catch [System.IO.IOException] {
            if ($try -ge 20) { throw "Couldn't replace $name because it's still in use. Exit Saathi from the tray icon, close your browsers, then run the installer again." }
            Start-Sleep -Milliseconds 500
        }
    }
}

Write-Host "Copying Saathi to $installDir"
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Exe 'VDM.exe'
Copy-Exe 'VDM.NativeHost.exe'
if (Test-Path (Join-Path $source 'extension')) {
    if (Test-Path (Join-Path $installDir 'extension')) { Remove-Item (Join-Path $installDir 'extension') -Recurse -Force }
    Copy-Item (Join-Path $source 'extension') $installDir -Recurse -Force
}
Copy-Item (Join-Path $source 'uninstall.ps1') $installDir -Force -ErrorAction SilentlyContinue

# Browser bridge: tell Chrome, Edge and Brave where VDM's native messaging host is.
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
$manifestPath = Join-Path $dataDir "$hostName.json"
$manifest = [ordered]@{
    name            = $hostName
    description     = 'Saathi browser bridge'
    path            = (Join-Path $installDir 'VDM.NativeHost.exe')
    type            = 'stdio'
    allowed_origins = @("chrome-extension://$extensionId/")
}
[IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json))
foreach ($key in @(
    'HKCU:\Software\Google\Chrome\NativeMessagingHosts',
    'HKCU:\Software\Microsoft\Edge\NativeMessagingHosts',
    'HKCU:\Software\BraveSoftware\Brave-Browser\NativeMessagingHosts',
    'HKCU:\Software\Chromium\NativeMessagingHosts')) {
    $k = Join-Path $key $hostName
    New-Item -Path $k -Force | Out-Null
    Set-ItemProperty -Path $k -Name '(default)' -Value $manifestPath
}
Write-Host "Browser bridge registered for Chrome, Edge and Brave."

# Shortcuts
$shell = New-Object -ComObject WScript.Shell
$exe = Join-Path $installDir 'VDM.exe'
$startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Saathi.lnk'
$lnk = $shell.CreateShortcut($startMenu); $lnk.TargetPath = $exe; $lnk.WorkingDirectory = $installDir; $lnk.Description = 'Saathi - Personal Hub'; $lnk.Save()
if (-not $NoDesktopShortcut) {
    $desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Saathi.lnk'
    $lnk = $shell.CreateShortcut($desktop); $lnk.TargetPath = $exe; $lnk.WorkingDirectory = $installDir; $lnk.Description = 'Saathi - Personal Hub'; $lnk.Save()
}
# Shortcuts from before the program was renamed (up to 1.2.0).
Remove-Item (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\VDM.lnk') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) 'VDM.lnk') -Force -ErrorAction SilentlyContinue

# Optional: start with Windows (can also be changed later in Saathi's settings).
if ($StartWithWindows) {
    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'VDM' -Value "`"$exe`" --background"
    $settingsFile = Join-Path $dataDir 'settings.json'
    if (Test-Path $settingsFile) {
        $s = Get-Content $settingsFile -Raw | ConvertFrom-Json
        $s.StartWithWindows = $true
        [IO.File]::WriteAllText($settingsFile, ($s | ConvertTo-Json -Depth 5))
    } else {
        [IO.File]::WriteAllText($settingsFile, (@{ StartWithWindows = $true } | ConvertTo-Json))
    }
}

Write-Host ""
Write-Host "Saathi is installed. Last step, add the browser extension:" -ForegroundColor Green
Write-Host "  1. Open chrome://extensions (or edge://extensions in Edge)"
Write-Host "  2. Turn on Developer mode"
Write-Host "  3. Click 'Load unpacked' and pick this folder:"
Write-Host "     $(Join-Path $installDir 'extension')" -ForegroundColor Cyan
Write-Host "  The extension ID should be $extensionId"
Write-Host ""
Start-Process explorer.exe (Join-Path $installDir 'extension')
Start-Process $exe
