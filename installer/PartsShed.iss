#ifndef MyAppVersion
  #define MyAppVersion "1.5.0"
#endif
#ifndef PayloadDir
  #define PayloadDir "..\dist"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{A7F3B0C2-5D64-4E2A-9C1B-3B7E6D4F8A21}
AppName=Parts Shed
AppVersion={#MyAppVersion}
AppVerName=Parts Shed {#MyAppVersion}
AppPublisher=Parts Shed
DefaultDirName={localappdata}\Programs\FarmPartsInventory
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir={#OutputDir}
OutputBaseFilename=Parts-Shed-Windows-Setup
SetupIconFile=..\assets\PartsShed.ico
UninstallDisplayIcon={app}\FarmInventory.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#PayloadDir}\FarmInventory.exe"; DestDir: "{tmp}\PartsShedPayload"; Flags: deleteafterinstall
Source: "{#PayloadDir}\QRCoder.dll"; DestDir: "{tmp}\PartsShedPayload"; Flags: deleteafterinstall
Source: "{#PayloadDir}\Database.sql"; DestDir: "{tmp}\PartsShedPayload"; Flags: deleteafterinstall
Source: "{#PayloadDir}\Setup.ps1"; DestDir: "{tmp}\PartsShedPayload"; Flags: deleteafterinstall
Source: "{#PayloadDir}\Setup.cmd"; DestDir: "{tmp}\PartsShedPayload"; Flags: deleteafterinstall
Source: "{#PayloadDir}\README.md"; DestDir: "{tmp}\PartsShedPayload"; Flags: deleteafterinstall

[Run]
Filename: "{app}\FarmInventory.exe"; Description: "Open Parts Shed"; Flags: nowait postinstall skipifsilent

[Code]
var
  ModePage: TInputOptionWizardPage;
  SqlPage: TInputQueryPage;

procedure InitializeWizard;
var
  Mode, Server: String;
begin
  Mode := Trim(ExpandConstant('{param:mode|}'));
  Server := Trim(ExpandConstant('{param:server|}'));
  ModePage := CreateInputOptionPage(wpSelectDir, 'Installation type',
    'Choose how this computer uses Parts Shed.',
    'Server: this computer stores the shared inventory and runs the SQL Server database. No server: this computer connects to a server computer on the local network.',
    True, False);
  ModePage.Add('Server - This computer stores the shared inventory');
  ModePage.Add('No server - Connect to a server computer');
  if (CompareText(Mode, 'viewer') = 0) or (CompareText(Mode, 'noserver') = 0) or (CompareText(Mode, 'no-server') = 0) then
  begin
    ModePage.Values[0] := False;
    ModePage.Values[1] := True;
  end
  else
  begin
    ModePage.Values[0] := True;
    ModePage.Values[1] := False;
  end;

  SqlPage := CreateInputQueryPage(ModePage.ID, 'SQL Server connection',
    'Which SQL Server instance should Parts Shed use?',
    'For Server, enter the local instance such as lpc:.\SQLEXPRESS. For No server, enter the server computer address such as tcp:FARM-OFFICE,51433.');
  SqlPage.Add('SQL Server instance or address:', False);
  if Server <> '' then
    SqlPage.Values[0] := Server
  else
    SqlPage.Values[0] := 'lpc:.\SQLEXPRESS';
end;

function GetMode(Param: String): String;
begin
  if ModePage.Values[1] then
    Result := 'Viewer'
  else
    Result := 'Primary';
end;

function GetServer(Param: String): String;
begin
  Result := Trim(SqlPage.Values[0]);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Server: String;
begin
  Result := True;
  if CurPageID = SqlPage.ID then
  begin
    Server := GetServer('');
    if Server = '' then
    begin
      MsgBox('Enter the SQL Server instance or address.', mbError, MB_OK);
      Result := False;
    end
    else if (GetMode('') = 'Viewer') and (CompareText(Server, 'lpc:.\SQLEXPRESS') = 0) then
    begin
      MsgBox('Enter the server computer address for No server mode, such as tcp:FARM-OFFICE,51433.', mbError, MB_OK);
      Result := False;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Parameters: String;
begin
  if CurStep = ssPostInstall then
  begin
    if GetServer('') = '' then
    begin
      MsgBox('Enter the SQL Server instance or address, then run the installer again.', mbError, MB_OK);
      Exit;
    end;
    Parameters := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\PartsShedPayload\Setup.ps1') +
      '" -Mode ' + GetMode('') + ' -Server "' + GetServer('') + '" -InstallDirectory "' + ExpandConstant('{app}') + '"';
    if ExpandConstant('{param:skipshortcut|}') = '1' then
      Parameters := Parameters + ' -SkipShortcut';
    if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Parameters, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      MsgBox('Could not start PowerShell to finish Parts Shed setup. Run Setup.cmd from the extracted setup bundle instead.', mbError, MB_OK);
    end
    else if ResultCode <> 0 then
    begin
      MsgBox('Parts Shed setup did not finish. Check the SQL Server instance and this Windows account, then run the installer again, or run Setup.cmd from the extracted setup bundle.', mbError, MB_OK);
    end;
  end;
end;
