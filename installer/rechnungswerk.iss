; RechnungsWerk – Installationsprogramm für Windows (Inno Setup 6).
; Gebaut von build\package-windows.ps1; Version, Programmordner und Ziel kommen von dort.
;
; Installiert für das angemeldete Windows-Konto, ohne Administratorrechte. Die Daten (Datenbank, Archiv, Schlüssel)
; liegen getrennt vom Programm unter %LOCALAPPDATA%\RechnungsWerk und bleiben bei Update und Deinstallation erhalten.

#ifndef AppVersion
  #error AppVersion fehlt – bitte über build\package-windows.ps1 bauen.
#endif
#ifndef SourceDir
  #error SourceDir fehlt – bitte über build\package-windows.ps1 bauen.
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif
; Zum Ausprobieren des Assistenten geht es mit /DCompressionLevel=zip/1 in Sekunden.
#ifndef CompressionLevel
  #define CompressionLevel "lzma2/max"
#endif

#define AppName "RechnungsWerk"
#define AppExe "RechnungsWerk.exe"

[Setup]
; Nie ändern: Daran erkennt Windows bei einem Update die vorhandene Installation.
AppId={{8D0B6C5E-3F4A-4E0B-9C1D-52A7E6F3B9A4}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=RechnungsWerk
AppPublisherURL=https://github.com/GrossLukas/rechnungswerk
AppSupportURL=https://github.com/GrossLukas/rechnungswerk
VersionInfoVersion={#AppVersion}.0
VersionInfoDescription={#AppName} Installation
DefaultDirName={autopf}\{#AppName}
; Erste Seite mit Zeichen und Namen: So sieht man, was hier installiert wird.
DisableWelcomePage=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=RechnungsWerk-Setup-{#AppVersion}
SetupIconFile=..\src\RechnungsWerk.Web\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression={#CompressionLevel}
SolidCompression=yes
; Mehrere Blöcke gleichzeitig packen: Der Bau dauert so nur noch einen Bruchteil, die Datei wird kaum größer.
LZMAUseSeparateProcess=yes
LZMANumBlockThreads=4
; Hell oder dunkel wie Windows selbst; die Bilder tragen das Zeichen von RechnungsWerk (build\make-installer-images.py).
WizardStyle=modern dynamic windows11
WizardImageFile=images\seite-*.png
WizardImageFileDynamicDark=images\seite-*.png
WizardSmallImageFile=images\zeichen-*.png
WizardSmallImageFileDynamicDark=images\zeichen-*.png
ShowLanguageDialog=no
; Das laufende Programm beendet der Abschnitt [Code] geordnet – nicht der Neustart-Manager von Windows.
CloseApplications=no
RestartApplications=no

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[Messages]
; Alles, was im normalen Ablauf erscheint, in der Sprache von RechnungsWerk: kurz und per du. Die seltenen Fehlermeldungen
; darunter bleiben die von Inno Setup.
SetupWindowTitle=%1 installieren
UninstallAppTitle=RechnungsWerk
UninstallAppFullTitle=%1 entfernen
WelcomeLabel1=RechnungsWerk installieren
WelcomeLabel2=Rechnungen ansehen, prüfen, schreiben und unveränderbar aufbewahren – auf diesem Rechner, ohne Cloud.%n%nDie Installation dauert etwa eine Minute und braucht keine Administratorrechte.%n%nVorhandene Daten bleiben erhalten.
WizardSelectTasks=Wie willst du RechnungsWerk starten?
SelectTasksDesc=Im Startmenü findest du es auf jeden Fall.
SelectTasksLabel2=Beides kannst du später ändern, wenn du die Installation noch einmal ausführst.
WizardInstalling=RechnungsWerk wird installiert
InstallingLabel=Das dauert etwa eine Minute.
WizardPreparing=Vorbereitung
PreparingDesc=Ein laufendes RechnungsWerk wird beendet.
FinishedHeadingLabel=RechnungsWerk ist installiert
FinishedLabelNoIcons=Du findest es im Startmenü.
FinishedLabel=Du findest es im Startmenü und, wenn gewählt, auf dem Desktop.%n%nBeim ersten Start öffnet sich dein Browser und führt dich durch die Einrichtung.
ClickNext=
ClickFinish=
ButtonInstall=&Installieren
ButtonFinish=&Fertig
ExitSetupTitle=Installation abbrechen
ExitSetupMessage=RechnungsWerk ist noch nicht installiert. Trotzdem abbrechen?
ConfirmUninstall=%1 von diesem Rechner entfernen?%n%nDeine Daten bleiben erhalten: Datenbank, Archiv und Schlüssel liegen weiter in deinem Benutzerprofil im Ordner AppData\Local\RechnungsWerk.
UninstallStatusLabel=%1 wird entfernt.
UninstalledAll=%1 ist entfernt.%n%nDeine Daten sind noch da, im Ordner AppData\Local\RechnungsWerk. Lösch ihn erst, wenn du die Belege nicht mehr aufbewahren musst.

[Tasks]
Name: "desktopicon"; Description: "Symbol auf dem Desktop"
Name: "autostart"; Description: "Mit Windows starten – dann laufen Sicherung und Eingangsordner von selbst"; Flags: unchecked

[InstallDelete]
; Reste einer älteren Version: Bibliotheken und Prüfregeln, die es nicht mehr gibt, darf das neue Programm nicht laden.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: filesandordirs; Name: "{app}\wwwroot"
Type: filesandordirs; Name: "{app}\validator"
Type: filesandordirs; Name: "{app}\Lizenzen"
; Autostart abgewählt: den Eintrag einer früheren Installation entfernen.
Type: files; Name: "{userstartup}\{#AppName}.lnk"; Tasks: not autostart

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon
; Beim Anmelden ohne Browser und mit dem Fenster in der Taskleiste starten.
Name: "{userstartup}\{#AppName}"; Filename: "{app}\{#AppExe}"; Parameters: "--Desktop:OpenBrowser false --Desktop:Minimized true"; WorkingDir: "{app}"; Tasks: autostart

[Run]
Filename: "{app}\{#AppExe}"; Description: "{#AppName} starten"; Flags: nowait postinstall skipifsilent

[Code]
// Bittet ein laufendes RechnungsWerk, sich zu beenden, und wartet darauf. Ohne das wären seine Dateien gesperrt –
// und eine Sicherung oder Kontrolle würde mittendrin abgebrochen. „Läuft noch“ heißt nur der Rückgabewert 1: Lässt sich
// das installierte Programm gar nicht mehr ausführen (ein abgebrochenes Update, eine fehlende Datei), läuft es auch
// nicht – dann müssen Reparatur und Deinstallation trotzdem möglich bleiben.
function StopRunningApp(): Boolean;
var
  ResultCode: Integer;
  Exe: String;
begin
  Result := True;
  Exe := ExpandConstant('{app}\{#AppExe}');
  if FileExists(Exe) and Exec(Exe, '--beenden', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := ResultCode <> 1;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not StopRunningApp() then
    Result := 'RechnungsWerk läuft noch und ließ sich nicht beenden. Schließ das Fenster von RechnungsWerk und starte die Installation noch einmal.';
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  // Danach kommt keine Seite zum Bestätigen mehr – der Knopf soll sagen, was er tut.
  if CurPageID = wpSelectTasks then
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  // Erst nach der Bestätigung beenden: Wer „Nein“ sagt, soll danach noch weiterarbeiten können.
  if (CurUninstallStep = usUninstall) and not StopRunningApp() then
  begin
    if not UninstallSilent() then
      TaskDialogMsgBox('RechnungsWerk läuft noch', 'Es ließ sich nicht beenden. Schließ das Fenster von RechnungsWerk und versuch es noch einmal.',
        mbError, MB_OK, ['Schließen'], 0);
    Abort();
  end;
end;
