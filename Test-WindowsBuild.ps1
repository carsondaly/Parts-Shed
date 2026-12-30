param(
    [string] $ServerInstance = 'lpc:.\SQLEXPRESS',
    [string] $NoServerAddress = '',
    [switch] $SkipBuild,
    [switch] $KeepInstall
)

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
    throw 'Run this test on Windows with the .NET 10 SDK, Inno Setup 6, and SQL Server Express.'
}

$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$failures = New-Object System.Collections.Generic.List[string]

function Check([string] $name, [scriptblock] $test) {
    try {
        $ok = & $test
        if ($ok) {
            Write-Output ('PASS  ' + $name)
        } else {
            Write-Output ('FAIL  ' + $name)
            $script:failures.Add($name)
        }
    } catch {
        Write-Output ('FAIL  ' + $name + ' - ' + $_.Exception.Message)
        $script:failures.Add($name)
    }
}

function Get-LocalTcpAddress([string] $instance) {
    $value = $instance.Trim()
    if ($value -match '^tcp:') { return $value }
    $value = $value -replace '^(lpc|np):', ''
    $name = 'MSSQLSERVER'
    $slash = $value.LastIndexOf('\')
    if ($slash -ge 0 -and $slash -lt $value.Length - 1) {
        $name = $value.Substring($slash + 1).Trim()
    } elseif ($value.Length -gt 0 -and $value -notmatch '[\.\\]') {
        $name = $value
    }
    try {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
        $names = $base.OpenSubKey('SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL')
        if ($null -eq $names) { return '' }
        $id = $names.GetValue($name)
        if ($null -eq $id) { return '' }
        $tcp = $base.OpenSubKey("SOFTWARE\Microsoft\Microsoft SQL Server\$id\MSSQLServer\SuperSocketNetLib\Tcp\IPAll")
        if ($null -eq $tcp) { return '' }
        $port = [string]$tcp.GetValue('TcpPort')
        if ([string]::IsNullOrWhiteSpace($port)) { $port = [string]$tcp.GetValue('TcpDynamicPorts') }
        if ([string]::IsNullOrWhiteSpace($port)) { return '' }
        return "tcp:127.0.0.1,$($port.Trim())"
    } catch {
        return ''
    }
}

function Install-PartsShed([string] $installer, [string] $mode, [string] $server, [string] $directory) {
    $arguments = @(
        '/VERYSILENT',
        '/SUPPRESSMSGBOXES',
        '/NORESTART',
        "/MODE=$mode",
        "/SERVER=`"$server`"",
        "/DIR=`"$directory`"",
        '/SKIPSHORTCUT=1'
    )
    $process = Start-Process -FilePath $installer -ArgumentList $arguments -PassThru -Wait
    return $process.ExitCode
}

if (-not $SkipBuild) {
    Write-Output 'Building desktop app and update zip...'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Build.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'Build.ps1 failed.' }
    Write-Output 'Building installer...'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Build-Installer.ps1') -SkipBuild
    if ($LASTEXITCODE -ne 0) { throw 'Build-Installer.ps1 failed.' }
}

$installer = Join-Path $dist 'Parts-Shed-Windows-Setup.exe'
$zip = Join-Path $dist 'Parts-Shed-Windows-Setup.zip'
$appExe = Join-Path $dist 'FarmInventory.exe'
foreach ($file in @($installer, $zip, $appExe)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing build output: $file" }
}

if ([string]::IsNullOrWhiteSpace($NoServerAddress)) {
    $NoServerAddress = Get-LocalTcpAddress $ServerInstance
}
if ([string]::IsNullOrWhiteSpace($NoServerAddress)) {
    throw "Could not find a local TCP address for '$ServerInstance'. Enable TCP/IP on that SQL Server instance with a fixed port, or run this script with -NoServerAddress tcp:HOST,PORT."
}
Write-Output "Server mode SQL instance: $ServerInstance"
Write-Output "No server mode SQL address: $NoServerAddress"

$sourceVersion = [regex]::Match((Get-Content -LiteralPath (Join-Path $root 'Inventory.cs') -Raw), 'AssemblyVersion\("([^"]+)"\)').Groups[1].Value
$winDisplay = (($sourceVersion -split '\.') | Select-Object -First 3) -join '.'
$csproj = Get-Content -LiteralPath (Join-Path $root 'Mobile\App\FarmInventory.Mobile.csproj') -Raw
$androidDisplay = [regex]::Match($csproj, '<ApplicationDisplayVersion>([^<]+)').Groups[1].Value

Check 'Windows exe version matches Inventory.cs' { (Get-Item -LiteralPath $appExe).VersionInfo.FileVersion -eq $sourceVersion }
Check "Android display version matches Windows ($winDisplay)" { $androidDisplay -eq $winDisplay }

Add-Type -AssemblyName System.IO.Compression.FileSystem
Check 'Update zip has exactly the six bundle files' {
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try { $names = @($archive.Entries | ForEach-Object { $_.FullName }) } finally { $archive.Dispose() }
    $expected = @('FarmInventory.exe', 'QRCoder.dll', 'Database.sql', 'Setup.ps1', 'Setup.cmd', 'README.md')
    if ($names.Count -ne $expected.Count) { return $false }
    $sorted = $names | Sort-Object
    return (($sorted -join '|') -eq (($expected | Sort-Object) -join '|'))
}

$testDir = Join-Path $env:TEMP ('PartsShed-InstallerTest-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$installation = Join-Path $testDir 'installation.txt'
try {
    Check 'Server mode silent install succeeds' {
        $code = Install-PartsShed $installer 'Server' $ServerInstance $testDir
        if ($code -ne 0) { Write-Host "      installer exit code $code"; return $false }
        $true
    }
    Check 'Server mode writes Primary mode and server instance' {
        if (-not (Test-Path -LiteralPath $installation)) { Write-Host '      installation.txt was not created. Check SQL Server Express and the instance name.'; return $false }
        $lines = @(Get-Content -LiteralPath $installation)
        if ($lines.Count -lt 2) { return $false }
        return ($lines[0] -eq 'Primary' -and $lines[1] -eq $ServerInstance)
    }
    Check 'Server mode installs the app files' {
        (Test-Path -LiteralPath (Join-Path $testDir 'FarmInventory.exe') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $testDir 'QRCoder.dll') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $testDir 'FarmInventory.Api.exe') -PathType Leaf)
    }
    Check 'Server mode upgrades a running 64-bit mobile server' {
        $mobile = Join-Path $testDir 'FarmInventory.Api.exe'
        Copy-Item -LiteralPath "$env:WINDIR\System32\cmd.exe" -Destination $mobile -Force
        $process = Start-Process -FilePath $mobile -ArgumentList '/d /c ping -n 120 127.0.0.1 >nul' -WindowStyle Hidden -PassThru
        try {
            $code = Install-PartsShed $installer 'Server' $ServerInstance $testDir
            $builtMobile = Join-Path $dist 'FarmInventory.Api.exe'
            return ($code -eq 0 -and $process.HasExited -and
                (Get-FileHash -LiteralPath $mobile).Hash -eq (Get-FileHash -LiteralPath $builtMobile).Hash)
        } finally {
            if (!$process.HasExited) { Stop-Process -InputObject $process }
        }
    }

    Check 'No server mode silent install succeeds with the same installer' {
        $code = Install-PartsShed $installer 'NoServer' $NoServerAddress $testDir
        if ($code -ne 0) { Write-Host "      installer exit code $code"; return $false }
        $true
    }
    Check 'No server mode writes Viewer mode and server address' {
        if (-not (Test-Path -LiteralPath $installation)) { return $false }
        $lines = @(Get-Content -LiteralPath $installation)
        if ($lines.Count -lt 2) { return $false }
        return ($lines[0] -eq 'Viewer' -and $lines[1] -eq $NoServerAddress)
    }
    Check 'No server mode keeps the app files' {
        (Test-Path -LiteralPath (Join-Path $testDir 'FarmInventory.exe') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $testDir 'QRCoder.dll') -PathType Leaf)
    }
} finally {
    if (-not $KeepInstall) {
        $uninstaller = Join-Path $testDir 'unins000.exe'
        if (Test-Path -LiteralPath $uninstaller -PathType Leaf) {
            Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -Wait | Out-Null
        }
        if (Test-Path -LiteralPath $testDir) {
            Remove-Item -LiteralPath $testDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

Write-Output ''
if ($failures.Count -gt 0) {
    Write-Output ('FAILED: ' + ($failures -join '; '))
    exit 1
}
Write-Output 'All Windows installer checks passed.'
