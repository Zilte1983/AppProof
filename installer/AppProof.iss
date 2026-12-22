; Inno Setup Script voor AppProof (slimme Windows-installer naar Program Files met .NET 10 detectie & optionele data-opruiming bij uninstall)
; Bouwen via release-script:
;   pwsh -File scripts\build-release.ps1
; Of handmatig (nadat dotnet publish is gedraaid):
;   iscc /DMyAppVersion=1.2.1 installer\AppProof.iss

#ifndef MyAppName
  #define MyAppName "AppProof"
#endif
#ifndef MyAppVersion
  #define MyAppVersion "1.2.1"
#endif
#ifndef MyAppPublisher
  #define MyAppPublisher "Zilte"
#endif
#ifndef MyAppExeName
  #define MyAppExeName "AppProof.exe"
#endif
#ifndef PublishDir
  #define PublishDir "..\src\AppProof\bin\Release\net10.0-windows10.0.19041.0\win-x64\publish"
#endif
#ifndef OutputDirPath
  #define OutputDirPath "Output"
#endif

[Setup]
AppId={{8E9B7D1A-4C32-4F55-9A14-7D6C8A20B5F1}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/Zilte1983/AppProof
AppSupportURL=https://github.com/Zilte1983/AppProof/issues
AppUpdatesURL=https://github.com/Zilte1983/AppProof/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
PrivilegesRequired=admin
DisableProgramGroupPage=yes
CloseApplications=yes
OutputDir={#OutputDirPath}
OutputBaseFilename=AppProof-Setup-{#MyAppVersion}-x64
SetupIconFile=..\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "dutch"; MessagesFile: "compiler:Languages\Dutch.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
dutch.InstallDotNetTask=Installeer .NET 10 Desktop Runtime (x64) automatisch via WinGet (vereist)
english.InstallDotNetTask=Install .NET 10 Desktop Runtime (x64) automatically via WinGet (required)
dutch.DotNetRuntimeGroup=Vereiste onderdelen (.NET 10 Desktop Runtime ontbreekt):
english.DotNetRuntimeGroup=Required components (.NET 10 Desktop Runtime not detected):
dutch.DotNetInstallingStatus=.NET 10 Desktop Runtime (x64) wordt geïnstalleerd via WinGet...
english.DotNetInstallingStatus=Installing .NET 10 Desktop Runtime (x64) via WinGet...
dutch.DotNetInstallFailed=Automatische installatie van .NET 10 Desktop Runtime (x64) via WinGet is niet gelukt.%n%nWil je nu de officiële Microsoft-downloadpagina openen om deze handmatig te installeren?
english.DotNetInstallFailed=Automatic installation of .NET 10 Desktop Runtime (x64) via WinGet did not complete.%n%nWould you like to open the official Microsoft download page to install it manually?
dutch.UninstallRemoveUserDataPrompt=Wil je ook je AppProof-instellingen en updategeschiedenis (%%AppData%%\AppProof) verwijderen?%n%nKies 'Nee' om je instellingen en geschiedenis te bewaren voor een latere herinstallatie.
english.UninstallRemoveUserDataPrompt=Do you also want to remove your AppProof settings and update history (%%AppData%%\AppProof)?%n%nChoose 'No' to keep your settings and history for a future reinstall.

[Tasks]
Name: "installdotnet"; Description: "{cm:InstallDotNetTask}"; GroupDescription: "{cm:DotNetRuntimeGroup}"; Check: NeedsDotNet10DesktopRuntime
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
function HasDotNet10InRegistryRoot(RootKey: Integer): Boolean;
var
  SubKey: String;
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  SubKey := 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App';
  if RegGetValueNames(RootKey, SubKey, Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Pos('10.', Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function HasDotNet10InProgramFiles(): Boolean;
var
  BaseDir: String;
  FindRec: TFindRec;
begin
  Result := False;
  BaseDir := ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App');
  if FindFirst(BaseDir + '\10.*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function IsDotNet10DesktopRuntimeInstalled(): Boolean;
begin
  Result := HasDotNet10InRegistryRoot(HKLM32)
    or HasDotNet10InRegistryRoot(HKLM64)
    or HasDotNet10InProgramFiles();
end;

function NeedsDotNet10DesktopRuntime(): Boolean;
begin
  Result := not IsDotNet10DesktopRuntimeInstalled();
end;

function HasCommandLineSwitch(const SwitchName: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if CompareText(ParamStr(I), SwitchName) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  ErrorCode: Integer;
begin
  Result := '';

  if NeedsDotNet10DesktopRuntime() and WizardIsTaskSelected('installdotnet') then
  begin
    WizardForm.StatusLabel.Caption := ExpandConstant('{cm:DotNetInstallingStatus}');
    if Exec(
      'winget.exe',
      'install --id Microsoft.DotNet.DesktopRuntime.10 --exact --accept-package-agreements --accept-source-agreements',
      '',
      SW_SHOWNORMAL,
      ewWaitUntilTerminated,
      ResultCode) then
    begin
      if IsDotNet10DesktopRuntimeInstalled() then
      begin
        Exit;
      end;
    end;

    if (not WizardSilent) and (not IsDotNet10DesktopRuntimeInstalled()) then
    begin
      if MsgBox(ExpandConstant('{cm:DotNetInstallFailed}'), mbConfirmation, MB_YESNO) = IDYES then
      begin
        ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/10.0', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
      end;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  AppExePath: String;
  CleanupParam: String;
  ResultCode: Integer;
  RemoveUserData: Boolean;
begin
  if CurUninstallStep = usUninstall then
  begin
    AppExePath := ExpandConstant('{app}\{#MyAppExeName}');
    if FileExists(AppExePath) then
    begin
      if UninstallSilent then
      begin
        RemoveUserData := HasCommandLineSwitch('/PURGE');
      end
      else
      begin
        RemoveUserData := MsgBox(
          ExpandConstant('{cm:UninstallRemoveUserDataPrompt}'),
          mbConfirmation,
          MB_YESNO or MB_DEFBUTTON2) = IDYES;
      end;

      if RemoveUserData then
      begin
        CleanupParam := '--cleanup';
      end
      else
      begin
        CleanupParam := '--cleanup-keep-data';
      end;

      Exec(AppExePath, CleanupParam, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    end;
  end;
end;
