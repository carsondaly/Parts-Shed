param(
    [ValidateRange(1024, 65535)] [int] $Port = 5086,
    [string] $SqlServer = 'lpc:.\SQLEXPRESS',
    [switch] $EnableEditing
)

$ErrorActionPreference = 'Stop'
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
$dotnetPath = if ($dotnet) { $dotnet.Source } else { Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
if (-not (Test-Path -LiteralPath $dotnetPath)) { throw 'Install the .NET 10 SDK before starting the server.' }
$project = Join-Path $PSScriptRoot 'Server\FarmInventory.Api.csproj'
Push-Location -LiteralPath $PSScriptRoot
try {
    & $dotnetPath build $project --nologo
    if ($LASTEXITCODE -ne 0) { throw 'The inventory API did not build.' }
} finally { Pop-Location }

function New-AccessKey {
    $bytes = [byte[]]::new(32)
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    [Convert]::ToBase64String($bytes)
}

$start = New-Object Diagnostics.ProcessStartInfo
$start.FileName = (Join-Path $PSScriptRoot 'Server\bin\Debug\net10.0\FarmInventory.Api.exe')
$start.UseShellExecute = $false
$start.EnvironmentVariables['ASPNETCORE_ENVIRONMENT'] = 'Development'
$start.EnvironmentVariables['ASPNETCORE_URLS'] = "http://127.0.0.1:$Port"
$start.EnvironmentVariables['Inventory__AllowLoopbackHttp'] = 'true'
$start.EnvironmentVariables['Inventory__PairingAddress'] = "http://10.0.2.2:$Port"
$start.EnvironmentVariables['Inventory__SqlServer'] = $SqlServer
$start.EnvironmentVariables['Inventory__AccessKey'] = New-AccessKey
$start.EnvironmentVariables.Remove('Inventory__EditKey')
if ($EnableEditing) { $start.EnvironmentVariables['Inventory__EditKey'] = New-AccessKey }

Write-Host "Android emulator address: http://10.0.2.2:$Port"
Write-Host ('Viewer key: ' + $start.EnvironmentVariables['Inventory__AccessKey'])
if ($EnableEditing) { Write-Host ('Editor key: ' + $start.EnvironmentVariables['Inventory__EditKey']) }
Write-Host 'Use these keys only for this emulator session. Press Ctrl+C to stop the server.'
$server = [Diagnostics.Process]::Start($start)
try {
    $server.WaitForExit()
    if ($server.ExitCode -ne 0) { throw "The inventory server exited with code $($server.ExitCode)." }
} finally {
    if (-not $server.HasExited) { $server.Kill() }
    $server.Dispose()
}
