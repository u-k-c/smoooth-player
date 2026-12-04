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
ChangesAssociations=yes

[Languages]
Name: "pt"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktop"; Description: "Criar atalho na área de trabalho"; Flags: unchecked

[Files]
Source: "{#Src}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Lotus"; Filename: "{app}\Lotus.Player.exe"
Name: "{autodesktop}\Lotus"; Filename: "{app}\Lotus.Player.exe"; Tasks: desktop

[Registry]
; o Windows 10/11 nao deixa um instalador virar o player padrao sozinho: registra o Lotus no "Abrir com"
; e em Configuracoes > Aplicativos padrao, onde a pessoa escolhe
Root: HKA; Subkey: "Software\Classes\Lotus.Video"; ValueType: string; ValueData: "Vídeo"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Lotus.Video\DefaultIcon"; ValueType: string; ValueData: "{app}\Lotus.Player.exe,0"
Root: HKA; Subkey: "Software\Classes\Lotus.Video\shell\open\command"; ValueType: string; ValueData: """{app}\Lotus.Player.exe"" ""%1"""
Root: HKA; Subkey: "Software\Classes\Applications\Lotus.Player.exe"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "Lotus"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\Lotus.Player.exe\shell\open\command"; ValueType: string; ValueData: """{app}\Lotus.Player.exe"" ""%1"""
Root: HKA; Subkey: "Software\Lotus\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "Lotus"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Lotus\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Player de vídeo com interpolação por IA"
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "Lotus"; ValueData: "Software\Lotus\Capabilities"; Flags: uninsdeletevalue
#dim Ext[16] {"mkv", "mp4", "m4v", "avi", "mov", "webm", "wmv", "ts", "m2ts", "mts", "flv", "mpg", "mpeg", "3gp", "ogv", "vob"}
#define I
#sub ExtEntries
Root: HKA; Subkey: "Software\Classes\.{#Ext[I]}\OpenWithProgids"; ValueType: string; ValueName: "Lotus.Video"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\Lotus.Player.exe\SupportedTypes"; ValueType: string; ValueName: ".{#Ext[I]}"; ValueData: ""
Root: HKA; Subkey: "Software\Lotus\Capabilities\FileAssociations"; ValueType: string; ValueName: ".{#Ext[I]}"; ValueData: "Lotus.Video"
#endsub
#for {I = 0; I < DimOf(Ext); I++} ExtEntries

[Run]
Filename: "{app}\Lotus.Player.exe"; Description: "Abrir o Lotus"; Flags: nowait postinstall skipifsilent
Filename: "ms-settings:defaultapps?registeredAppUser=Lotus"; Description: "Definir o Lotus como player padrão"; Flags: shellexec nowait postinstall skipifsilent

[UninstallDelete]
; engines TensorRT compilados nesta maquina (refeitos se reinstalar); configuracoes do usuario ficam
Type: filesandordirs; Name: "{localappdata}\Lotus\engines"
