$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$output = Join-Path $PSScriptRoot 'dist'
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$qrLibrary = Join-Path $packages 'qrcoder\1.10.0\lib\net40\QRCoder.dll'
if (-not (Test-Path -LiteralPath $qrLibrary -PathType Leaf)) {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    $dotnetPath = if ($dotnet) { $dotnet.Source } else { Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
    & $dotnetPath restore "$PSScriptRoot\BuildDependencies\DesktopPackages.csproj" --packages $packages --nologo
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $qrLibrary -PathType Leaf)) {
        throw 'Could not restore the desktop QR code dependency.'
    }
}
New-Item -ItemType Directory -Path $output -Force | Out-Null
& dotnet publish "$PSScriptRoot\Mobile\Server\FarmInventory.Api.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o $output --nologo
if ($LASTEXITCODE -ne 0) { throw 'Mobile inventory server build failed.' }
& $compiler /nologo /target:winexe /optimize+ "/out:$output\FarmInventory.exe" "/win32icon:$PSScriptRoot\assets\PartsShed.ico" "/resource:$PSScriptRoot\assets\shed.png,PartsShed.shed.png" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Data.dll /reference:System.Security.dll /reference:System.Net.Http.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:System.Runtime.Serialization.dll "/reference:$qrLibrary" "$PSScriptRoot\Inventory.cs" "$PSScriptRoot\MobilePairing.cs" "$PSScriptRoot\ServerDiscovery.cs" "$PSScriptRoot\WindowsUpdates.cs" "$PSScriptRoot\Mobile\Shared\PairingProfile.cs" "$PSScriptRoot\Mobile\Shared\ReleaseUpdates.cs"
if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }
Copy-Item -LiteralPath @("$PSScriptRoot\Setup.ps1", "$PSScriptRoot\Setup.cmd", "$PSScriptRoot\Database.sql") -Destination $output -Force
Copy-Item -LiteralPath "$PSScriptRoot\docs\windows.md" -Destination "$output\README.md" -Force
Copy-Item -LiteralPath $qrLibrary -Destination $output -Force
$bundle = Join-Path $output 'Parts-Shed-Windows-Setup.zip'
if (Test-Path -LiteralPath $bundle -PathType Leaf) { Remove-Item -LiteralPath $bundle -Force }
$bundleFiles = @('FarmInventory.exe', 'QRCoder.dll', 'Database.sql', 'Setup.ps1', 'Setup.cmd', 'README.md') | ForEach-Object { Join-Path $output $_ }
Compress-Archive -LiteralPath $bundleFiles -DestinationPath $bundle
Write-Output $output
