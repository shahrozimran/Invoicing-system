[Setup]
AppId=FBRInvoicing.Windows
AppName=FBR Invoicing
AppVersion={#AppVersion}
AppPublisher=FBR Invoicing
DefaultDirName={localappdata}\Programs\FBR Invoicing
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
