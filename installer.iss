#define AppName "Desktop Lyrics Visualizer"
#define AppVersion "0.1.0"
[Setup]
AppId={{713F6E4C-EC4A-47C3-BA39-738DF950AB01}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={autopf}\Desktop Lyrics Visualizer
DefaultGroupName={#AppName}
OutputDir=installer
OutputBaseFilename=DesktopLyricsSetup
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=lowest
WizardStyle=modern
[Files]
Source: "publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\DesktopLyrics.exe"
Name: "{userstartup}\{#AppName}"; Filename: "{app}\DesktopLyrics.exe"; Tasks: startup
[Tasks]
Name: "startup"; Description: "Start automatically with Windows"; Flags: checkedonce
[Run]
Filename: "{app}\DesktopLyrics.exe"; Description: "Launch Desktop Lyrics Visualizer"; Flags: nowait postinstall skipifsilent
