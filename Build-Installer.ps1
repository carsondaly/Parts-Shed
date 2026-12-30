param(
    [switch] $SkipBuild
)

$ErrorActionPreference = 'Stop'
if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'Build.ps1')
}
$dist = Join-Path $PSScriptRoot 'dist'
if (-not (Test-Path -LiteralPath $dist -PathType Container)) {
    throw 'Run Build.ps1 first. The dist folder was not found.'
}
$dist = (Resolve-Path -LiteralPath $dist).ProviderPath
$required = @('FarmInventory.exe', 'FarmInventory.Api.exe', 'QRCoder.dll', 'Database.sql', 'Setup.ps1', 'Setup.cmd', 'README.md')
foreach ($name in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $dist $name) -PathType Leaf)) {
        throw "Run Build.ps1 first. dist\$name was not found."
    }
}
$exe = Join-Path $dist 'FarmInventory.exe'
$version = (Get-Item -LiteralPath $exe).VersionInfo.FileVersion
$display = (($version -split '\.') | Select-Object -First 3) -join '.'

$iscc = $null
$command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
if ($command) {
    $iscc = $command.Source
} else {
    $roots = @($env:ProgramFiles, ${env:ProgramFiles(x86)}, (Join-Path $env:LOCALAPPDATA 'Programs')) | Where-Object { $_ }
    $candidates = foreach ($root in $roots) {
        foreach ($folder in @('Inno Setup 6', 'Inno Setup 5')) {
            Join-Path $root (Join-Path $folder 'ISCC.exe')
        }
    }
    $iscc = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (-not $iscc) {
    throw 'Install Inno Setup 6 from https://jrsoftware.org/isdl.php, then run Build-Installer.ps1 again.'
}

$generated = Join-Path $PSScriptRoot 'installer\PartsShed.generated.iss'
$content = @"
#define MyAppVersion "$display"
#define PayloadDir "$dist"
#define OutputDir "$dist"
#include "PartsShed.iss"
"@
try {
    Set-Content -LiteralPath $generated -Value $content -Encoding ASCII
    & $iscc $generated
    if ($LASTEXITCODE -ne 0) {
        throw 'The Parts Shed installer did not build.'
    }
} finally {
    if (Test-Path -LiteralPath $generated) { Remove-Item -LiteralPath $generated -Force }
}
$installer = Join-Path $dist 'Parts-Shed-Windows-Setup.exe'
if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) {
    throw 'The Parts Shed installer file was not created.'
}
Write-Output $installer
