[Setup]
AppName=Noxygen
AppVersion=2.0.2
DefaultDirName={autopf}\Noxygen
DefaultGroupName=Noxygen
SetupIconFile=Assets\Noxygen.ico
UninstallDisplayIcon={app}\Noxygen.exe
Compression=lzma2
SolidCompression=yes
OutputDir=publish\installer
OutputBaseFilename=Noxygen_Setup_2.0.2

[Files]
Source: "publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Noxygen"; Filename: "{app}\Noxygen.exe"; IconFilename: "{app}\Noxygen.exe"
Name: "{autodesktop}\Noxygen"; Filename: "{app}\Noxygen.exe"; IconFilename: "{app}\Noxygen.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop icon"; GroupDescription: "Additional icons:"