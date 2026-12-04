; Inno Setup script for Unchudification's Setup.exe.
; Built by tools\publish.ps1, which passes the version and the published app folder:
;   ISCC.exe /DAppVersion=0.1.1 /DSourceDir=<folder> /DOutputDir=<folder> Unchudification.iss
;
; Installs for the current user only (no administrator prompt), into
; %LOCALAPPDATA%\Programs\Unchudification, the same folder the old PowerShell installer used,
; so it upgrades those installs in place.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #error Pass /DSourceDir=<published app folder> (tools\publish.ps1 does this).
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

#define AppName "Unchudification"
#define AppExe "Unchudification.exe"
#define RepoUrl "https://github.com/Cymouz/Unchudification"

[Setup]
; Never change AppId: Windows uses it to recognise upgrades and the uninstaller.
AppId={{DD7DDCE2-6084-4D3F-83EA-7B6C38EE2FDE}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=cymouz
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\{#AppName}
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 version 2004: needed for game audio capture and the camera APIs.
MinVersion=10.0.19041
SetupIconFile=..\..\Unchudification\Assets\Icons\app.ico
WizardSmallImageFile=wizard-small.bmp,wizard-small-2x.bmp
WizardStyle=modern
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
; Ask the running app to close (it is a single-instance tray app).
AppMutex=Local\Unchudification-SingleInstance
CloseApplications=yes
RestartApplications=no
Compression=lzma2/ultra64
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename={#AppName}-Setup-{#AppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Left behind by the old PowerShell installer.
Type: files; Name: "{app}\Install.cmd"
Type: files; Name: "{app}\Install.ps1"
Type: files; Name: "{app}\Uninstall.ps1"

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; The old PowerShell installer's Settings > Apps entry; this installer registers its own.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\Unchudification"; Flags: deletekey dontcreatekey
; "Start with Windows" is switched on inside the app; uninstalling removes it.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Unchudification"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\{#AppExe}"; Description: "Open {#AppName}"; Flags: nowait postinstall skipifsilent

[Code]
// Settings, game profiles and logs live in %LOCALAPPDATA%\Unchudification, outside the app
// folder. Keep them unless the user says otherwise, so a reinstall picks up where they left off.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\Unchudification');
    if DirExists(DataDir) and (not UninstallSilent) then
    begin
      if MsgBox('Also delete your settings and game setups?' + #13#10 + #13#10 +
                'Choose No to keep them in case you install Unchudification again.',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
    end;
  end;
end;
