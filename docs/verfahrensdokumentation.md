# Verfahrensdokumentation – Vorlage

Die GoBD verlangen eine Beschreibung, wie in deinem Betrieb Belege eingehen, geprüft, gebucht und aufbewahrt werden.
Diese Vorlage nimmt dir den Teil ab, der RechnungsWerk beschreibt. Alles in `[eckigen Klammern]` füllst du selbst aus;
was bei dir nicht zutrifft, streichst du.

Die Vorlage ist **kein Steuer- oder Rechtsrat** und ersetzt nicht die Abstimmung mit deiner Steuerberatung. Halte die
Beschreibung aktuell: Ändert sich der Ablauf oder die Programmversion, schreib eine neue Fassung und heb die alte auf.

---

## Verfahrensdokumentation zur Aufbewahrung von Rechnungen

| | |
| --- | --- |
| Unternehmen | `[Name, Anschrift]` |
| Steuernummer / USt-IdNr. | `[…]` |
| Fassung | `[Nummer]` vom `[Datum]`, gültig ab `[Datum]` |
| Verantwortlich | `[Name, Funktion]` |
| Erstellt von | `[Name]` |
| Freigegeben von | `[Name, Datum]` |

Frühere Fassungen: `[Nummer, gültig von – bis, Ablageort]`

### 1. Allgemeine Beschreibung

**1.1 Zweck.** Dieses Dokument beschreibt, wie eingehende und ausgehende Rechnungen bei `[Unternehmen]` angenommen,
geprüft, verbucht und bis zum Ende der gesetzlichen Aufbewahrungsfrist unveränderbar aufbewahrt werden.

**1.2 Geltungsbereich.** `[Standorte, Abteilungen, Belegarten – z. B. alle Eingangsrechnungen und alle mit RechnungsWerk
erstellten Ausgangsrechnungen]`

**1.3 Rechtsgrundlagen.** §§ 145–147 AO, § 14b UStG, §§ 238, 257 HGB (soweit anwendbar), GoBD (BMF-Schreiben vom
28.11.2019 in der jeweils geltenden Fassung).

**1.4 Beteiligte.**

| Aufgabe | Person / Stelle | Vertretung |
| --- | --- | --- |
| Posteingang, Scannen | `[…]` | `[…]` |
| Sachliche und rechnerische Prüfung | `[…]` | `[…]` |
| Rechnungen schreiben und stellen (Rolle „Buchhaltung“) | `[…]` | `[…]` |
| Archivieren und Angaben pflegen (Rolle „Buchhaltung“) | `[…]` | `[…]` |
| Buchen | `[…]` / Steuerberatung `[…]` | `[…]` |
| Verwaltung, Sicherung, Kontrolle (Rolle „Administrator“) | `[…]` | `[…]` |
| Einsicht ohne Änderungsrecht (Rolle „Nur lesen“) | `[z. B. Steuerberatung]` | |

### 2. Ablauf (Anwenderdokumentation)

**2.1 Eingang.**

- E-Rechnungen (XRechnung, ZUGFeRD/Factur-X) kommen per E-Mail an `[Postfach]`. `[Wer]` speichert die Datei
  unverändert und legt sie am selben Arbeitstag ins Archiv `[durch Hochladen / über den Eingangsordner <Pfad>]`.
- Papierrechnungen werden von `[Wer]` mit `[Gerät]` gescannt (`[Auflösung, Farbe]`), auf Vollständigkeit und
  Lesbarkeit geprüft und ins Archiv gelegt. Das Papier wird `[bis … aufbewahrt / nach … vernichtet]`.
- Rechnungen als PDF ohne XML werden wie eingegangen archiviert.

Maßgeblich ist bei E-Rechnungen die XML-Datei bzw. das PDF mit eingebettetem XML im Originalformat. Sie wird nicht
umgewandelt und nicht ausgedruckt aufbewahrt.

**2.2 Prüfung.** `[Wer]` prüft jede Rechnung sachlich und rechnerisch `[wie, wo dokumentiert]`. E-Rechnungen werden in
RechnungsWerk mit dem KoSIT-Validator gegen die XRechnung-Regeln geprüft; das Ergebnis steht am Beleg und im Protokoll.

**2.3 Erfassen.** Bei E-Rechnungen übernimmt RechnungsWerk Lieferant, Rechnungsnummer, Datum und Betrag aus der Datei;
diese Angaben lassen sich nicht ändern. Bei allen anderen Belegen trägt `[Wer]` sie ein. Belege ohne Angaben zeigt die
Auswahl „Angaben fehlen“; sie wird `[täglich / wöchentlich]` abgearbeitet.

**2.4 Buchen.** `[Wer]` bucht in `[Buchhaltungsprogramm / bei der Steuerberatung]`. Danach wird der Beleg in
RechnungsWerk als „gebucht“ markiert. `[Übergabe an die Steuerberatung: Export je Monat/Quartal über Archiv → Export]`

**2.5 Ausgangsrechnungen.** `[Wer]` schreibt Rechnungen, Gutschriften und Stornos in RechnungsWerk. Ein Entwurf bekommt
sofort seine Nummer aus dem fortlaufenden Nummernkreis und lässt sich bis zum Stellen ändern. Beim Stellen prüft
RechnungsWerk die Pflichtangaben und die Datei mit dem KoSIT-Validator, legt die fertige Datei ins Archiv und schreibt die
Rechnung fest. Ist der Prüfdienst nicht erreichbar, steht der Beleg als „nicht geprüft“ im Archiv; `[Wer]` holt die
Prüfung nach.

An den Kunden geht immer genau die archivierte Datei: `[per E-Mail aus RechnungsWerk / heruntergeladen und verschickt über
<Rechnungsportal, Mailprogramm, Post>]`. Der Versand aus RechnungsWerk steht mit Empfänger im Protokoll.

Gestellte Rechnungen lassen sich weder ändern noch löschen. Berichtigt wird mit einer Gutschrift oder einem Storno; beide
haben eine eigene Nummer und nennen die ursprüngliche Rechnung. Wird ein Entwurf gelöscht, entsteht eine Lücke im
Nummernkreis; Nummer, Kunde und Betrag stehen im Protokoll. `[Andere Wege für Ausgangsrechnungen]`

**2.6 Altbestand.** Rechnungen aus der Zeit vor der Einführung (`[Zeitraum, bisheriger Ablageort]`) wurden am
`[Datum]` von `[Wer]` über „Vorhandene Rechnungen übernehmen“ aus `[Ordner]` ins Archiv kopiert: `[Anzahl]` Dateien,
`[Anzahl]` nicht übernommen (`[Gründe, Verbleib; gespeicherte Liste als Anlage]`). Die Übernahme steht im Protokoll;
die Belege tragen den Zustand „Bestand“ und den ursprünglichen Unterordner als Herkunft. Der bisherige Ablageort wurde
`[aufbewahrt bis … / gelöscht am …]`. Die letzte Ausgangsrechnung aus `[bisheriges Programm]` hat die Nummer `[…]`; in
RechnungsWerk geht es mit `[…]` weiter.

**2.7 Korrekturen.** Eine archivierte Datei wird nie ersetzt. Irrtümlich Archiviertes wird mit Grund als irrtümlich
markiert und bleibt im Archiv. Geänderte Angaben stehen mit altem und neuem Wert, Zeitpunkt und Namen im Verlauf des
Belegs.

**2.8 Aufbewahrung und Löschung.** Die Frist beträgt `[10]` Jahre (Einstellung in RechnungsWerk) und endet jeweils am
31. Dezember. Nach Ablauf entscheidet `[Wer]`, ob ein Beleg gelöscht wird `[z. B. jährlich im Januar, nicht bei
laufender Prüfung oder offenem Rechtsstreit]`. Die Löschung steht im Protokoll.

**2.9 Zugriff für Prüfer.** Für eine Außenprüfung wird `[ein Konto mit der Rolle „Nur lesen“ eingerichtet / ein Export
übergeben]`. Der Export enthält die Belege im Originalformat, die Belegliste und das Protokoll als CSV sowie die
Prüfsummen.

### 3. Technik (Systemdokumentation)

**3.1 Programm.** RechnungsWerk, Version `[z. B. 1.2.0]`, betrieben als `[Windows-Programm auf <Rechner> / Docker auf
<Server>]`. Quellcode und Beschreibung: <https://github.com/GrossLukas/rechnungswerk>.

RechnungsWerk hat keine Kassenfunktion im Sinne des § 146a AO: Barzahlungen lassen sich darin weder erfassen noch
abwickeln, auch nicht über eine Einstellung. Bareinnahmen hält `[Unternehmen]` in `[Kassenbuch / offene Ladenkasse mit
Kassenbericht / Registrierkasse mit TSE]` fest.

**3.2 Ablage.** Jede Datei wird unverändert im Datenordner `[Pfad]` abgelegt. Ihr Dateiname ist ihre
SHA-256-Prüfsumme; die Datei ist schreibgeschützt. Die Angaben zum Beleg und das Protokoll stehen in einer
SQLite-Datenbank im selben Ordner.

**3.3 Unveränderbarkeit.**

- Die Oberfläche bietet für archivierte Dateien weder Ändern noch Löschen an.
- Die Datenbank weist Änderungen an den festen Angaben eines Belegs und jedes Löschen ab (Sperren in der Datenbank
  selbst, nicht nur im Programm).
- Jeder Vorgang steht im Protokoll, auch Änderungen an Firmendaten, Rechnungsnummer, Versand, Einstellungen und
  Benutzern mit altem und neuem Wert. Jeder Eintrag enthält die Prüfsumme seines Vorgängers; ein entfernter oder
  veränderter Eintrag fällt bei der Kontrolle auf.
- Die tägliche Kontrolle rechnet jede Datei gegen ihre Prüfsumme und jeden Beleg gegen das Protokoll nach.
- Das Siegel (Stand des Protokolls) wird `[täglich an <Adresse außerhalb des Betriebs> gesendet / monatlich von <Wer>
  notiert]`. Damit lässt sich später nachweisen, dass das Protokoll bis zu diesem Stand unverändert ist.

Grenze: Wer Zugriff auf den Rechner und den Datenordner hat, kann Dateien außerhalb von RechnungsWerk löschen. Das
verhindern die Maßnahmen unter 4.1; es fällt bei der Kontrolle auf, und die Sicherung stellt den Bestand wieder her.

**3.4 Berechtigungen.** Drei Rollen: „Nur lesen“, „Buchhaltung“, „Administrator“. Jede Person hat ein eigenes Konto
mit eigenem Passwort (mindestens 12 Zeichen); neue Konten müssen ihr Einmal-Passwort bei der ersten Anmeldung ändern.
Nach fünf Fehlversuchen ist ein Konto 15 Minuten gesperrt. Konten anlegen, Rollen ändern und die Ordner für Sicherung
und Eingang ändern bestätigt der Administrator mit seinem eigenen Passwort. Konten und Rollen: siehe 1.4.

**3.5 Zeit.** RechnungsWerk verwendet die Uhr des Rechners. Der Rechner gleicht seine Uhr mit `[Zeitquelle]` ab. Springt
die Uhr deutlich zurück oder weit vor, nimmt das Archiv nichts mehr an, bis ein Administrator die Uhrzeit bestätigt.

### 4. Betrieb (Betriebsdokumentation)

**4.1 Schutz des Rechners.** `[Standort, Zutritt, Bildschirmsperre, Festplattenverschlüsselung, Virenschutz, wer hat
ein Windows-Konto bzw. Server-Zugang]`

**4.2 Sicherung.** RechnungsWerk sichert automatisch nach `[Laufwerk / NAS, Pfad]`: wenige Minuten nach jeder Änderung
im Archiv und mindestens täglich, solange das Programm läuft. Gesichert werden alle Belege im Originalformat, die
Belegliste und die Stände der Datenbank der letzten 14 Tage. Zusätzlich: `[zweites Exemplar außer Haus – wie oft, wer,
wo]`. Die Sicherung ist nicht verschlüsselt und wird `[wie]` geschützt.

**4.3 Überwachung.** `[Wer]` sieht `[täglich / wöchentlich]` im Archiv nach Hinweisen (fehlgeschlagene Sicherung,
Auffälligkeiten der Kontrolle, nicht archivierte Dateien im Eingangsordner) und behebt die Ursache.

**4.4 Wiederherstellung.** Fehlt eine einzelne Datei, setzt `[Wer]` sie am Beleg aus der Sicherung wieder ein;
RechnungsWerk nimmt sie nur mit der richtigen Prüfsumme an. Ist eine Datei endgültig verloren, bestätigt ein
Administrator das am Beleg mit Grund; der Beleg selbst bleibt.
Das Zurückspielen der ganzen Sicherung ist in der Datei `LIESMICH.txt` im Sicherungsordner beschrieben. Es wurde
zuletzt am `[Datum]` von `[Wer]` erprobt; Ergebnis: `[…]`. Die Probe wird `[jährlich]` wiederholt. Nach einem
Zurückspielen prüft `[Wer]` die nächste Rechnungsnummer, bevor wieder Rechnungen geschrieben werden: Was nach dem Stand
der Sicherung entstand, fehlt, und keine Nummer darf doppelt vergeben werden.

**4.5 Updates.** Updates spielt `[Wer]` ein, nach einer Sicherung. Die Programmversion und das Datum stehen in
`[Änderungsnachweis]`. Ändert ein Update die Datenbank, legt RechnungsWerk vorher eine Kopie im Datenordner an.

**4.6 Wechsel des Systems.** Bei einem Wechsel werden alle Belege über den Export im Originalformat mit Belegliste,
Protokoll und Prüfsummen übergeben und im neuen System bis zum Fristende weiter aufbewahrt.

### 5. Kontrollen (internes Kontrollsystem)

| Kontrolle | Wer | Wie oft | Nachweis |
| --- | --- | --- | --- |
| Alle eingegangenen Rechnungen sind archiviert | `[…]` | `[…]` | `[…]` |
| Keine Belege mit fehlenden Angaben | `[…]` | `[…]` | Auswahl „Angaben fehlen“ ist leer |
| Kontrolle des Archivs ohne Auffälligkeiten | `[…]` | `[…]` | Archiv → Kontrolle |
| Sicherung aktuell | `[…]` | `[…]` | Einstellungen → Archiv |
| Siegel außerhalb abgelegt | `[…]` | `[…]` | `[…]` |
| Konten und Rollen noch richtig | `[…]` | `[…]` | Einstellungen → Benutzer |
| Probe der Wiederherstellung | `[…]` | `[…]` | `[…]` |
