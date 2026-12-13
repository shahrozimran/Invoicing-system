[Setup]
AppId=FBRInvoicing.Windows
AppName=FBR Invoicing
AppVersion={#AppVersion}
AppPublisher=FBR Invoicing
DefaultDirName={localappdata}\Programs\FBR Invoicing
UsePreviousAppDir=yes
DefaultGroupName=FBR Invoicing
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDirectory}
OutputBaseFilename=FBR-Invoicing-Setup-{#AppVersion}-win-x64
SetupIconFile={#AppIcon}
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
CloseApplicationsFilter=FbrInvoicing.Desktop.exe
RestartApplications=no
UninstallDisplayIcon={app}\FbrInvoicing.Desktop.exe
VersionInfoVersion={#AppVersion}

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Excludes: "\Demo,\Demo\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#Payload}\Demo\Api-{#AppVersion}\*"; DestDir: "{app}\Demo\Api-{#AppVersion}"; Flags: onlyifdoesntexist recursesubdirs createallsubdirs
Source: "{#Payload}\Demo\PostgreSQL-17.12\*"; DestDir: "{app}\Demo\PostgreSQL-17.12"; Flags: onlyifdoesntexist recursesubdirs createallsubdirs

[Icons]
Name: "{group}\FBR Invoicing"; Filename: "{app}\FbrInvoicing.Desktop.exe"

[Run]
Filename: "{app}\FbrInvoicing.Desktop.exe"; Description: "Open FBR Invoicing"; Flags: nowait postinstall skipifsilent
Filename: "{app}\FbrInvoicing.Desktop.exe"; Flags: nowait runasoriginaluser; Check: AutomaticSetupRequested

[Code]
function OpenUpdateProcess(Access: LongWord; InheritHandle: Boolean; ProcessId: LongWord): LongWord;
  external 'OpenProcess@kernel32.dll stdcall';

function WaitForUpdateProcess(Handle: LongWord; Milliseconds: LongWord): LongWord;
  external 'WaitForSingleObject@kernel32.dll stdcall';

function CloseUpdateProcess(Handle: LongWord): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function InPlaceUpdateRequested(): Boolean;
begin
  Result := ExpandConstant('{param:FBRUpdate|0}') = '1';
end;

function BootstrapRequested(): Boolean;
begin
  Result := ExpandConstant('{param:FBRBootstrap|0}') = '1';
end;

function AutomaticSetupRequested(): Boolean;
begin
  Result := InPlaceUpdateRequested() or BootstrapRequested();
end;

function InitializeSetup(): Boolean;
var
  InstalledDir: String;
  RequestedDir: String;
  AppPid: Integer;
  AppHandle: LongWord;
begin
  Result := not AutomaticSetupRequested();
  if Result then
    exit;

  AppPid := StrToIntDef(ExpandConstant('{param:FBRWaitForPid|0}'), 0);
  if AppPid <= 0 then
    exit;

  RequestedDir := ExpandConstant('{param:DIR|}');
  if BootstrapRequested() then
  begin
    if InPlaceUpdateRequested() or (RequestedDir <> '') or
       RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\FBRInvoicing.Windows_is1') then
    begin
      Log('First-time setup requires the default folder and no existing registered installation.');
      exit;
    end;
  end
  else if (RequestedDir = '') or
     not RegQueryStringValue(HKCU,
       'Software\Microsoft\Windows\CurrentVersion\Uninstall\FBRInvoicing.Windows_is1',
       'InstallLocation', InstalledDir) or
     (CompareText(RemoveBackslash(InstalledDir), RemoveBackslash(RequestedDir)) <> 0) then
  begin
    Log('In-place update refused because the registered installation did not match the requested directory.');
    exit;
  end;

  { SYNCHRONIZE opens the process only for waiting. ERROR_INVALID_PARAMETER means it already exited. }
  AppHandle := OpenUpdateProcess($00100000, False, AppPid);
  if AppHandle = 0 then
    Result := DLLGetLastError = 87
  else
  begin
    try
      Result := WaitForUpdateProcess(AppHandle, 30000) = 0;
    finally
      CloseUpdateProcess(AppHandle);
    end;
  end;

  if not Result then
  begin
    Log('In-place update stopped because the application did not exit in time.');
    SuppressibleMsgBox('Close FBR Invoicing and try the update again.', mbError, MB_OK, IDOK);
  end;
end;
