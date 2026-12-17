[Setup]
AppName=Noxygen
AppVersion=2.2.0
DefaultDirName={autopf}\Noxygen
DefaultGroupName=Noxygen
UsePreviousAppDir=yes
CloseApplications=yes
RestartApplications=no
SetupIconFile=Assets\Noxygen.ico
UninstallDisplayIcon={app}\Noxygen.exe
Compression=lzma2
SolidCompression=yes
OutputDir=publish\installer
OutputBaseFilename=Noxygen_Setup_2.2.0

[Files]
Source: "publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Noxygen"; Filename: "{app}\Noxygen.exe"; IconFilename: "{app}\Noxygen.exe"
Name: "{autodesktop}\Noxygen"; Filename: "{app}\Noxygen.exe"; IconFilename: "{app}\Noxygen.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop icon"; GroupDescription: "Additional icons:"

[Run]
Filename: "{app}\Noxygen.exe"; WorkingDir: "{app}"; Description: "Launch Noxygen"; Flags: postinstall nowait skipifsilent