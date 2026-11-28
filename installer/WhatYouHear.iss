#define AppVer GetEnv("APP_VERSION")
#if AppVer == ""
  #define AppVer "1.0.0"
#endif

[Setup]
AppId={{6C1E9F2A-3B7D-4E58-9A41-57D2C0B8E7A1}
AppName=WhatYouHear
AppVersion={#AppVer}
AppPublisher=Ireground
DefaultDirName={autopf}\WhatYouHear
DefaultGroupName=WhatYouHear
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=WhatYouHear-Setup-{#AppVer}
SetupIconFile=..\src\WhatYouHear\Assets\WhatYouHear.ico
UninstallDisplayIcon={app}\WhatYouHear.exe
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
WizardStyle=modern
PrivilegesRequiredOverridesAllowed=dialog

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{group}\WhatYouHear"; Filename: "{app}\WhatYouHear.exe"
Name: "{autodesktop}\WhatYouHear"; Filename: "{app}\WhatYouHear.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\WhatYouHear.exe"; Description: "Start WhatYouHear"; Flags: nowait postinstall skipifsilent
