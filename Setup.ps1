param(
    [ValidateSet('Primary', 'Viewer')] [string] $Mode,
    [string] $Server,
    [string] $InstallDirectory = (Join-Path $env:LOCALAPPDATA 'Programs\FarmPartsInventory'),
    [switch] $SkipShortcut,
    [int] $WaitForProcessId,
    [string] $ResultPath
)

$ErrorActionPreference = 'Stop'
$initialMode = 'Primary'
$initialServer = 'lpc:.\SQLEXPRESS'
if ($WaitForProcessId) {
    $runningApp = Get-Process -Id $WaitForProcessId -ErrorAction SilentlyContinue
    if ($runningApp -and -not $runningApp.WaitForExit(15000)) {
        Add-Type -AssemblyName System.Windows.Forms
        [void][Windows.Forms.MessageBox]::Show('Close Parts Shed, then run Setup again.', 'Parts Shed Setup')
        return
    }
    if ($env:FARM_INVENTORY_UPDATE_MODE -in @('Primary', 'Viewer')) { $initialMode = $env:FARM_INVENTORY_UPDATE_MODE }
    if ($env:FARM_INVENTORY_UPDATE_SERVER) { $initialServer = $env:FARM_INVENTORY_UPDATE_SERVER }
    if ($env:FARM_INVENTORY_UPDATE_DIRECTORY) { $InstallDirectory = $env:FARM_INVENTORY_UPDATE_DIRECTORY }
}

function Install-Inventory([string] $installMode, [string] $instance) {
    if ([string]::IsNullOrWhiteSpace($instance)) { throw 'Enter a SQL Server instance.' }
    $source = Join-Path $PSScriptRoot 'FarmInventory.exe'
    $qrLibrary = Join-Path $PSScriptRoot 'QRCoder.dll'
    if (-not (Test-Path -LiteralPath $source -PathType Leaf) -or -not (Test-Path -LiteralPath $qrLibrary -PathType Leaf)) {
        throw 'Run Build.ps1, then open Setup.cmd in the dist folder.'
    }
    $target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallDirectory)
    $appExecutable = Join-Path $target 'FarmInventory.exe'
    $runningApp = Get-Process FarmInventory -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $appExecutable }
    if ($runningApp) { throw 'Close the Parts Shed desktop app, then run the installer again.' }
    if ($installMode -eq 'Primary' -and $instance -eq 'lpc:.\SQLEXPRESS') {
        $express = Get-Service -Name 'MSSQL$SQLEXPRESS' -ErrorAction SilentlyContinue
        if (!$express) { throw 'The default SQLEXPRESS instance is missing. Install SQL Server Express or enter the name of an existing local SQL Server instance.' }
        if ($express.Status -ne 'Running') { throw 'The SQL Server (SQLEXPRESS) service is stopped. Start it in Windows Services and run setup again.' }
    }
    $options = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    $options['Data Source'] = $instance
    $options['Initial Catalog'] = if ($installMode -eq 'Primary') { 'master' } else { 'FarmInventory' }
    $options['Integrated Security'] = $true
    $options['Connect Timeout'] = 5
    $connection = New-Object System.Data.SqlClient.SqlConnection $options.ConnectionString
    try {
        try { $connection.Open() }
        catch { throw "Could not connect to SQL Server instance '$instance'. $($_.Exception.GetBaseException().Message)" }
        $command = $connection.CreateCommand()
        try {
            if ($installMode -eq 'Primary') {
                $schema = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Database.sql') -Raw
                foreach ($batch in ($schema -split '(?im)^\s*GO\s*$')) {
                    if ([string]::IsNullOrWhiteSpace($batch)) { continue }
                    $command.CommandText = $batch
                    [void]$command.ExecuteNonQuery()
                }
            }
            $command.CommandText = 'SELECT TOP (0) Id, IsConsumable, Barcode, IsArchived FROM dbo.Part; SELECT TOP (0) Id, IsArchived FROM dbo.Equipment; SELECT TOP (0) PartId FROM dbo.Fitment; SELECT TOP (0) Id FROM dbo.Movement;'
            [void]$command.ExecuteNonQuery()
        } finally { $command.Dispose() }
    } finally { $connection.Dispose() }

    New-Item -ItemType Directory -Path $InstallDirectory -Force | Out-Null
    Copy-Item -LiteralPath @($source, $qrLibrary) -Destination $InstallDirectory -Force
    $installedPath = (Resolve-Path -LiteralPath $InstallDirectory).ProviderPath
    $mobileSource = Join-Path $PSScriptRoot 'FarmInventory.Api.exe'
    $mobileExecutable = Join-Path $installedPath 'FarmInventory.Api.exe'
    if (Test-Path -LiteralPath $mobileSource -PathType Leaf) {
        foreach ($process in @(Get-Process FarmInventory.Api -ErrorAction SilentlyContinue)) {
            if ($process.Path -eq $mobileExecutable) {
                Stop-Process -InputObject $process
                if (-not $process.WaitForExit(10000)) { throw 'The Parts Shed mobile server did not stop. Restart Windows and run setup again.' }
            }
        }
        Copy-Item -LiteralPath $mobileSource -Destination $mobileExecutable -Force
    }
    [IO.File]::WriteAllLines((Join-Path $installedPath 'installation.txt'), [string[]]@($installMode, $instance))
    if (-not $SkipShortcut) {
        $programs = [Environment]::GetFolderPath('Programs')
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut((Join-Path $programs 'Parts Shed.lnk'))
        $shortcut.TargetPath = Join-Path $installedPath 'FarmInventory.exe'
        $shortcut.IconLocation = $shortcut.TargetPath + ',0'
        $shortcut.WorkingDirectory = $installedPath
        $shortcut.Save()
        $startupPath = Join-Path ([Environment]::GetFolderPath('Startup')) 'Parts Shed Mobile Server.lnk'
        if ($installMode -eq 'Primary' -and (Test-Path -LiteralPath $mobileExecutable -PathType Leaf)) {
            $startup = $shell.CreateShortcut($startupPath)
            $startup.TargetPath = $mobileExecutable
            $startup.Arguments = '--managed'
            $startup.WorkingDirectory = $installedPath
            $startup.WindowStyle = 7
            $startup.Save()

            $firewallProgram = $mobileExecutable.Replace("'", "''")
            $firewallScript = @'
$ErrorActionPreference = 'Stop'
$rule = Get-NetFirewallRule -Name PartsShedMobileServer -ErrorAction SilentlyContinue
$parameters = @{
    Program = '__PARTS_SHED_EXECUTABLE__'
    Direction = 'Inbound'
    Action = 'Allow'
    Protocol = 'TCP'
    LocalPort = 5443
    RemoteAddress = 'LocalSubnet'
    Profile = @('Private', 'Domain')
    Enabled = 'True'
}
if ($rule) { Set-NetFirewallRule -Name PartsShedMobileServer @parameters }
else { New-NetFirewallRule -Name PartsShedMobileServer -DisplayName 'Parts Shed Mobile Server' @parameters | Out-Null }
'@
            $firewallScript = $firewallScript.Replace('__PARTS_SHED_EXECUTABLE__', $firewallProgram)
            $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($firewallScript))
            try {
                $firewall = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Verb RunAs -WindowStyle Hidden -Wait -PassThru -ArgumentList @(
                    '-NoProfile', '-EncodedCommand', $encoded)
                if ($firewall.ExitCode -ne 0) { throw "Windows Firewall setup exited with code $($firewall.ExitCode)." }
            } catch {
                $warning = 'Parts Shed was installed. Windows did not grant access to configure the firewall for phone pairing. Run setup again and approve the administrator prompt to allow phones to connect.'
                if ($ResultPath) { Set-Content -LiteralPath $ResultPath -Value $warning -Encoding UTF8 }
                Write-Warning "$warning $($_.Exception.Message)"
            }
            Start-Process -FilePath $mobileExecutable -ArgumentList '--managed' -WindowStyle Hidden
        } elseif (Test-Path -LiteralPath $startupPath -PathType Leaf) {
            $startup = $shell.CreateShortcut($startupPath)
            if ($startup.TargetPath -eq $mobileExecutable) {
                Remove-Item -LiteralPath $startupPath
                foreach ($process in @(Get-Process FarmInventory.Api -ErrorAction SilentlyContinue)) {
                    if ($process.Path -eq $mobileExecutable) { Stop-Process -InputObject $process }
                }
            }
        }
        $previousPath = Join-Path $programs 'Farm Parts Inventory.lnk'
        if (Test-Path -LiteralPath $previousPath -PathType Leaf) {
            $previous = $shell.CreateShortcut($previousPath)
            if ($previous.TargetPath -eq $shortcut.TargetPath) { Remove-Item -LiteralPath $previousPath }
        }
    }
}

if ($Mode) {
    try { Install-Inventory $Mode $Server }
    catch {
        if ($ResultPath) {
            $reason = $_.Exception.Message -replace '[\r\n]+', ' '
            Set-Content -LiteralPath $ResultPath -Value $reason -Encoding UTF8
        }
        throw
    }
    return
}

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$form = New-Object Windows.Forms.Form
$form.Text = 'Parts Shed Setup'
$form.ClientSize = New-Object Drawing.Size(530, 260)
$form.StartPosition = 'CenterScreen'
$form.FormBorderStyle = 'FixedDialog'
$form.MaximizeBox = $false
$form.Font = New-Object Drawing.Font('Segoe UI', 10)
$layout = New-Object Windows.Forms.FlowLayoutPanel
$layout.Dock = 'Fill'
$layout.FlowDirection = 'TopDown'
$layout.WrapContents = $false
$layout.Padding = New-Object Windows.Forms.Padding(16)
$form.Controls.Add($layout)

$primary = New-Object Windows.Forms.RadioButton
$primary.Text = 'Server - This computer stores the shared inventory'
$primary.AutoSize = $true
$primary.Checked = $initialMode -eq 'Primary'
$viewer = New-Object Windows.Forms.RadioButton
$viewer.Text = 'No server - Connect to a server computer'
$viewer.AutoSize = $true
$viewer.Checked = $initialMode -eq 'Viewer'
$label = New-Object Windows.Forms.Label
$label.Text = 'SQL Server instance'
$label.AutoSize = $true
$label.Margin = New-Object Windows.Forms.Padding(3, 14, 3, 3)
$serverInput = New-Object Windows.Forms.TextBox
$serverInput.Width = 460
$serverInput.Text = $initialServer
$hint = New-Object Windows.Forms.Label
$hint.Width = 460
$hint.Height = 42
$primaryHint = 'Install SQL Server Express first. Use a Windows account that can create the database.'
$viewerHint = 'Enter the server computer address and instance, or its TCP address and port.'
$hint.Text = if ($viewer.Checked) { $viewerHint } else { $primaryHint }
$viewer.Add_CheckedChanged({
    if ($viewer.Checked) {
        $serverInput.Text = ''
        $hint.Text = $viewerHint
    } else {
        $serverInput.Text = 'lpc:.\SQLEXPRESS'
        $hint.Text = $primaryHint
    }
})
$install = New-Object Windows.Forms.Button
$install.Text = 'Install'
$install.AutoSize = $true
$form.AcceptButton = $install
$install.Add_Click({
    $form.UseWaitCursor = $true
    $install.Enabled = $false
    try {
        $installMode = if ($primary.Checked) { 'Primary' } else { 'Viewer' }
        Install-Inventory $installMode $serverInput.Text.Trim()
        [void][Windows.Forms.MessageBox]::Show($form, 'Open Parts Shed from the Start menu.', $form.Text)
        $form.Close()
    } catch {
        [void][Windows.Forms.MessageBox]::Show($form, $_.Exception.Message, $form.Text, 'OK', 'Error')
    } finally {
        $form.UseWaitCursor = $false
        $install.Enabled = $true
    }
})
$layout.Controls.AddRange(@($primary, $viewer, $label, $serverInput, $hint, $install))
[void]$form.ShowDialog()
