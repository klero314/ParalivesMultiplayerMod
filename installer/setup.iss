; Built by tools\release.ps1, which passes Version, Stage (files to install), BepInEx (its extracted zip) and Beta.
#define SteamId "1118520"
#define Loader "5.4.23.5"

[Setup]
AppId={{6E0B7B0C-0A57-4C9B-9B4E-5B0E7C2C4D11}
AppName=Paralives Online
AppVersion={#Version}
AppVerName=Paralives Online {#Version}
AppPublisher=Paralives Online
VersionInfoVersion={#VersionNumber}
VersionInfoDescription=Paralives Online Setup
DefaultDirName={code:FindGame}
AppendDefaultDirName=no
DirExistsWarning=no
DisableDirPage=no
DisableWelcomePage=no
DisableProgramGroupPage=yes
UninstallFilesDir={app}\BepInEx\plugins\ParalivesOnline
UninstallDisplayName=Paralives Online
UninstallDisplayIcon={app}\BepInEx\plugins\ParalivesOnline\icon.ico
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64compatible
MinVersion=10.0
CloseApplications=no
WizardStyle=modern
WizardImageFile=side.png
WizardSmallImageFile=small.png
SetupIconFile=icon.ico
#ifdef Beta
InfoBeforeFile=..\docs\BETA.txt
#endif
Compression=lzma2/max
SolidCompression=yes
OutputBaseFilename=ParalivesOnline-{#Version}-Setup

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[Messages]
en.WelcomeLabel2=Play Paralives with your friends, from 2 to 4 players.%n%nThis installs [name/ver] and everything it needs. Close the game before you continue.%n%nUnofficial mod made by fans. It is not affiliated with the makers of Paralives, who own the game's art.
es.WelcomeLabel2=Juega a Paralives con tus amigos, de 2 a 4 jugadores.%n%nSe instalará [name/ver] con todo lo que necesita. Cierra el juego antes de continuar.%n%nMod no oficial hecho por fans. No está afiliado a los creadores de Paralives, dueños del arte del juego.

[CustomMessages]
en.Found=The game was found automatically. Click Next to continue.
es.Found=Se ha encontrado el juego automáticamente. Pulsa Siguiente para continuar.
en.NotFound=The game was not found. Click Browse and choose the Paralives folder. In Steam: right-click the game > Manage > Browse local files.
es.NotFound=No se ha encontrado el juego. Pulsa Examinar y elige la carpeta de Paralives. En Steam: clic derecho en el juego > Administrar > Ver archivos locales.
en.NoGame=Paralives.exe is not in that folder. Choose the folder where the game is installed.
es.NoGame=Paralives.exe no está en esa carpeta. Elige la carpeta donde está instalado el juego.
en.Running=Paralives is open. Save your game, close it and try again.
es.Running=Paralives está abierto. Guarda la partida, ciérralo y vuelve a intentarlo.
en.Loader6=This game folder has BepInEx 6, which this mod does not support. Remove it first (BepInEx 5 will be installed for you).
es.Loader6=Esta carpeta del juego tiene BepInEx 6, que no es compatible con este mod. Quítalo primero (BepInEx 5 se instalará solo).
en.Play=Play Paralives now
es.Play=Jugar a Paralives ahora
en.Done=Paralives Online is installed.%n%nEverybody who plays together needs this same version.%n%nIn the game, press F8 to host a game or join one.
es.Done=Paralives Online está instalado.%n%nTodos los que jueguen juntos necesitan esta misma versión.%n%nDentro del juego, pulsa F8 para crear una partida o unirte a una.

[InstallDelete]
; an earlier version copied by hand to the wrong place would load as well
Type: files; Name: "{app}\BepInEx\plugins\ParalivesOnline.dll"

[Files]
; BepInEx is left in place on uninstall unless nothing else uses it (see CurUninstallStepChanged)
Source: "{#BepInEx}\*"; DestDir: "{app}"; Excludes: "changelog.txt"; Flags: recursesubdirs ignoreversion uninsneveruninstall; Check: NeedLoader
Source: "{#Stage}\*"; DestDir: "{app}\BepInEx\plugins\ParalivesOnline"; Flags: ignoreversion
Source: "icon.ico"; DestDir: "{app}\BepInEx\plugins\ParalivesOnline"; Flags: ignoreversion
Source: "THIRD-PARTY.txt"; DestDir: "{app}\BepInEx\plugins\ParalivesOnline"; Flags: ignoreversion

[INI]
; an already installed BepInEx may have been switched off
Filename: "{app}\doorstop_config.ini"; Section: "General"; Key: "enabled"; String: "true"; Check: LoaderOff

[Run]
Filename: "steam://rungameid/{#SteamId}"; Description: "{cm:Play}"; Flags: postinstall shellexec nowait skipifsilent unchecked

[Code]
var
  InstallLoader, OwnLoader: Boolean;

function IsGame(Dir: String): Boolean;
begin
  Result := (Dir <> '') and FileExists(AddBackslash(Dir) + 'Paralives.exe');
end;

{ The game inside one Steam installation: its own library and those listed in libraryfolders.vdf }
function FindInSteam(Steam: String): String;
var
  Lines: TArrayOfString;
  I: Integer;
  S: String;
begin
  Result := '';
  if Steam = '' then exit;
  StringChangeEx(Steam, '/', '\', True);
  S := AddBackslash(Steam) + 'steamapps\common\Paralives';
  if IsGame(S) then begin Result := S; exit; end;
  if not LoadStringsFromFile(AddBackslash(Steam) + 'steamapps\libraryfolders.vdf', Lines) then exit;
  for I := 0 to GetArrayLength(Lines) - 1 do begin
    S := Trim(Lines[I]);
    if Pos('"path"', S) = 1 then begin
      S := Trim(Copy(S, 7, Length(S)));
      S := RemoveQuotes(S);
      StringChangeEx(S, '\\', '\', True);
      S := AddBackslash(S) + 'steamapps\common\Paralives';
      if IsGame(S) then begin Result := S; exit; end;
    end;
  end;
end;

function FindGame(Param: String): String;
var
  Steam: String;
begin
  { /STEAM=folder looks only there; tools\test-installer.ps1 uses it to stay away from the real game }
  Steam := ExpandConstant('{param:STEAM}');
  if Steam <> '' then begin
    Result := FindInSteam(Steam);
    if Result = '' then Result := AddBackslash(Steam) + 'steamapps\common\Paralives';
    exit;
  end;
  Result := '';
  if RegQueryStringValue(HKLM32, 'SOFTWARE\Valve\Steam', 'InstallPath', Steam) then Result := FindInSteam(Steam);
  if (Result = '') and RegQueryStringValue(HKCU, 'Software\Valve\Steam', 'SteamPath', Steam) then Result := FindInSteam(Steam);
  if Result = '' then Result := ExpandConstant('{commonpf32}\Steam\steamapps\common\Paralives');
end;

function GameRunning: Boolean;
var
  Locator, Service: Variant;
begin
  Result := False;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\cimv2');
    Result := Service.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = "Paralives.exe"').Count > 0;
  except
    Log('Could not list processes: ' + GetExceptionMessage);
  end;
end;

procedure InitializeWizard;
begin
  { the previous folder is offered first; it is stale if the game was moved }
  if not IsGame(WizardDirValue) and (ExpandConstant('{param:DIR}') = '') then WizardForm.DirEdit.Text := FindGame('');
end;

procedure CurPageChanged(Page: Integer);
begin
  if Page = wpSelectDir then
    if IsGame(WizardDirValue) then WizardForm.SelectDirBrowseLabel.Caption := CustomMessage('Found')
    else WizardForm.SelectDirBrowseLabel.Caption := CustomMessage('NotFound');
  if Page = wpFinished then WizardForm.FinishedLabel.Caption := CustomMessage('Done');
end;

function NextButtonClick(Page: Integer): Boolean;
var
  Dir: String;
begin
  Result := True;
  if Page <> wpSelectDir then exit;
  Dir := RemoveBackslashUnlessRoot(WizardDirValue);
  { forgive choosing the folder above or below }
  if not IsGame(Dir) then
    if IsGame(AddBackslash(Dir) + 'Paralives') then WizardForm.DirEdit.Text := AddBackslash(Dir) + 'Paralives'
    else if IsGame(ExtractFileDir(Dir)) then WizardForm.DirEdit.Text := ExtractFileDir(Dir)
    else begin
      SuppressibleMsgBox(CustomMessage('NoGame'), mbError, MB_OK, IDOK);
      Result := False;
    end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Core: String;
  Installed, Bundled: Int64;
begin
  Result := '';
  Core := ExpandConstant('{app}\BepInEx\core\');
  if not IsGame(ExpandConstant('{app}')) then Result := CustomMessage('NoGame')
  else if GameRunning then Result := CustomMessage('Running')
  else if FileExists(Core + 'BepInEx.Core.dll') then Result := CustomMessage('Loader6');
  if Result <> '' then exit;
  { decided once: the answer changes while the files are being copied }
  StrToVersion('{#Loader}', Bundled);
  InstallLoader := not GetPackedVersion(Core + 'BepInEx.dll', Installed) or (ComparePackedVersion(Installed, Bundled) < 0)
    or not FileExists(Core + 'BepInEx.Preloader.dll') or not FileExists(Core + '0Harmony.dll')
    or not FileExists(ExpandConstant('{app}\winhttp.dll')) or not FileExists(ExpandConstant('{app}\doorstop_config.ini'));
  OwnLoader := not FileExists(Core + 'BepInEx.dll') or (GetPreviousData('OwnLoader', '0') = '1');
end;

function NeedLoader: Boolean;
begin
  Result := InstallLoader;
end;

function LoaderOff: Boolean;
begin
  Result := CompareText(GetIniString('General', 'enabled', 'true', ExpandConstant('{app}\doorstop_config.ini')), 'true') <> 0;
end;

procedure RegisterPreviousData(Key: Integer);
begin
  if OwnLoader then SetPreviousData(Key, 'OwnLoader', '1');
end;

function InitializeUninstall: Boolean;
begin
  { read now: the record is gone by the time the files are }
  OwnLoader := GetPreviousData('OwnLoader', '0') = '1';
  Result := not GameRunning;
  if not Result then SuppressibleMsgBox(CustomMessage('Running'), mbError, MB_OK, IDOK);
end;

function HasEntries(Dir, Ignore: String): Boolean;
var
  F: TFindRec;
begin
  Result := False;
  if FindFirst(Dir + '\*', F) then
  try
    repeat
      if (F.Name <> '.') and (F.Name <> '..') and (CompareText(F.Name, Ignore) <> 0) then Result := True;
    until Result or not FindNext(F);
  finally
    FindClose(F);
  end;
end;

{ Removes BepInEx only when this installer brought it and no other mod is there }
procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Game, B: String;
begin
  if (Step <> usPostUninstall) or not OwnLoader then exit;
  Game := ExpandConstant('{app}');
  B := Game + '\BepInEx';
  if HasEntries(B + '\plugins', 'ParalivesOnline') or HasEntries(B + '\patchers', '') then exit;
  DelTree(B + '\core', True, True, True);
  DelTree(B + '\cache', True, True, True);
  DeleteFile(B + '\LogOutput.log');
  DeleteFile(B + '\config\BepInEx.cfg');
  RemoveDir(B + '\config');
  RemoveDir(B + '\patchers');
  RemoveDir(B + '\plugins');
  RemoveDir(B);
  DeleteFile(Game + '\winhttp.dll');
  DeleteFile(Game + '\doorstop_config.ini');
  DeleteFile(Game + '\.doorstop_version');
end;
