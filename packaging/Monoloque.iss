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
Filename: "{app}\Monoloque.exe"; Parameters: "--updated"; WorkingDir: "{app}"; Flags: nowait runasoriginaluser; Check: IsMonoloqueUpdate

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Monoloque"; Flags: uninsdeletevalue

[Messages]
german.ReadyLabel1=Monoloque wird für dein Windows-Konto installiert. Windows fragt nach Administratorrechten, um ausgehende Netzwerkverbindungen der Diktierprozesse zu sperren.
english.ReadyLabel1=Monoloque installs for your Windows account. Windows requests administrator approval to block outbound network connections from the dictation processes.

[CustomMessages]
german.FirewallError=Die Windows-Firewallregel für Monoloque konnte nicht eingerichtet werden. Prüfe den Windows-Firewalldienst und bestätige die Administratorabfrage.
english.FirewallError=Setup could not create the Windows Firewall rule for Monoloque. Check the Windows Firewall service and approve the administrator prompt.
german.FirewallRemoveError=Die Firewallregel für die entfernte Monoloque.exe ist noch vorhanden. Sie kann in der Windows Defender Firewall mit erweiterter Sicherheit entfernt werden.
english.FirewallRemoveError=The firewall rule for the removed Monoloque.exe remains in place. You can remove it in Windows Defender Firewall with Advanced Security.
german.UpdateWaitError=Monoloque konnte vor der Aktualisierung nicht beendet werden. Starte die Aktualisierung erneut, wenn die App geschlossen ist.
english.UpdateWaitError=Monoloque has not closed. Start the update again once the app is closed.

[Code]
#if Arch == "arm64"
  #define LastRule 1
#else
  #define LastRule 4
#endif

var
  CurrentRule: Integer;
  RemoveRuleOnFailure: array[0..{#LastRule}] of Boolean;

function OpenProcessForWait(Access: Cardinal; InheritHandle: Integer; ProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Timeout: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseProcessHandle(Handle: THandle): Integer;
  external 'CloseHandle@kernel32.dll stdcall';

function IsMonoloqueUpdate: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:MONOLOQUEUPDATE|0}') = '1');
end;

function WaitForMonoloqueToExit: Boolean;
var
  Value: String;
  ProcessId: Int64;
  ProcessHandle: THandle;
begin
  Result := True;
  if not IsMonoloqueUpdate then Exit;
  Value := ExpandConstant('{param:MONOLOQUEPID|}');
  if Value = '' then Exit;

  Result := False;
  ProcessId := StrToInt64Def(Value, 0);
  if (ProcessId <= 0) or (ProcessId > 4294967295) then Exit;

  ProcessHandle := OpenProcessForWait($00100000, 0, Cardinal(ProcessId));
  if ProcessHandle = 0 then begin
    { ERROR_INVALID_PARAMETER means that the originating process already exited. }
    Result := DLLGetLastError = 87;
    Exit;
  end;
  try
    Result := WaitForSingleObject(ProcessHandle, 30000) = 0;
  finally
    CloseProcessHandle(ProcessHandle);
  end;
end;

function AppPath: String;
begin
  case CurrentRule of
    1: Result := ExpandConstant('{app}\engines\cpu\whisper-cli.exe');
    2: Result := ExpandConstant('{app}\engines\npu\whisper-cli.exe');
    3: Result := ExpandConstant('{app}\engines\vulkan\whisper-cli.exe');
    4: Result := ExpandConstant('{app}\engines\translation\llama-completion.exe');
  else
    Result := ExpandConstant('{app}\Monoloque.exe');
  end;
end;

function RuleName: String;
begin
  Result := 'Monoloque Offline (' + AppPath + ')';
end;

function HasRule(const RequireBlock: Boolean): Boolean;
var
  Policy, Rule: Variant;
  Enabled: Boolean;
  Direction, Action, Profiles, Protocol: Integer;
  RemoteAddresses, LocalAddresses, InterfaceTypes: String;
begin
  Result := False;
  try
    Policy := CreateOleObject('HNetCfg.FwPolicy2');
    Rule := Policy.Rules.Item(RuleName);
    if CompareText(Rule.ApplicationName, AppPath) <> 0 then Exit;
    if not RequireBlock then begin
      Result := True;
      Exit;
    end;
    Enabled := Rule.Enabled;
    Direction := Rule.Direction;
    Action := Rule.Action;
    Profiles := Rule.Profiles;
    Protocol := Rule.Protocol;
    RemoteAddresses := Rule.RemoteAddresses;
    LocalAddresses := Rule.LocalAddresses;
    InterfaceTypes := Rule.InterfaceTypes;
    Result := Enabled and (Direction = 2) and (Action = 0) and
      ((Profiles and 7) = 7) and (Protocol = 256) and
      (RemoteAddresses = '*') and (LocalAddresses = '*') and
      (CompareText(InterfaceTypes, 'All') = 0);
  except
    { A fresh installation has no matching rule. }
  end;
end;

function ConfigureRule(const Operation: String): Boolean;
var
  Netsh, Params, SystemDir: String;
  Code: Integer;
begin
  SystemDir := ExpandConstant('{sys}');
  Netsh := AddBackslash(SystemDir) + 'netsh.exe';
  Params := 'advfirewall firewall ' + Operation + ' rule name="' + RuleName +
    '" program="' + AppPath + '" dir=out';
  if Operation = 'set' then Params := Params + ' new';
  if Operation <> 'delete' then
    Params := Params + ' action=block enable=yes profile=any protocol=any localip=any remoteip=any interfacetype=any';
  if IsAdmin then
    Result := Exec(Netsh, Params, SystemDir, SW_HIDE, ewWaitUntilTerminated, Code)
  else
    Result := ShellExec('runas', Netsh, Params, SystemDir, SW_HIDE, ewWaitUntilTerminated, Code);
  Result := Result and (Code = 0);
  if not Result then
    Log(Format('Windows Firewall configuration failed (%d).', [Code]));
end;

function PrepareRule: String;
var
  Existed: Boolean;
begin
  Result := '';
  if HasRule(True) then Exit;
  if HasRule(False) then begin
    if ConfigureRule('set') and HasRule(True) then Exit;
    Result := CustomMessage('FirewallError');
    Exit;
  end;
  Existed := FileExists(AppPath);
  if ConfigureRule('add') then begin
    RemoveRuleOnFailure[CurrentRule] := RemoveRuleOnFailure[CurrentRule] or (not Existed);
    if HasRule(True) then Exit;
  end;
  Result := CustomMessage('FirewallError');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  I: Integer;
begin
  if not WaitForMonoloqueToExit then begin
    Result := CustomMessage('UpdateWaitError');
    Exit;
  end;
  for I := 0 to {#LastRule} do begin
    CurrentRule := I;
    Result := PrepareRule;
    if Result <> '' then Exit;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  I: Integer;
begin
  if CurStep = ssPostInstall then
    for I := 0 to {#LastRule} do RemoveRuleOnFailure[I] := False;
end;

procedure DeinitializeSetup;
var
  I: Integer;
begin
  for I := 0 to {#LastRule} do begin
    CurrentRule := I;
    if RemoveRuleOnFailure[I] and not FileExists(AppPath) then
      ConfigureRule('delete');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  I: Integer;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  for I := 0 to {#LastRule} do begin
    CurrentRule := I;
    { A locked executable may still exist until Windows restarts. }
    if not FileExists(AppPath) and HasRule(False) then
      if not ConfigureRule('delete') then
        SuppressibleMsgBox(CustomMessage('FirewallRemoveError'), mbInformation, MB_OK, IDOK);
  end;
end;
