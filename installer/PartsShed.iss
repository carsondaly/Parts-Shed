#ifndef MyAppVersion
  #define MyAppVersion "1.7.0"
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
Source: "{#PayloadDir}\Setup.ps1"; Flags: dontcopy
Source: "{#PayloadDir}\Database.sql"; Flags: dontcopy
Source: "{#PayloadDir}\FarmInventory.exe"; Flags: dontcopy
Source: "{#PayloadDir}\QRCoder.dll"; Flags: dontcopy
Source: "{#PayloadDir}\FarmInventory.Api.exe"; Flags: dontcopy

[Run]
Filename: "{app}\FarmInventory.exe"; Description: "Open Parts Shed"; Flags: nowait postinstall skipifsilent

[Code]
var
  ModePage: TInputOptionWizardPage;
  SqlPage: TInputQueryWizardPage;
  SqlTermsPage: TInputOptionWizardPage;
  SqlProgress: TOutputProgressWizardPage;

procedure OpenSqlTerms(Sender: TObject);
var
  ErrorCode: Integer;
begin
  if not ShellExec('open',
    'https://www.microsoft.com/content/dam/microsoft/usetm/documents/sql-server/sql-server-2022-developer-express-evaluation/retail-packaged/SQLServer2022_SQLServer2022DeveloperExpressEvaluation_English.pdf',
    '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode) then
    MsgBox('Open https://aka.ms/useterms in your browser to review the Microsoft license terms.', mbInformation, MB_OK);
end;

procedure InitializeWizard;
var
  Mode, Server: String;
  SavedConnection: TArrayOfString;
  TermsButton: TNewButton;
begin
  Mode := Trim(ExpandConstant('{param:mode|}'));
  Server := Trim(ExpandConstant('{param:server|}'));
  if LoadStringsFromFile(ExpandConstant('{localappdata}\Programs\FarmPartsInventory\installation.txt'), SavedConnection) and
    (GetArrayLength(SavedConnection) >= 2) then
  begin
    if Mode = '' then Mode := Trim(SavedConnection[0]);
    if Server = '' then Server := Trim(SavedConnection[1]);
  end;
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
  SqlTermsPage := CreateInputOptionPage(SqlPage.ID, 'SQL Server Express',
    'Install the database engine required by Parts Shed.',
    'Setup will download Microsoft SQL Server 2022 Express. An internet connection and Windows administrator approval are required.',
    False, False);
  SqlTermsPage.Add('I accept the Microsoft SQL Server 2022 Express license terms.');
  SqlTermsPage.Values[0] := ExpandConstant('{param:acceptsqlserverlicenseterms|}') = '1';
  TermsButton := TNewButton.Create(SqlTermsPage);
  TermsButton.Parent := SqlTermsPage.Surface;
  TermsButton.Top := SqlTermsPage.CheckListBox.Top + ScaleY(45);
  TermsButton.Width := ScaleX(210);
  TermsButton.Caption := 'View Microsoft license terms';
  TermsButton.OnClick := @OpenSqlTerms;
  SqlProgress := CreateOutputProgressPage('Installing SQL Server Express',
    'Setup is downloading and installing the database engine.');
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

function NeedsSqlExpress: Boolean;
begin
  Result := (GetMode('') = 'Primary') and (CompareText(GetServer(''), 'lpc:.\SQLEXPRESS') = 0) and
    not RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\MSSQL$SQLEXPRESS');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = SqlTermsPage.ID) and (WizardSilent or not NeedsSqlExpress);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Server: String;
begin
  Result := True;
  if (CurPageID = SqlTermsPage.ID) and not SqlTermsPage.Values[0] then
  begin
    MsgBox('Accept the Microsoft license terms to install SQL Server Express, or go back and choose an existing SQL Server instance.', mbInformation, MB_OK);
    Result := False;
    Exit;
  end;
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

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  Parameters, ResultPath: String;
  Details: TArrayOfString;
  InstallingSql: Boolean;
begin
  Result := '';
  if GetServer('') = '' then
  begin
    Result := 'Enter the SQL Server instance or address before continuing.';
    Exit;
  end;
  InstallingSql := NeedsSqlExpress;
  if InstallingSql and not SqlTermsPage.Values[0] then
  begin
    Result := 'SQL Server Express is required. Review and accept the Microsoft license terms in interactive setup, or use /ACCEPTSQLSERVERLICENSETERMS=1 after accepting them for a silent install.';
    Exit;
  end;
  if InstallingSql and not WizardSilent then
  begin
    SqlProgress.SetText('Installing Microsoft SQL Server Express', 'Approve the Windows administrator prompt when it appears.');
    SqlProgress.Show;
  end;
  try
   try
    ExtractTemporaryFile('Setup.ps1');
    ExtractTemporaryFile('Database.sql');
    ExtractTemporaryFile('FarmInventory.exe');
    ExtractTemporaryFile('QRCoder.dll');
    if GetMode('') = 'Primary' then
      ExtractTemporaryFile('FarmInventory.Api.exe');
    ResultPath := ExpandConstant('{tmp}\PartsShedSetupResult.txt');
    Parameters := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\Setup.ps1') +
      '" -Mode ' + GetMode('') + ' -Server "' + GetServer('') + '" -InstallDirectory "' + ExpandConstant('{app}') +
      '" -ResultPath "' + ResultPath + '"';
    if ExpandConstant('{param:skipshortcut|}') = '1' then
      Parameters := Parameters + ' -SkipShortcut';
    if SqlTermsPage.Values[0] then
      Parameters := Parameters + ' -AcceptSqlServerLicenseTerms';
    if not Exec(ExpandConstant('{sysnative}\WindowsPowerShell\v1.0\powershell.exe'), Parameters, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      Result := 'Could not start Windows PowerShell to install Parts Shed.';
    end
    else if LoadStringsFromFile(ResultPath, Details) and (GetArrayLength(Details) > 0) then
    begin
      Log(Details[0]);
      if ResultCode <> 0 then
        Result := Details[0]
      else if not WizardSilent then
        MsgBox(Details[0], mbInformation, MB_OK);
    end
    else if ResultCode <> 0 then
    begin
      Result := 'Parts Shed setup exited before it could report a reason. Windows PowerShell exit code: ' + IntToStr(ResultCode) + '.';
    end;
   except
     Result := GetExceptionMessage;
   end;
  finally
    if InstallingSql and not WizardSilent then
      SqlProgress.Hide;
  end;
end;
