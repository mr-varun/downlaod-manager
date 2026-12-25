<#
  Builds Saathi on Windows into .\publish\VDM (needs the .NET 8 SDK: https://dotnet.microsoft.com/download).
  Runs the tests first and stops if a test or a build step fails.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$out  = Join-Path $root 'publish\VDM'

# PowerShell doesn't stop by itself when a program like dotnet fails, so check the exit code.
function Assert-LastExit([string]$step) {
    if ($LASTEXITCODE -ne 0) { throw "$step failed (exit code $LASTEXITCODE). Build stopped." }
}

# Lets the tests run on a newer .NET when the .NET 8 runtime isn't installed.
$oldRollForward = $env:DOTNET_ROLL_FORWARD
if (-not $oldRollForward) { $env:DOTNET_ROLL_FORWARD = 'Major' }

Push-Location $root
try {
    dotnet test tests\Vdm.Core.Tests -c Release
    Assert-LastExit 'Tests'
    if (Get-Command node -ErrorAction SilentlyContinue) {
        node --test tests\extension
        Assert-LastExit 'Extension tests'
    } else { Write-Warning 'Node.js not found: the extension tests were skipped.' }
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    dotnet publish src\Vdm.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $out
    Assert-LastExit 'Publishing VDM.exe'
    dotnet publish src\Vdm.NativeHost -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:PublishTrimmed=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $out
    Assert-LastExit 'Publishing VDM.NativeHost.exe'
    Copy-Item extension (Join-Path $out 'extension') -Recurse -Force
    Copy-Item scripts\install.ps1, scripts\install.cmd, scripts\uninstall.ps1, README.md, LICENSE, THIRD-PARTY.md $out -Force
    Write-Host "Built into $out"
} finally {
    Pop-Location
    $env:DOTNET_ROLL_FORWARD = $oldRollForward
}
