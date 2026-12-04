; Instalador do Lotus (Inno Setup 6). Gerado por tools\build_installer.ps1, que passa /DSrc e /DVersion.
; Instala por usuario (sem administrador) em %LOCALAPPDATA%\Programs\Lotus.
; ponytail: runtime de interpolacao vai dentro do instalador (beta); o ADR 0003 preve download no primeiro uso.

#ifndef Version
  #define Version "0.1.0"
#endif

[Setup]
AppId={{6C1E4E4B-2D53-4D8B-9B7A-4C0F1D2E7A10}
AppName=Lotus
AppVersion={#Version}
AppPublisher=Lotus
DefaultDirName={localappdata}\Programs\Lotus
DefaultGroupName=Lotus
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=Lotus-{#Version}-setup
OutputDir={#Src}\..\installer
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
WizardStyle=modern
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\Lotus.Player.exe

[Languages]
Name: "pt"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktop"; Description: "Criar atalho na área de trabalho"; Flags: unchecked

[Files]
Source: "{#Src}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Lotus"; Filename: "{app}\Lotus.Player.exe"
Name: "{autodesktop}\Lotus"; Filename: "{app}\Lotus.Player.exe"; Tasks: desktop

[Run]
Filename: "{app}\Lotus.Player.exe"; Description: "Abrir o Lotus"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; engines TensorRT compilados nesta maquina (refeitos se reinstalar); configuracoes do usuario ficam
Type: filesandordirs; Name: "{localappdata}\Lotus\engines"
