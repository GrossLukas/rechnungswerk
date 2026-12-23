# RechnungsWerk

Freie Web-App für deutsche E-Rechnungen – aus Spaß gebaut und für alle, auch für Privatpersonen.
RechnungsWerk läuft auf deinem eigenen Rechner oder Server: E-Rechnungen ansehen und drucken, mit dem offiziellen
KoSIT-Validator prüfen, eigene Rechnungen als XRechnung oder ZUGFeRD erstellen und per E-Mail verschicken – und alle
Rechnungen unveränderbar archivieren, E-Rechnungen wie eingescannte Belege.

**[Für Windows herunterladen](https://github.com/GrossLukas/rechnungswerk/releases/latest)** ·
[Anleitung für Windows](docs/windows.md) · [Installation mit Docker](docs/installation.md)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/rechnungen-dark.png">
  <img src="docs/screenshots/rechnungen-light.png" alt="Rechnungsliste von RechnungsWerk mit Seitenleiste: Rechnungen mit Nummer, Kunde, Datum, Betrag und Status – Entwurf, Offen, Überfällig, Bezahlt oder Gutschrift; darüber, was insgesamt offen ist">
</picture>

*English summary below.*

## Was RechnungsWerk kann

- **Anzeigen & Drucken** – ohne Anmeldung: XRechnung (UBL oder CII, XML) oder ZUGFeRD/Factur-X (PDF mit
  eingebettetem XML, auch das alte ZUGFeRD 1.0) hochladen und als gut lesbare Rechnung sehen – mit allem, was in der
  Datei steht: Bezug auf frühere Rechnungen, abweichender Zahlungsempfänger, Skonto mit Datum, Rabatte, Unterpositionen,
  Steuern, Summen, Bankverbindung. Anhänge lassen sich speichern. Was sich nicht zuordnen oder auswerten lässt, wird
  ausgewiesen statt weggelassen. Drucken geht über den Browser. Nichts wird gespeichert.
- **Offiziell prüfen** – ohne Anmeldung: Prüfung mit dem [KoSIT-Validator](https://github.com/itplr-kosit/validator)
  und der offiziellen [XRechnung-Konfiguration](https://github.com/itplr-kosit/validator-configuration-xrechnung).
  Du siehst, ob die Rechnung gültig ist, und jeden Fehler bzw. jede Warnung mit Regel-ID, Fundstelle und einer
  kurzen deutschen Erklärung.
- **Rechnungen schreiben** – mit Anmeldung: Rechnung, Abschlags- und Schlussrechnung, Gutschrift und Storno mit
  fortlaufenden Nummern. Dazu Kunden, Artikel, Logo, Rabatte, Skonto, Anhänge, Leistungsdatum oder -zeitraum für die
  ganze Rechnung oder je Position, Überweisung oder SEPA-Lastschrift. Die Umsatzsteuer kennt neben 19 % und 7 % auch
  Kleinunternehmer (§ 19 UStG), steuerfreie Leistungen, § 13b, Photovoltaik mit 0 %, Differenzbesteuerung (§ 25a),
  Lieferungen in die EU und Ausfuhren.
- **Rechnungen stellen** – in einem Schritt: RechnungsWerk prüft die Pflichtangaben und die Datei mit dem
  KoSIT-Validator, archiviert sie und schreibt die Rechnung fest. Heraus kommt **ZUGFeRD/Factur-X EN 16931** (PDF/A-3
  mit eingebettetem XML), **XRechnung 3.0 UBL** (Standard für Behörden) oder **XRechnung CII**. Verschicken kannst du
  sie direkt per E-Mail über dein eigenes Postfach oder selbst, zum Beispiel über ein Rechnungsportal. Danach siehst
  du, was offen, überfällig und bezahlt ist. Einzelheiten: [Rechnungen schreiben](docs/rechnungen.md).
- **Archivieren** – mit Anmeldung: Eingangs- und Ausgangsrechnungen an einem Ort, E-Rechnungen (XML, ZUGFeRD-PDF)
  ebenso wie PDF, JPG, PNG und TIFF. Jede Datei bleibt im Originalformat, lässt sich nicht ändern und vor Ablauf der
  Aufbewahrungsfrist (8 bis 30 Jahre, voreingestellt 10) nicht löschen. Dazu: Suche, Vorschau, Bearbeitungsstand
  („gebucht“), lückenloses Protokoll mit verketteten Prüfsummen, tägliche Kontrolle aller Dateien, Export als ZIP für
  Steuerberatung und Betriebsprüfung, automatische Sicherung auf ein zweites Laufwerk, Eingangsordner für Scanner,
  Übernahme vorhandener Rechnungen aus einem Ordner samt Unterordnern und drei Rollen (Nur lesen, Buchhaltung,
  Administrator). Einzelheiten und Grenzen: [Das Archiv](docs/archiv.md).

Die erzeugten Dateien werden in den automatischen Tests mit dem KoSIT-Validator geprüft (siehe [Entwicklung](#entwicklung)).
Angebote, Mahnungen, wiederkehrende Rechnungen, eine Kasse und eine DATEV-Schnittstelle gibt es nicht.

<table>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/anzeigen-dark.png">
        <img src="docs/screenshots/anzeigen-light.png" alt="Anzeigen: hochgeladene XRechnung als lesbare Rechnung mit Rechnungssteller, Rechnungsempfänger, Käuferreferenz und Positionen">
      </picture>
    </td>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/pruefen-dark.png">
        <img src="docs/screenshots/pruefen-light.png" alt="Prüfen: Prüfbericht des KoSIT-Validators für eine fehlerhafte Rechnung – nicht gültig, Funde nach Fehlern und Warnungen gruppiert, jeweils mit Regel-ID wie BR-DE-15, deutscher Erklärung und Fundstelle">
      </picture>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/bearbeiten-dark.png">
        <img src="docs/screenshots/bearbeiten-light.png" alt="Rechnung bearbeiten: Kunde, Rechnungsdatum, Leistungszeitraum, Fälligkeit und Positionen mit Menge, Einheit, Preis und Umsatzsteuersatz">
      </picture>
    </td>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/rechnung-dark.png">
        <img src="docs/screenshots/rechnung-light.png" alt="Bezahlte Rechnung an eine Behörde mit Leitweg-ID: Herunterladen, PDF ansehen, erneut senden, kopieren, gutschreiben oder stornieren; darunter Status, Zeitpunkt des Versands und der Verweis auf den Beleg im Archiv">
      </picture>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/archiv-dark.png">
        <img src="docs/screenshots/archiv-light.png" alt="Archiv: Liste der Belege mit Lieferant, Rechnungsnummer, Datum, Format und Betrag; dahinter der Stand gebucht, nicht gebucht oder Angaben fehlen. Darüber die Ablage für neue Dateien, die Suche und die Auswahl">
      </picture>
    </td>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/beleg-dark.png">
        <img src="docs/screenshots/beleg-light.png" alt="Beleg im Archiv: eine eingegangene XRechnung als lesbare Rechnung, darüber Belegnummer, Zeitpunkt des Archivierens, Aufbewahrungsfrist, Richtung, Notiz und der Haken für gebucht">
      </picture>
    </td>
  </tr>
</table>

## Installieren

- **Windows-Programm:** eine Setup-Datei, ohne Docker und ohne Befehle – für einen einzelnen Rechner.
  [Herunterladen](https://github.com/GrossLukas/rechnungswerk/releases/latest) und nach der
  [Anleitung für Windows](docs/windows.md) installieren.
- **Docker:** für Server und für Windows, macOS und Linux – Schritt für Schritt in der
  [Installationsanleitung](docs/installation.md).

## Schnellstart mit Docker Compose

Voraussetzung: Docker mit Compose-Plugin.

```bash
git clone https://github.com/GrossLukas/rechnungswerk.git
cd rechnungswerk
docker compose up -d --build
```

Danach läuft RechnungsWerk unter <http://localhost:8080>. Der Validator läuft als eigener Dienst im internen
Docker-Netz und ist von außen nicht erreichbar.

**Ersteinrichtung:** Beim ersten Start legt RechnungsWerk einen einmaligen Einrichtungscode im Datenordner ab.
So kann niemand, der eine frisch gestartete Instanz im Netz findet, das erste Konto anlegen. Den Code zeigst du an mit

```bash
docker compose exec web cat /data/setup-code.txt
```

Unter <http://localhost:8080/einrichtung> legst du mit diesem Code dein Konto und dein Firmenprofil an. Danach ist
die Einrichtung gesperrt und die Code-Datei gelöscht.

## Konfiguration

Die Einstellungen kommen aus Umgebungsvariablen (oder `appsettings.json`):

| Variable | Bedeutung | Standard |
| --- | --- | --- |
| `Data__Path` | Datenordner für SQLite-Datenbank, archivierte Belege, DataProtection-Schlüssel und Einrichtungscode | im Container `/data`, im Windows-Programm `%LOCALAPPDATA%\RechnungsWerk` |
| `Validator__Url` | Adresse des KoSIT-Validators im Daemon-Modus | in Compose `http://validator:8080/` |
| `Validator__TimeoutSeconds` | Wartezeit auf das Prüfergebnis | `60` |
| `SourceCode__Url` | Link „Quellcode“ in der Fußzeile (siehe [Lizenz](#lizenz)) | leer |
| `ASPNETCORE_HTTP_PORTS` | Port im Container | `8080` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` hinter einem Reverse Proxy, damit die App das Original-Protokoll kennt | aus |

### HTTPS

RechnungsWerk selbst spricht nur HTTP, und Compose gibt Port 8080 nur lokal frei (`127.0.0.1:8080`). Für den Zugriff
von anderen Geräten gehört ein Reverse Proxy mit HTTPS davor. Mit [Caddy](https://caddyserver.com) genügt diese
`docker-compose.override.yml` neben der `docker-compose.yml`:

```yaml
services:
  web:
    environment:
      ASPNETCORE_FORWARDEDHEADERS_ENABLED: "true"

  proxy:
    image: caddy:2
    restart: unless-stopped
    command: caddy reverse-proxy --from rechnungen.example.org --to web:8080
    ports:
      - "80:80"
      - "443:443"
    volumes:
      - caddy-data:/data
    networks:
      - frontend

volumes:
  caddy-data:
```

Trag statt `rechnungen.example.org` den Namen ein, unter dem die anderen Geräte den Server erreichen, und starte mit
`docker compose up -d`.

- **Nur im eigenen Netz:** Häng `--internal-certs` an den Befehl an. Caddy stellt das Zertifikat dann selbst aus, und die
  anderen Geräte müssen seinem Stammzertifikat vertrauen. Du holst es mit
  `docker compose cp proxy:/data/caddy/pki/authorities/local/root.crt .`
- **Aus dem Internet:** Zeigt der Name auf den Server und sind die Ports 80 und 443 offen, holt Caddy ein öffentliches
  Zertifikat. Eine Anmeldung mit zweitem Faktor hat RechnungsWerk nicht – sicherer ist der Zugriff über ein VPN.

Mit einem anderen Proxy (nginx, Traefik …): Setze ebenfalls `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, gib `Host` und
`X-Forwarded-Proto` weiter und lass WebSockets durch.

### E-Mail-Versand

Den Versand richtest du nach der Anmeldung unter **Einstellungen → Versand** ein. Mit „Testmail senden“ prüfst du die
Angaben, bevor die erste Rechnung rausgeht. Es gibt zwei Wege:

- **SMTP-Server** – mit Benutzername und Passwort deines Postfachs, für die meisten Anbieter. Übliche Ports: 587 mit
  STARTTLS oder 465 mit SSL/TLS. „Keine Verschlüsselung“ ist nur für Mailserver im eigenen Netz gedacht.
- **Microsoft 365** – ohne Passwort. Du meldest RechnungsWerk einmal in deinem Microsoft 365 an; wie das geht, steht unter
  [Rechnungen über Microsoft 365 verschicken](docs/microsoft-365.md).

Die Anmeldung mit Passwort lassen nicht mehr alle Anbieter zu:

- **Microsoft 365** schaltet sie ab Ende Januar 2027
  [nach und nach ab](https://techcommunity.microsoft.com/blog/exchange/reminder-smtp-auth-basic-authentication-will-be-disabled-by-default-soon/4583078).
  Nimm dort gleich den Weg ohne Passwort.
- **Gmail** verlangt ein [App-Passwort](https://support.google.com/accounts/answer/185833); dafür muss die Bestätigung
  in zwei Schritten aktiv sein. In Firmen- und Schulkonten fehlt die Möglichkeit teils.
- **Outlook.com, Hotmail und Live** nehmen seit September 2024
  [keine Anmeldung mit Passwort](https://support.microsoft.com/en-us/topic/c5d65390-9676-4763-b41f-d7986499a90d) mehr an;
  der Weg über Microsoft 365 steht privaten Konten nicht offen.
- Geht es bei deinem Anbieter nicht, stell die Rechnung trotzdem in RechnungsWerk, lade sie herunter und verschick sie
  aus deinem Mailprogramm. Festgeschrieben und archiviert ist sie schon beim Stellen.

Passwort und Schlüssel werden mit ASP.NET Core DataProtection verschlüsselt gespeichert und nie wieder angezeigt.
Typische Fehler (Anmeldung abgelehnt, falscher Port, abgelaufener Schlüssel …) übersetzt RechnungsWerk in verständliche
Hinweise.

### Datensicherung

Alles Wichtige liegt im Datenordner (`/data`, in Compose das Volume `rechnungswerk_rechnungswerk-data`):

- `rechnungswerk.db` (mit `-wal`/`-shm`) – Firmenprofil, Kunden, Artikel, Rechnungen, Konten, die Angaben zu den
  Belegen und das Protokoll des Archivs
- `archive/` – die archivierten Dateien im Originalformat, nach Jahr abgelegt
- `keys/` – DataProtection-Schlüssel; ohne sie lässt sich der gespeicherte Zugang für den Mailversand nicht mehr
  entschlüsseln (du trägst Passwort oder Schlüssel dann neu ein), und alle müssen sich neu anmelden

**Sicherung des Archivs:** Unter **Einstellungen → Archiv** trägst du einen Ordner auf einem anderen Laufwerk ein.
RechnungsWerk sichert dorthin von selbst – wenige Minuten nach jeder Änderung im Archiv und mindestens einmal am Tag:
alle Belege, eine Belegliste als CSV und die Stände der Datenbank der letzten 14 Tage. Die Schlüssel sind bewusst nicht
dabei. Zurückgespielt wird mit `--wiederherstellen <Ordner>` in einen leeren Datenordner; die Datei `LIESMICH.txt` in
der Sicherung nennt den genauen Befehl.

**Komplettsicherung:** Den ganzen Datenordner sicherst du bei gestoppter Web-App. Die Befehle für Docker stehen in der
[Installationsanleitung](docs/installation.md#datensicherung). Die Schlüssel liegen unverschlüsselt im Datenordner –
schütze die Sicherung entsprechend. Wer eine ältere Komplettsicherung zurückspielt, ersetzt damit auch das Archiv.

### Befehle

| Aufruf | Wirkung |
| --- | --- |
| `--wiederherstellen <Ordner>` | spielt den neuesten Stand einer Sicherung des Archivs in einen leeren Datenordner zurück und rechnet jede Datei nach; mit `--stand <Dateiname>` einen bestimmten Stand aus dem Ordner `datenbank` |
| `--admin-passwort <E-Mail>` | macht das Konto zum aktiven Administrator und gibt ihm ein Einmal-Passwort – für den Fall, dass sich niemand mehr anmelden kann |
| `--beenden` | nur Windows-Programm: beendet die laufende Instanz geordnet |

Im Windows-Programm stehen die Befehle hinter `RechnungsWerk.exe`, in Docker hinter
`docker compose run --rm web` (bei gestopptem Dienst `web`).

## Datenschutz

- Alles bleibt auf deinem Rechner oder Server: Datenbank, Schlüssel, erzeugte Rechnungen und archivierte Belege
  verlassen ihn nicht – außer in die Sicherung, die du selbst einrichtest.
- Dateien unter „Anzeigen“ und „Prüfen“ werden nur im Arbeitsspeicher verarbeitet und nicht gespeichert.
- Die Prüfung läuft über den eigenen Validator-Dienst; dabei wird nichts an fremde Server geschickt.
- Keine Tracker, keine Analyse, keine Schriften oder Skripte von fremden Servern.
- E-Mails gehen ausschließlich über den Weg, den du einrichtest: deinen SMTP-Server oder dein Microsoft 365.
- Das Windows-Programm ist nur von dem Rechner aus erreichbar, auf dem es läuft.

## Rechtliches

- Seit dem 1. Januar 2025 müssen Unternehmen in Deutschland E-Rechnungen **empfangen** können.
- Die Pflicht zum **Ausstellen** kommt stufenweise: ab 2027 für Unternehmen mit mehr als 800.000 € Vorjahresumsatz,
  ab 2028 für alle. Ausnahmen gibt es unter anderem für Kleinbetragsrechnungen bis 250 € und für Kleinunternehmer.
- Rechnungen an Behörden laufen in der Regel als XRechnung mit Leitweg-ID.
- Rechnungen sind acht Jahre aufzubewahren (§ 14b UStG, § 147 AO), E-Rechnungen im Originalformat und so, dass sie
  sich nicht unbemerkt ändern lassen. Dazu gehört eine Verfahrensdokumentation; eine
  [Vorlage](docs/verfahrensdokumentation.md) liegt bei.

RechnungsWerk ist ein Werkzeug und **kein Steuer- oder Rechtsrat**. Das Archiv unterstützt dich dabei, die
Anforderungen an die Aufbewahrung (GoBD) zu erfüllen; eine Zertifizierung oder ein Testat gibt es nicht. Ob deine
Rechnungen alle Pflichtangaben enthalten und wie du sie aufbewahren musst, klärst du im Zweifel mit deiner
Steuerberatung.

## Entwicklung

Voraussetzungen: [.NET 10 SDK](https://dotnet.microsoft.com/download), für die Validator-Tests zusätzlich Java 17
oder neuer.

```bash
dotnet restore
dotnet build
dotnet test
dotnet run --project src/RechnungsWerk.Web
```

Die App läuft dann unter <http://localhost:5036>, die Daten landen in `src/RechnungsWerk.Web/App_Data/`.

Aufbau:

- `src/RechnungsWerk.Core` – Rechnungsmodell, Steuerberechnung, Lesen und Schreiben von XRechnung/ZUGFeRD,
  sichtbares PDF, Prüfbericht, Mailversand, Dateierkennung und Fristen des Archivs (ohne Oberfläche)
- `src/RechnungsWerk.Web` – Blazor Web App (Interactive Server), EF Core mit SQLite, ASP.NET Core Identity, Archiv
  mit Protokoll, Kontrolle, Sicherung und Eingangsordner
- `tests/RechnungsWerk.Tests` – xUnit-Tests
- `build/package-windows.ps1` und `installer/` – das Windows-Programm und sein Installationsprogramm

**Validator-Tests:** Lade `validator-1.6.3-standalone.jar` aus den
[Validator-Releases](https://github.com/itplr-kosit/validator/releases) und
`xrechnung-3.0.2-validator-configuration-2026-08-31.zip` aus den
[Konfigurations-Releases](https://github.com/itplr-kosit/validator-configuration-xrechnung/releases), entpacke die
Konfiguration und starte den Daemon:

```bash
java -jar validator-1.6.3-standalone.jar -s konfiguration/scenarios.xml -r konfiguration -D -G -H 127.0.0.1 -P 8081
RECHNUNGSWERK_VALIDATOR_URL=http://127.0.0.1:8081/ dotnet test
```

Ohne `RECHNUNGSWERK_VALIDATOR_URL` werden diese Tests übersprungen. In der CI laufen sie gegen das Validator-Image.

**Durchlauf im Browser:** `FirstDayTests` bedient ein laufendes RechnungsWerk mit dem installierten Chrome oder Edge:
einrichten, Rechnung stellen, Beleg archivieren, sichern – und nach Update oder Wiederherstellen nachsehen, ob alles noch
da ist. Ohne `RECHNUNGSWERK_APP_URL` wird er übersprungen. In der CI läuft er gegen die Container und gegen das frisch
installierte Windows-Programm.

Datenbankänderungen kommen als EF-Core-Migration dazu (`dotnet tool restore`, dann
`dotnet dotnet-ef migrations add <Name> --project src/RechnungsWerk.Web --output-dir Data/Migrations`).

**Windows-Programm bauen** (unter Windows, mit [Inno Setup 6](https://jrsoftware.org/isinfo.php)):

```
powershell -ExecutionPolicy Bypass -File build\package-windows.ps1
```

Das Skript baut RechnungsWerk mit eigener .NET-Laufzeit, lädt Validator, XRechnung-Konfiguration und die
Java-Laufzeit (Eclipse Temurin) aus den offiziellen Veröffentlichungen, prüft ihre SHA-256-Prüfsummen und erzeugt
`artifacts\RechnungsWerk-Setup-<Version>.exe`. Gibt es .NET oder Java schon neuer oder ist zu einem NuGet-Paket eine
Sicherheitslücke bekannt, bricht es ab.

Beiträge sind willkommen – siehe [CONTRIBUTING.md](CONTRIBUTING.md). Sicherheitslücken bitte nach
[SECURITY.md](SECURITY.md) melden.

## Lizenz

RechnungsWerk steht unter der [GNU Affero General Public License v3.0](LICENSE). Wer RechnungsWerk verändert und
anderen über ein Netzwerk anbietet, muss ihnen den Quellcode der veränderten Fassung zugänglich machen – dafür gibt
es die Einstellung `SourceCode__Url`.

Verwendete Komponenten (jeweils unter eigener Lizenz):

- [KoSIT-Validator](https://github.com/itplr-kosit/validator) und
  [XRechnung-Konfiguration](https://github.com/itplr-kosit/validator-configuration-xrechnung) – Apache-2.0.
  Sie liegen nicht im Repository; das Validator-Image lädt sie beim Bau aus den offiziellen Releases und prüft die
  SHA-256-Prüfsummen.
- [PDFsharp-extended](https://github.com/KDS/PDFsharp/tree/pdfsharp-6-2-1-extended) (Abwandlung von PDFsharp, für PDF/A-3) und [MailKit](https://github.com/jstedfast/MailKit) – MIT
- Schrift Liberation Sans – SIL Open Font License (siehe `src/RechnungsWerk.Core/Pdf/Fonts/OFL.txt`)
- Das Windows-Programm bringt außerdem die .NET-Laufzeit (MIT) und für den Prüfdienst
  [Eclipse Temurin](https://adoptium.net) (GPLv2 mit Classpath Exception) mit. Alle Bausteine mit Urheber und Lizenz
  stehen nach der Installation im Programmordner unter `Lizenzen\Drittanbieter.txt`.

---

## English summary

RechnungsWerk is a free, self-hosted web app for German e-invoices (XRechnung and ZUGFeRD/Factur-X), built for fun and
for everyone, private individuals included. It can display and print incoming e-invoices, validate them with the
official KoSIT validator (running as a separate internal service), and create invoices, partial and final invoices,
credit notes and cancellations as ZUGFeRD EN 16931 PDF/A-3 or XRechnung 3.0 UBL/CII. Issuing an invoice validates,
archives and locks it in one step; you can send it through your own SMTP server or Microsoft 365, or download it.
RechnungsWerk also archives incoming and outgoing invoices – e-invoices as well as PDFs and scans – in their original
format: files cannot be changed or deleted before their retention period ends, every action is recorded in a
hash-chained journal, a daily check verifies every file, and the archive is backed up automatically to a second drive.

Quick start: `docker compose up -d --build`, open <http://localhost:8080>, read the one-time setup code with
`docker compose exec web cat /data/setup-code.txt` and create the first account at `/einrichtung`.
A step-by-step installation guide for Windows, macOS and Linux (in German) is in [docs/installation.md](docs/installation.md);
a [Windows installer](https://github.com/GrossLukas/rechnungswerk/releases/latest) that needs no Docker is described in
[docs/windows.md](docs/windows.md).
All data stays on your server. The user interface is German only. RechnungsWerk is not tax or legal advice.
License: AGPL-3.0; the KoSIT validator and its XRechnung configuration are Apache-2.0.
