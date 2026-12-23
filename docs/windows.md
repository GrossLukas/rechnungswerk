# RechnungsWerk unter Windows installieren

RechnungsWerk gibt es als fertiges Windows-Programm. Du lädst eine Datei herunter, klickst dich durch die Installation
und legst los – ohne Docker, ohne Befehle. Rechne mit etwa 10 Minuten.

RechnungsWerk läuft dabei auf deinem Rechner und ist nur von diesem Rechner aus erreichbar. Bedient wird es im Browser.
Sollen mehrere Personen von ihren eigenen Rechnern aus damit arbeiten, nimm die
[Installation mit Docker](installation.md) auf einem Server.

## Das brauchst du

- einen Rechner mit Windows 11 oder Windows 10 (64 Bit)
- rund 500 MB freien Speicherplatz für das Programm, dazu den Platz für deine Belege
- einen aktuellen Browser wie Edge, Chrome oder Firefox

Administratorrechte brauchst du nicht. Internet braucht RechnungsWerk nur für den E-Mail-Versand.

## Schritt 1: Herunterladen

Lade `RechnungsWerk-Setup-1.2.0.exe` von der
[Download-Seite](https://github.com/GrossLukas/rechnungswerk/releases/latest) herunter. Die Datei ist rund 80 MB groß
und enthält alles, was RechnungsWerk braucht.

## Schritt 2: Installieren

1. Öffne im Ordner **Downloads** die Datei `RechnungsWerk-Setup-1.2.0.exe`.
2. Zeigt Windows „Der Computer wurde durch Windows geschützt“, klicke auf **Weitere Informationen** und dann auf
   **Trotzdem ausführen**. Die Meldung erscheint, weil die Datei nicht digital signiert ist.
3. Klicke auf **Weiter** und dann auf **Installieren**. Die Voreinstellungen passen.
4. Lass am Ende den Haken bei **RechnungsWerk starten** und klicke auf **Fertig**.

Es öffnen sich zwei Fenster: das kleine Fenster **RechnungsWerk läuft** und dein Browser mit der Seite **Einrichten**.

**Das kleine Fenster ist das Programm selbst.** Lass es offen, solange du arbeitest – mit dem Strich oben rechts legst du
es in die Taskleiste. Schließt du es, ist RechnungsWerk beendet.

## Schritt 3: Konto anlegen

1. Der Einrichtungscode ist schon eingetragen. Fehlt er, klick im kleinen Fenster auf **Im Browser öffnen**.
2. Trag deine E-Mail-Adresse und ein Passwort ein. Das Passwort braucht mindestens 12 Zeichen, davon mindestens 5
   verschiedene, darunter einen Kleinbuchstaben und eine Ziffer.
3. Darunter kommen die Angaben deiner Firma: Name, Anschrift, Steuernummer oder USt-IdNr., Ansprechperson, Telefon und
   E-Mail. Die Bankverbindung kannst du auch später eintragen.
4. Klick auf **Einrichten** und melde dich mit E-Mail-Adresse und Passwort an.

**Wichtig:** Heb dein Passwort gut auf, am besten in einem Passwort-Manager. Eine Funktion „Passwort vergessen“ gibt es
nicht. Was hilft, wenn es doch passiert, steht unter [Häufige Probleme](#häufige-probleme).

## Schritt 4: Sicherung einrichten

Ein Archiv ohne Sicherung ist keins: Geht der Rechner kaputt, sind die Belege weg. Richte die Sicherung deshalb gleich
ein.

1. Schließ ein zweites Laufwerk an, zum Beispiel eine USB-Festplatte. Auch ein Netzlaufwerk geht.
2. Öffne **Einstellungen → Archiv**.
3. Trag unter **Sicherung** bei **Ordner** einen Ordner auf diesem Laufwerk ein, zum Beispiel `E:\RechnungsWerk-Sicherung`.
   Den Ordner legt RechnungsWerk selbst an.
4. Trag dein Passwort ein und klick auf **Speichern**.
5. Klick auf **Jetzt sichern**.

Ab jetzt sichert RechnungsWerk von selbst: wenige Minuten, nachdem etwas Neues im Archiv liegt, und mindestens einmal
am Tag – immer dann, wenn das Programm läuft und das Laufwerk angeschlossen ist. Klappt eine Sicherung nicht, steht das
im Archiv ganz oben.

Liegt der Ordner auf derselben Festplatte wie die Daten, warnt RechnungsWerk: Diese Sicherung hilft nicht, wenn die
Platte kaputtgeht. Das gilt auch für ein Laufwerk wie `D:`, das nur ein Teil derselben Platte ist.

## Schritt 5: Vorhandene Rechnungen übernehmen

Liegen schon Rechnungen aus den letzten Jahren in einem Ordner? Dann hol sie jetzt ins Archiv:

1. Öffne **Einstellungen → Archiv** und klick unten auf **Vorhandene Rechnungen übernehmen**.
2. Trag den Ordner ein, zum Beispiel `C:\Buchhaltung\Rechnungen`, und klick auf **Prüfen**. RechnungsWerk zählt, was
   dort liegt – Unterordner eingeschlossen.
3. Stimmt die Zahl, wähl die **Richtung**: Eingang für Rechnungen an dich, Ausgang für Rechnungen von dir. Liegt beides
   in einem Ordner, übernimm die Unterordner einzeln.
4. Trag dein Passwort ein und klick auf **… Dateien archivieren**.

Deine Dateien bleiben dabei, wo sie sind; ins Archiv kommt eine Kopie. Mehr dazu steht in
[Das Archiv](archiv.md#vorhandene-rechnungen-übernehmen).

Hast du schon eigene Rechnungen geschrieben, trag unter **Einstellungen → Firma** bei **Nächste Nummer** ein, womit es
weitergeht. Keine Rechnungsnummer darf es zweimal geben.

## Im Alltag

- **Starten:** über das Symbol **RechnungsWerk** auf dem Desktop oder im Startmenü. Der Browser öffnet sich von selbst.
- **Adresse:** <http://localhost:5036>. Ist die Seite im Browser zu, öffnest du sie über diese Adresse oder noch einmal
  über das Symbol.
- **Beenden:** im kleinen Fenster auf **Beenden** klicken oder das Fenster schließen.

Wie du Rechnungen schreibst und stellst, steht in [Rechnungen schreiben](rechnungen.md). Wie du Belege ablegst,
wiederfindest und für die Steuerberatung exportierst, steht in [Das Archiv](archiv.md).

## Aktualisieren

Lade die neue Setup-Datei herunter und führe sie aus wie in Schritt 2. Ein laufendes RechnungsWerk beendet die
Installation selbst. Deine Daten bleiben erhalten. Ändert die neue Version die Datenbank, legt RechnungsWerk vorher
im Datenordner unter `vor-update` eine Kopie an.

**Neue Versionen meldet RechnungsWerk nicht von selbst.** Es bringt .NET und Java mit, und Sicherheitsupdates dafür
kommen nur mit einer neuen Version – die Updates von Windows reichen dafür nicht. Schau deshalb einmal im Monat auf der
[Download-Seite](https://github.com/GrossLukas/rechnungswerk/releases/latest) nach. Welche Version du hast, steht unten
im kleinen Fenster. Mit einem kostenlosen GitHub-Konto bekommst du auch eine E-Mail: Wähl oben auf der
[Projektseite](https://github.com/GrossLukas/rechnungswerk) **Watch → Custom → Releases**.

## Wo deine Daten liegen

Alles liegt in einem Ordner: `%LOCALAPPDATA%\RechnungsWerk`. Tipp das so in die Adresszeile des Explorers, dann öffnet
er sich. Der genaue Pfad steht auch im kleinen Fenster und unter **Einstellungen → Archiv**.

Ändere in diesem Ordner nichts von Hand. RechnungsWerk bemerkt bei der Kontrolle, wenn dort eine Datei fehlt oder
verändert wurde.

Jedes Windows-Konto hat seinen eigenen Datenordner. Meldest du dich an Windows mit einem anderen Konto an, findest du
dort ein leeres RechnungsWerk.

## Sicherung zurückspielen

Auf einem neuen Rechner oder nach einem Schaden:

1. Installiere RechnungsWerk (Schritt 1 und 2) und beende es gleich wieder. Leg **kein** Konto an.
2. Schließ das Laufwerk mit der Sicherung an.
3. Drücke **Windows-Taste + R**, tipp `cmd` und drücke Enter.
4. Füge diesen Befehl ein, setz den Ordner deiner Sicherung ein und drücke Enter:

   ```
   "%LOCALAPPDATA%\Programs\RechnungsWerk\RechnungsWerk.exe" --wiederherstellen "E:\RechnungsWerk-Sicherung"
   ```

5. RechnungsWerk nimmt den neuesten Stand der Sicherung, kopiert die Belege zurück und rechnet jede Datei nach. Solange
   läuft ein Fenster mit Balken; danach steht im Fenster, von wann der Stand ist und ob alles da ist.
6. Starte RechnungsWerk und melde dich an wie bisher. Trag unter **Einstellungen** das Passwort oder den geheimen
   Schlüssel für den Versand, den Sicherungsordner, den Eingangsordner und die Adresse für das Siegel neu ein – sie
   kommen aus Sicherheitsgründen nicht mit zurück.
7. Was nach dem Stand der Sicherung geschah, fehlt. Hast du seither Rechnungen geschrieben, prüfe vor der nächsten die
   Rechnungsnummer unter **Einstellungen → Firma** – eine schon vergebene Nummer darf nicht noch einmal vergeben
   werden. RechnungsWerk erinnert dich daran, wenn du die erste neue Rechnung beginnst.

Zurückgespielt wird nur in einen leeren Datenordner. Vorhandene Daten überschreibt der Befehl nie. Bricht er ab (Stick
abgezogen, Platte voll), gibst du ihn einfach noch einmal; bis dahin startet RechnungsWerk nicht. Einen älteren Stand
wählst du mit `--stand <Dateiname>` hinter dem Befehl – die Stände liegen in der Sicherung im Ordner `datenbank`.

**Auf demselben Rechner zurückspielen:** Beende RechnungsWerk und benenne den Ordner `%LOCALAPPDATA%\RechnungsWerk` um,
zum Beispiel in `RechnungsWerk-alt`. Dann weiter ab Punkt 2. Lösch den alten Ordner erst, wenn du geprüft hast, dass
alles da ist.

**Eine einzelne Datei** holst du ohne diesen Weg zurück: Öffne den Beleg und klick auf **Aus der Sicherung einsetzen**.

## Entfernen

1. Öffne die Einstellungen von Windows, dort **Apps**, such **RechnungsWerk** und wähle **Deinstallieren**.
2. Deine Daten bleiben in `%LOCALAPPDATA%\RechnungsWerk` liegen. Lösche den Ordner nur, wenn du die Belege nicht mehr
   aufbewahren musst.

## Häufige Probleme

**Windows blockiert die Setup-Datei ganz** (Meldung von „Smart App Control“): Smart App Control lässt nur signierte
Programme zu, und die Setup-Datei ist nicht signiert. Auf so einem Rechner lässt sich das Windows-Programm nicht
installieren – nimm dort die [Installation mit Docker](installation.md).

**Der Browser öffnet sich nicht:** Klick im kleinen Fenster auf **Im Browser öffnen** – oder tipp die Adresse, die dort
steht, in den Browser ein.

**Die Adresse ist nicht <http://localhost:5036>:** Nutzt ein anderes Programm schon diesen Port, nimmt RechnungsWerk
einen freien. Die Adresse steht im kleinen Fenster.

**Beim Start öffnet sich nur der Browser, kein neues Fenster:** RechnungsWerk läuft dann schon – sein Fenster liegt
vielleicht in der Taskleiste. Ein zweiter Start öffnet nur die Seite im Browser.

**Passwort vergessen:** Beende RechnungsWerk, öffne die Eingabeaufforderung (**Windows-Taste + R**, `cmd`, Enter) und gib
diesen Befehl mit deiner E-Mail-Adresse ein:

```
"%LOCALAPPDATA%\Programs\RechnungsWerk\RechnungsWerk.exe" --admin-passwort deine@adresse.de
```

Ein Fenster zeigt dir ein Einmal-Passwort. Starte RechnungsWerk, melde dich damit an und vergib ein neues. Der Vorgang
steht im Protokoll des Archivs.

**RechnungsWerk startet nicht:** Ein Fenster sagt, woran es liegt. Einzelheiten stehen im Datenordner unter `logs`.

**Soll RechnungsWerk mit Windows starten?** Bei der Installation gibt es dafür den Haken **Mit Windows starten**. Das
lohnt sich, wenn du den Eingangsordner nutzt oder die Sicherung auch laufen soll, ohne dass du daran denkst.
