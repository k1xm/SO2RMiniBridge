; Build via Build-Release.ps1. AppId is permanent across releases and scopes.
#ifndef AppVersion
  #error AppVersion must be supplied by the release script
#endif
#ifndef PayloadDir
  #error PayloadDir must be supplied by the release script
#endif
#define ProductName "SO2R Mini Bridge"
#define ProductId "{9DFE4B7D-2B23-40FC-B9F1-3BF0AC1A5768}"
#define UninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\" + ProductId + "_is1"

[Setup]
AppId={{9DFE4B7D-2B23-40FC-B9F1-3BF0AC1A5768}
AppName={#ProductName}
AppVersion={#AppVersion}
AppPublisher=Paul Young, K1XM
DefaultDirName={autopf}\SO2RMiniBridge
DefaultGroupName={#ProductName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog commandline
UsePreviousPrivileges=yes
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0
OutputBaseFilename=SO2RMiniBridge-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\Panel\Assets\app.ico
WizardSmallImageFile=WizardSmall.bmp
WizardImageFile=WizardLarge.bmp
UninstallDisplayIcon={app}\SO2RMiniPanel.exe
AppMutex=Global\SO2RMiniBridge.SingleInstance
CloseApplications=no
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no
SetupLogging=yes
#ifdef OfficialSigning
SignTool=SO2RMiniOfficial
SignedUninstaller=yes
#else
SignedUninstaller=no
#endif

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked

[InstallDelete]
; Remove the obsolete separate HTML guide on upgrade.
Type: files; Name: "{app}\Docs\UserGuide.html"
; Remove symbols installed by older versions, only within our application directory.
Type: files; Name: "{app}\libSkiaSharp.pdb"
Type: files; Name: "{app}\libHarfBuzzSharp.pdb"
Type: files; Name: "{app}\SO2RMiniPanel.pdb"
Type: files; Name: "{app}\SO2RMiniBridge.Core.pdb"

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\SO2R Mini Bridge"; Filename: "{app}\SO2RMiniPanel.exe"; WorkingDir: "{app}"
Name: "{group}\User Guide"; Filename: "{app}\Docs\SO2R-Mini-User-Manual.pdf"
Name: "{group}\Changelog"; Filename: "{app}\Docs\Changelog.html"
Name: "{autodesktop}\SO2R Mini Bridge"; Filename: "{app}\SO2RMiniPanel.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Code]
const
  RuntimeUrl = 'https://dotnet.microsoft.com/en-us/download/dotnet/10.0';
  DotNetKey = 'SOFTWARE\dotnet\Setup\InstalledVersions\x64';

function HasRuntimeAt(Root: String): Boolean;
var
  Entry: TFindRec;
  Patch: String;
  I: Integer;
  Numeric: Boolean;
  FrameworkDir: String;
begin
  Result := False;
  if Root = '' then Exit;
  Root := AddBackslash(Root);
  if not FileExists(Root + 'dotnet.exe') then Exit;
  FrameworkDir := Root + 'shared\Microsoft.NETCore.App\';
  if FindFirst(FrameworkDir + '10.0.*', Entry) then
  begin
    try
      repeat
        if ((Entry.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and
           (Copy(Entry.Name, 1, 5) = '10.0.') then
        begin
          { Only stable 10.0 patch versions, not preview or x86 runtimes. }
          Patch := Copy(Entry.Name, 6, Length(Entry.Name));
          Numeric := Length(Patch) > 0;
          for I := 1 to Length(Patch) do
            if (Patch[I] < '0') or (Patch[I] > '9') then Numeric := False;
          if Numeric and
             FileExists(FrameworkDir + Entry.Name + '\coreclr.dll') and
             FileExists(FrameworkDir + Entry.Name + '\Microsoft.NETCore.App.deps.json') then
          begin
            Result := True;
            Break;
          end;
        end;
      until not FindNext(Entry);
    finally
      FindClose(Entry);
    end;
  end;
end;

function HasDotNet10(): Boolean;
var
  Root: String;
begin
  { The apphost uses the registered x64 location, otherwise Program Files. }
  if RegQueryStringValue(HKLM32, DotNetKey, 'InstallLocation', Root) then
    Result := HasRuntimeAt(Root)
  else
    Result := HasRuntimeAt(ExpandConstant('{commonpf64}\dotnet'));
  Log('Shared x64 .NET 10 runtime present: ' + IntToStr(Ord(Result)));
end;

function CheckRuntime(): Boolean;
var
  ErrorCode: Integer;
begin
  Result := HasDotNet10();
  if Result then Exit;
  if WizardSilent then
  begin
    Log('Missing prerequisite: install Microsoft .NET Runtime 10.0 (x64) from ' + RuntimeUrl);
    Exit;
  end;
  if MsgBox('SO2R Mini Bridge requires Microsoft .NET Runtime 10.0 (x64).' + #13#10#13#10 +
    'Open the Microsoft download page? Select .NET Runtime (not SDK), Windows x64 Installer, and install the latest 10.0 patch. Then return here.',
    mbConfirmation, MB_YESNO) <> IDYES then Exit;
  if not ShellExec('open', RuntimeUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode) then
  begin
    MsgBox('Could not open the download page. Visit ' + RuntimeUrl + ' manually and rerun Setup.', mbError, MB_OK);
    Exit;
  end;
  repeat
    if MsgBox('After installing the Microsoft runtime, select Retry to check again. Select Cancel to exit Setup.', mbInformation, MB_RETRYCANCEL) <> IDRETRY then Exit;
    Result := HasDotNet10();
  until Result;
end;

function InitializeSetup(): Boolean;
var
  Conflict: Boolean;
  Scope: String;
begin
  { Refuse cross-scope installs visible to this account. Do not inspect other profiles. }
  if IsAdminInstallMode then
  begin
    Conflict := RegKeyExists(HKCU64, '{#UninstallKey}');
    Scope := 'current-user';
  end
  else
  begin
    Conflict := RegKeyExists(HKLM64, '{#UninstallKey}');
    Scope := 'all-users';
  end;
  Result := not Conflict;
  if Conflict then
    SuppressibleMsgBox('An existing ' + Scope + ' installation of SO2R Mini Bridge was found. Uninstall it first before changing installation scope. Your preferences will be retained.', mbError, MB_OK, IDOK);
  if Result then Result := CheckRuntime();
end;
