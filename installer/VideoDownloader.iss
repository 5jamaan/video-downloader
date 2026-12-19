#ifndef Stage
  #error "Supply the staged package directory with /DStage."
#endif
#ifndef ProductVersion
  #error "Supply the release version with /DProductVersion."
#endif

[Setup]
AppId={{04C46384-7AED-45DA-9181-86DA8344F815}
AppName=Video Downloader
AppVersion={#ProductVersion}
DefaultDirName={localappdata}\Programs\Video Downloader
DefaultGroupName=Video Downloader
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
MinVersion=10.0
OutputBaseFilename=VideoDownloader-{#ProductVersion}-Setup
SetupIconFile=..\assets\video-indirici.ico
UninstallDisplayIcon={app}\VideoIndirici.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
LanguageDetectionMethod=none

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Files]
Source: "{#Stage}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{autoprograms}\Video Downloader"; Filename: "{app}\VideoIndirici.exe"

[Run]
Filename: "{app}\VideoIndirici.exe"; Description: "{cm:LaunchProgram,Video Downloader}"; Flags: nowait postinstall skipifsilent

[Code]
procedure RemoveBrowserRegistration(const Root: String);
var
  Key, Current, LocalManifest: String;
begin
  Key := Root + '\NativeMessagingHosts\com.videoindirici.brave';
  LocalManifest := ExpandConstant('{app}\com.videoindirici.brave.json');
  if RegQueryStringValue(HKCU, Key, '', Current) and (CompareText(Current, LocalManifest) = 0) then
    RegDeleteValue(HKCU, Key, '');
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step = usUninstall then begin
    RemoveBrowserRegistration('Software\BraveSoftware\Brave-Browser');
    RemoveBrowserRegistration('Software\Google\Chrome');
    RemoveBrowserRegistration('Software\Microsoft\Edge');
    DeleteFile(ExpandConstant('{app}\com.videoindirici.brave.json'));
  end;
end;
