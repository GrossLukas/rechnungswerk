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
WizardUninstalling=RechnungsWerk wird entfernt
UninstallStatusLabel=Deine Daten bleiben erhalten.
StatusUninstalling=Programmdateien werden gelöscht …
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
; Das Zeichen für die eigenen Meldungen. Es steht an erster Stelle, weil der Assistent es schon vor der Installation
; braucht und dafür alles auspackt, was davor kommt.
Source: "..\src\RechnungsWerk.Web\app.ico"; DestDir: "{app}"; DestName: "RechnungsWerk.ico"; Flags: ignoreversion
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon
; Beim Anmelden ohne Browser und mit dem Fenster in der Taskleiste starten.
Name: "{userstartup}\{#AppName}"; Filename: "{app}\{#AppExe}"; Parameters: "--Desktop:OpenBrowser false --Desktop:Minimized true"; WorkingDir: "{app}"; Tasks: autostart

[Run]
; Über den Explorer, also wie per Doppelklick: Direkt gestartet erbte das Programm alles vom Setup – Administratorrechte,
; wenn jemand es so ausgeführt hat (dann fehlen die Netzlaufwerke des Benutzers), und den RedirectionGuard, der Ordner
; hinter einer Verknüpfung unlesbar macht. Sicherung und Eingangsordner wären bis zum nächsten Start nicht zu finden.
Filename: "{win}\explorer.exe"; Parameters: """{app}\{#AppExe}"""; Description: "{#AppName} starten"; Flags: nowait postinstall skipifsilent

[Code]
const
  // Damit ruft Windows die Deinstallation auf (siehe CurStepChanged).
  AskSwitch = '/FRAGEN';

function HasSwitch(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then
      Result := True;
end;

// Das Zeichen für die Meldungen. Beim Installieren steckt es noch im Setup, nach dem Entfernen ist der Programmordner
// weg – deshalb vorher in den Temp-Ordner, den Inno Setup am Ende selbst löscht.
function MarkFile(): String;
begin
  Result := ExpandConstant('{tmp}\RechnungsWerk.ico');
  if FileExists(Result) then
    Exit;

  if IsUninstaller() then
    FileCopy(ExpandConstant('{app}\RechnungsWerk.ico'), Result, False)
  else
    ExtractTemporaryFile('RechnungsWerk.ico');
end;

function Max(A, B: Integer): Integer;
begin
  if A > B then
    Result := A
  else
    Result := B;
end;

function SetForegroundWindow(Window: HWND): Boolean;
external 'SetForegroundWindow@user32.dll stdcall';

procedure BringMessageToFront(Sender: TObject);
begin
  SetForegroundWindow(TSetupForm(Sender).Handle);
end;

// Eine Meldung im Stil von RechnungsWerk: Zeichen, Überschrift, Text und ein oder zwei Knöpfe. True heißt: der erste
// Knopf. Bei zwei Knöpfen ist der zweite voreingestellt – Enter und Esc ändern dann nichts.
function Ask(const Title, Heading, Text, Yes, No: String): Boolean;
var
  Form: TSetupForm;
  Mark: TBitmapImage;
  HeadingLabel, TextLabel: TNewStaticText;
  YesButton, NoButton: TNewButton;
  Margin, TextLeft, ButtonTop, ButtonWidth: Integer;
begin
  Form := CreateCustomForm(ScaleX(440), ScaleY(150), True, True);
  try
    Form.Caption := Title;
    Form.OnShow := @BringMessageToFront;
    Margin := ScaleX(20);
    TextLeft := Margin + ScaleX(48) + ScaleX(16);

    Mark := TBitmapImage.Create(Form);
    Mark.Parent := Form;
    Mark.SetBounds(Margin, ScaleY(20), ScaleX(48), ScaleY(48));
    InitializeBitmapImageFromIcon(Mark, MarkFile(), clNone, [48, 60, 72, 96, 128]);

    HeadingLabel := TNewStaticText.Create(Form);
    HeadingLabel.Parent := Form;
    HeadingLabel.AutoSize := False;
    HeadingLabel.Font.Size := 12;
    HeadingLabel.Font.Style := [fsBold];
    HeadingLabel.Caption := Heading;
    HeadingLabel.SetBounds(TextLeft, ScaleY(18), Form.ClientWidth - TextLeft - Margin, ScaleY(24));

    TextLabel := TNewStaticText.Create(Form);
    TextLabel.Parent := Form;
    TextLabel.AutoSize := False;
    TextLabel.WordWrap := True;
    TextLabel.Caption := Text;
    TextLabel.SetBounds(TextLeft, ScaleY(50), Form.ClientWidth - TextLeft - Margin, 0);
    TextLabel.AdjustHeight();

    // Das Fenster wird so hoch, wie der Text es braucht – mindestens reicht es unter das Zeichen.
    ButtonTop := Max(TextLabel.Top + TextLabel.Height, ScaleY(20 + 48)) + ScaleY(24);
    Form.Height := Form.Height + ButtonTop + ScaleY(25 + 16) - Form.ClientHeight;

    if No = '' then
      ButtonWidth := Form.CalculateButtonWidth([Yes])
    else
      ButtonWidth := Form.CalculateButtonWidth([Yes, No]);

    YesButton := TNewButton.Create(Form);
    YesButton.Parent := Form;
    YesButton.Caption := Yes;
    YesButton.ModalResult := mrOk;
    YesButton.SetBounds(Form.ClientWidth - Margin - ButtonWidth, ButtonTop, ButtonWidth, ScaleY(25));

    if No = '' then
    begin
      YesButton.Default := True;
      YesButton.Cancel := True;
      Form.ActiveControl := YesButton;
    end
    else
    begin
      NoButton := TNewButton.Create(Form);
      NoButton.Parent := Form;
      NoButton.Caption := No;
      NoButton.ModalResult := mrCancel;
      NoButton.Default := True;
      NoButton.Cancel := True;
      NoButton.SetBounds(YesButton.Left, YesButton.Top, ButtonWidth, YesButton.Height);
      YesButton.Left := NoButton.Left - ScaleX(8) - ButtonWidth;
      Form.ActiveControl := NoButton;
    end;

    if not IsUninstaller() then
      Form.FlipAndCenterIfNeeded(True, WizardForm, False);
    Result := Form.ShowModal() = mrOk;
  finally
    Form.Free();
  end;
end;

// Fragt die Deinstallation selbst nach? Ohne den Schalter ist sie entweder still (Verwaltungswerkzeuge) oder jemand hat
// unins000.exe von Hand gestartet – dann stellt Inno Setup seine eigenen Fragen.
function AsksItself(): Boolean;
begin
  Result := HasSwitch(AskSwitch);
end;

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

procedure InitializeWizard();
begin
  // Gleich zu Beginn holen: Während die Dateien ausgepackt werden, geht das nicht mehr – und abbrechen lässt sich auch dann.
  MarkFile();
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if Confirm then
  begin
    Confirm := False;
    Cancel := Ask('Installation abbrechen', 'Installation abbrechen?',
      'Die Installation ist noch nicht fertig. Du kannst sie jederzeit noch einmal starten.', 'Abbrechen', 'Weiter installieren');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Key, Command: String;
begin
  // Windows bekommt für „Deinstallieren“ einen eigenen Befehl: /SILENT lässt die Standardfragen von Inno Setup weg, und
  // AskSwitch stellt dafür die eigenen. Der Befehl für Verwaltungswerkzeuge (QuietUninstallString) bleibt wirklich still.
  if CurStep = ssPostInstall then
  begin
    Key := ExpandConstant('Software\Microsoft\Windows\CurrentVersion\Uninstall\{#SetupSetting("AppId")}_is1');
    if RegQueryStringValue(HKA, Key, 'UninstallString', Command) and (Pos(AskSwitch, Command) = 0) then
      RegWriteStringValue(HKA, Key, 'UninstallString', Command + ' /SILENT ' + AskSwitch);
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  // Danach kommt keine Seite zum Bestätigen mehr – der Knopf soll sagen, was er tut.
  if CurPageID = wpSelectTasks then
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  if AsksItself() then
    Result := Ask('RechnungsWerk entfernen', 'RechnungsWerk entfernen?',
      'Das Programm wird von diesem Rechner entfernt.' + #13#10#13#10 +
      'Deine Daten bleiben erhalten: Datenbank, Archiv und Schlüssel liegen weiter in deinem Benutzerprofil im Ordner AppData\Local\RechnungsWerk.',
      'Entfernen', 'Abbrechen');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Text: String;
begin
  // Erst nach der Bestätigung beenden: Wer „Abbrechen“ sagt, soll danach noch weiterarbeiten können.
  if (CurUninstallStep = usUninstall) and not StopRunningApp() then
  begin
    if AsksItself() or not UninstallSilent() then
      Ask('RechnungsWerk entfernen', 'RechnungsWerk läuft noch',
        'Es ließ sich nicht beenden. Schließ das Fenster von RechnungsWerk und versuch es noch einmal.', 'Schließen', '');
    Abort();
  end;

  if (CurUninstallStep = usDone) and AsksItself() then
  begin
    Text := 'Deine Daten sind noch da, im Ordner AppData\Local\RechnungsWerk. Lösch ihn erst, wenn du die Belege nicht mehr aufbewahren musst.';
    if DirExists(ExpandConstant('{app}')) then
      Text := Text + #13#10#13#10 + 'Einzelne Programmdateien ließen sich nicht löschen. Starte den Rechner neu und lösch dann den Ordner AppData\Local\Programs\RechnungsWerk von Hand.';
    Ask('RechnungsWerk entfernen', 'RechnungsWerk ist entfernt', Text, 'Schließen', '');
  end;
end;
