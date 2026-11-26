#define ProductName "Monoloque"
#if Arch == "arm64"
  #define AllowedArch "arm64"
#else
  #define AllowedArch "x64os"
#endif

[Setup]
AppId={{45B709E9-6FCF-4EB4-A40D-11D45A777D1B}
AppName={#ProductName}
AppVersion={#AppSemVer}
AppPublisher=Monoloque
DefaultDirName={localappdata}\Programs\Monoloque
DefaultGroupName=Monoloque
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed={#AllowedArch}
ArchitecturesInstallIn64BitMode={#AllowedArch}
MinVersion=10.0.26100
OutputDir={#OutputPath}
OutputBaseFilename=Monoloque-{#AppSemVer}-win-{#Arch}-setup
VersionInfoVersion={#FileVersion}
VersionInfoProductTextVersion={#AppSemVer}
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\Monoloque\Monoloque.ico
UninstallDisplayIcon={app}\Monoloque.exe
CloseApplications=yes
RestartApplications=no
LicenseFile={#PublishPath}\LICENSE-Foundry-Core.txt

[Languages]
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#PublishPath}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Monoloque"; Filename: "{app}\Monoloque.exe"

[Run]
Filename: "{app}\Monoloque.exe"; Description: "{cm:LaunchProgram,Monoloque}"; Flags: nowait postinstall skipifsilent

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Monoloque"; Flags: uninsdeletevalue
