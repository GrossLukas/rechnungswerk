# Das Archiv

Im Archiv liegen deine Rechnungen so, dass sie sich nicht mehr ändern und nicht mehr löschen lassen – E-Rechnungen
genauso wie eingescannte Papierrechnungen und PDF-Dateien. Alles an einem Ort, alles durchsuchbar.

Diese Seite erklärt, wie das Archiv arbeitet, was es absichert und wo seine Grenzen liegen.

## Rechnungen ablegen

Öffne **Archiv** und zieh die Dateien auf die Fläche – oder klick darauf und wähl sie aus. Bis zu 50 Dateien auf
einmal, jede bis 25 MB. Du siehst erst die Auswahl und bestätigst dann mit **archivieren**: Was im Archiv liegt, bleibt
dort.

Angenommen werden:

- **E-Rechnungen:** XRechnung (XML, UBL oder CII) und ZUGFeRD/Factur-X (PDF mit eingebettetem XML)
- **andere Belege:** PDF, JPG, PNG und TIFF – zum Beispiel Scans und Fotos von Papierrechnungen

Jede Datei bleibt genau so, wie sie angekommen ist, im Originalformat. Liegt dieselbe Datei schon im Archiv, entsteht
kein zweiter Beleg; RechnungsWerk zeigt dir den vorhandenen.

Bei E-Rechnungen liest RechnungsWerk Lieferant, Rechnungsnummer, Datum und Betrag aus der Datei. Diese Angaben lassen
sich nicht überschreiben. Bei allen anderen Belegen trägst du sie selbst ein – solange sie fehlen, steht am Beleg
**Angaben fehlen**. Die Auswahl **Angaben fehlen** über der Liste zeigt, was noch offen ist; mit **Nächster** gehst du
einen Beleg nach dem anderen durch.

Ob eine E-Rechnung bei dir ein- oder ausgegangen ist, steht nicht darin. RechnungsWerk erkennt es an den Angaben unter
**Einstellungen → Firma**: Trägt der Rechnungssteller deine USt-IdNr., deine Steuernummer oder deinen Firmennamen, hast
du die Rechnung selbst geschrieben. Stimmt das einmal nicht, stell am Beleg die **Richtung** um – Lieferant oder Kunde
wechselt dann mit.

Rechnungen, die du mit RechnungsWerk stellst, kommen von selbst ins Archiv – genau die Datei, die der Kunde bekommt. Wie
das geht, steht unter [Rechnungen schreiben](rechnungen.md).

### Vorhandene Rechnungen übernehmen

Du hast schon Rechnungen aus den letzten Jahren in einem Ordner liegen? Ein Administrator übernimmt sie in einem
Zug: **Einstellungen → Archiv → Vorhandene Rechnungen übernehmen**.

1. Trag den Ordner ein, zum Beispiel `C:\Buchhaltung\Rechnungen`. Unterordner gehören dazu.
2. **Prüfen** zählt, was dort liegt: wie viele Dateien übernommen würden und welche nicht – weil sie ein anderes
   Format haben, größer als 25 MB oder leer sind. Dabei ändert sich noch nichts. Auch Verknüpfungen, Ordner, die sich
   nicht lesen lassen, und zu wenig Speicherplatz stehen schon hier.
3. Passt die Zahl, wähle die **Richtung**: Eingang für Rechnungen an dich, Ausgang für Rechnungen von dir. Liegt beides
   in einem Ordner, übernimm die Unterordner einzeln.
4. Bestätige mit deinem Passwort. Die Übernahme läuft im Hintergrund weiter, auch wenn du die Seite schließt; den Stand
   siehst du, wenn du sie wieder öffnest.
5. **Liste speichern** gibt dir zu jeder Datei, die nicht oder nur mit Vorbehalt übernommen wurde, Name und Grund. Heb
   die Liste zu deinen Unterlagen auf: Was darin steht, liegt nicht im Archiv.

Was du dazu wissen solltest:

- **Deine Dateien bleiben, wo sie sind.** Ins Archiv kommt eine Kopie. Den alten Ordner kannst du danach behalten oder
  löschen – das Archiv braucht ihn nicht mehr.
- **Der Unterordner bleibt erhalten** und ist durchsuchbar: Liegt eine Rechnung unter `2023\Müller GmbH`, findest du sie
  über die Suche nach „Müller“ oder „2023“.
- **Bei E-Rechnungen entscheidet die Datei selbst**, ob sie ein- oder ausgegangen ist – an USt-IdNr., Steuernummer oder
  Name deiner Firma. Sieh vorher unter **Einstellungen → Firma** nach, ob dort beide Nummern stehen, die auf deinen
  Rechnungen vorkommen. Für alles andere gilt die Richtung, die du wählst.
- **Falsche Richtung gewählt?** Übernimm denselben Ordner noch einmal mit der richtigen. Kein Beleg kommt doppelt; die
  schon vorhandenen werden umgestellt. Was du an einem Beleg selbst geändert hast, bleibt.
- **Der Bestand gilt als erledigt.** Er steht nicht unter „Angaben fehlen“ und „Nicht gebucht“, sondern trägt den
  Zustand **Bestand**. Angaben kannst du trotzdem jederzeit nachtragen.
- **Nichts kommt doppelt.** Bricht die Übernahme ab – die Seite sagt dir das – oder kommen später Dateien dazu,
  startest du sie einfach noch einmal: Was schon im Archiv liegt, erkennt RechnungsWerk an der Prüfsumme.
- **Die Frist beginnt mit dem Archivieren**, nicht mit dem Rechnungsdatum. Eine Rechnung von 2021 bleibt also länger
  im Archiv, als das Gesetz verlangt. Kürzer als verlangt wird es so nie.
- **Was übernommen ist, bleibt.** Sieh dir die Zahl beim Prüfen an, bevor du bestätigst. Ein ganzes Laufwerk nimmt
  RechnungsWerk nicht an, und mehr als 50.000 Dateien auf einmal auch nicht – übernimm dann die Unterordner einzeln.

### Eingangsordner

RechnungsWerk kann einen Ordner beobachten, zum Beispiel den, in den dein Scanner speichert. Was dort landet, wird
archiviert, sobald es zwei Minuten unverändert liegt – so lange wartet RechnungsWerk, damit keine halb übertragene
Datei im Archiv landet. Einschalten kann das ein Administrator unter **Einstellungen → Archiv**.

- Der Ordner muss beim Einschalten leer sein. So landet nichts im Archiv, was nur zufällig dort lag.
- Archivierte Dateien verschiebt RechnungsWerk in den Unterordner `archiviert`. Dort kannst du sie löschen.
- Was sich nicht archivieren lässt, bleibt liegen oder kommt nach `fehler`: ein Format, das kein Beleg sein kann, oder
  eine Datei, deren Ende fehlt (abgebrochene Übertragung). Im Archiv steht dann oben ein Hinweis, und unter
  **Archiv → Kontrolle** steht, welche Datei es war und warum. Ändert sich die Datei, sieht RechnungsWerk sie neu an.
- Eine Datei, die du im Archiv als irrtümlich markiert hast, kommt auch dann nicht zurück, wenn sie noch einmal im
  Ordner landet.
- Gelesen werden nur Dateien direkt im Ordner, keine Unterordner. Sind `archiviert` oder `fehler` Verknüpfungen an
  einen anderen Ort, übernimmt RechnungsWerk nichts, bis dort wieder gewöhnliche Ordner liegen.

## Wiederfinden

Die Suche über der Liste findet Lieferant oder Kunde, Rechnungsnummer, Betrag, Dateiname und Notiz – bei übernommenen
Belegen auch den Unterordner, aus dem sie stammen. Groß oder klein und die Schreibweise der Umlaute sind egal: „Müller“
findest du auch mit „mueller“ und „muller“. Daneben wählst du aus: alle, Angaben fehlen, nicht gebucht, gebucht,
irrtümlich – und das Jahr.

Am Beleg siehst du die Datei selbst: PDF, JPG und PNG neben den Angaben (auf schmalen Bildschirmen über **Vorschau
öffnen**), E-Rechnungen als lesbare Rechnung. TIFF-Dateien gibt es nur zum Herunterladen. E-Rechnungen kannst du
außerdem mit dem KoSIT-Validator prüfen und drucken.

**Gebucht:** Mit dem Haken hältst du fest, dass ein Beleg in der Buchhaltung angekommen ist. Wer ihn wann gesetzt hat,
steht daneben und im Verlauf.

## Was sich ändern lässt – und was nicht

| | |
| --- | --- |
| Die Datei | nie |
| Belegnummer, Prüfsumme, Zeitpunkt, wer archiviert hat | nie |
| Angaben aus einer E-Rechnung | nie |
| Eingang oder Ausgang | ja – bei einer E-Rechnung wechselt Lieferant oder Kunde mit |
| Angaben, die du selbst eingetragen hast, Notiz, „gebucht“ | ja – jede Änderung steht mit altem und neuem Wert im Verlauf |
| Aufbewahrungsfrist | nur verlängern, nie verkürzen |

**Falsche Datei erwischt?** Löschen geht nicht. Markiere den Beleg unter **Weitere Aktionen** als irrtümlich und nenn
den Grund. Er verschwindet aus der normalen Liste, bleibt aber im Archiv – mit Grund, Zeitpunkt und Namen. Im Export
liegt er in einem eigenen Ordner.

## Aufbewahrung und Löschen

Jeder Beleg bekommt beim Archivieren seine Frist. Sie endet an einem 31. Dezember: so viele Jahre nach dem Jahr, in dem
der Beleg archiviert wurde, wie unter **Einstellungen → Archiv** eingestellt ist. Trägt die Rechnung ein Datum aus dem
Folgejahr, zählt dieses Jahr. Voreingestellt sind 10 Jahre, möglich sind 8 bis 30. Eine spätere Änderung der
Einstellung gilt nur für neue Belege.

Vor Ablauf der Frist lässt sich ein Beleg nicht löschen – von niemandem, auch nicht vom Administrator. Danach kann ein
Administrator ihn am Beleg unter **Weitere Aktionen** löschen. Die Datei und die Angaben verschwinden; im Protokoll
bleibt stehen, dass es den Beleg gab, wann er gelöscht wurde und von wem.

Wie lange du was aufbewahren musst, klärst du mit deiner Steuerberatung. Für Rechnungen gelten seit 2025 acht Jahre
(§ 14b UStG, § 147 AO), für anderes teils zehn.

## Protokoll, Kontrolle und Siegel

**Protokoll:** Unter **Archiv → Protokoll** steht lückenlos, was geschehen ist: archiviert, geändert, gebucht,
exportiert, kontrolliert, gesichert, Firmendaten, Versand, Einstellungen und Benutzer geändert – mit altem und neuem
Wert. Von Passwörtern steht dort nur, dass sie neu gesetzt wurden. Jeder Eintrag trägt die Prüfsumme seines Vorgängers.
Fehlt ein Eintrag oder wurde einer verändert, passt die Kette nicht mehr.

**Kontrolle:** RechnungsWerk rechnet einmal am Tag alles nach, solange es läuft – jede Datei gegen ihre Prüfsumme,
jeden Beleg gegen das Protokoll, das Protokoll gegen sich selbst. Unter **Archiv → Kontrolle** siehst du das Ergebnis
und startest die Kontrolle von Hand. Findet sie etwas, steht es im Archiv ganz oben. Von Hand geht es alle zehn
Minuten neu – nach einer Kontrolle mit Auffälligkeiten oder einer Änderung im Archiv schon früher.

**Fehlt eine Datei oder ist sie beschädigt?** Öffne den Beleg. Liegt im Sicherungsordner eine Kopie, setzt **Aus der
Sicherung einsetzen** sie zurück. Hast du die Datei noch woanders, leg sie einfach noch einmal ins Archiv. In beiden
Fällen zählt die Prüfsumme: Nur wenn sie stimmt, kommt die Datei wieder an ihren Platz. Ist sie nirgends mehr
aufzutreiben, bestätigt ein Administrator den Verlust am Beleg unter **Weitere Aktionen** und nennt den Grund. Der Beleg
bleibt mit seinen Angaben stehen; Kontrolle, Sicherung und Export nennen ihn dann nur noch, statt jedes Mal daran zu
scheitern.

Liegt im Archivordner eine Datei, zu der es keinen Beleg gibt – etwa nach einem Absturz mitten im Archivieren –, kann ein
Administrator sie auf der Seite **Kontrolle** als Beleg übernehmen. Was kein Beleg sein kann, sortiert er dort aus: Die
Datei wandert aus dem Archivordner in den Ordner `aussortiert` im Datenordner, und im Protokoll steht, was es war.
Gelöscht wird dabei nichts.

**Siegel:** Das Siegel ist der Stand des Protokolls in einer Zeile, zum Beispiel
`1234:9f2c…`. Wer es außerhalb von RechnungsWerk aufbewahrt, kann später beweisen, dass das Protokoll bis zu diesem
Eintrag unverändert ist: unter **Archiv → Kontrolle** das frühere Siegel eintragen und vergleichen. Unter
**Einstellungen → Archiv** kannst du eine Adresse eintragen, an die RechnungsWerk das Siegel täglich schickt – am
besten ein Postfach außerhalb des eigenen Hauses, etwa bei der Steuerberatung.

## Export

Unter **Archiv → Export** wählst du Jahr, Zeitraum und Richtung und bekommst eine ZIP-Datei: alle Belege im
Originalformat, eine Belegliste und das Protokoll als CSV (öffnen sich in Excel und LibreOffice), die Prüfsummen und
eine Erklärung. Das ist das Paket für die Steuerberatung oder eine Betriebsprüfung. Je Konto liegt immer nur ein
Export zum Herunterladen bereit; ein neuer ersetzt den vorigen.

Fehlt die Datei eines Belegs oder wurde sie verändert, hält der Export an und nennt den Beleg. Du entscheidest, ob du ihn
erst in Ordnung bringst oder ohne diese Datei exportierst. Dann steht der Beleg trotzdem in der Liste, und die Erklärung
im Export sagt, dass seine Datei fehlt.

## Sicherung

Trag unter **Einstellungen → Archiv** einen Ordner auf einem **anderen Laufwerk** ein – eine USB-Festplatte, ein
Netzlaufwerk, ein NAS. RechnungsWerk sichert dorthin von selbst: wenige Minuten nach jeder Änderung im Archiv und
mindestens einmal am Tag.

In der Sicherung liegen alle Belege im Originalformat, die Belegliste als CSV und die Stände der Datenbank der letzten
14 Tage. Die Belege lassen sich also auch ohne RechnungsWerk öffnen. Eine Datei `LIESMICH.txt` im Sicherungsordner
erklärt den Inhalt und das Zurückspielen.

- Die Sicherung ist **nicht verschlüsselt**. Bewahre das Laufwerk so sicher auf wie die Rechnungen selbst.
- RechnungsWerk sichert nur, solange es läuft und das Laufwerk erreichbar ist. Ist die letzte Sicherung älter als drei
  Tage oder fehlgeschlagen, steht das im Archiv oben.
- Eine Sicherung ersetzt kein zweites Exemplar außer Haus. Brennt das Büro, hilft die Festplatte daneben nicht.
- **Neue Festplatte unter demselben Pfad?** RechnungsWerk schreibt nur in einen Ordner, den es an seiner Kennung
  wiedererkennt. Fehlt sie, steht das als Meldung bei der Sicherung. Ist es wirklich ein neuer Datenträger, setzt ein
  Administrator unter **Einstellungen → Archiv** den Haken **Das ist ein neuer Datenträger – hierhin sichern** und
  bestätigt mit seinem Passwort. Erst dann wird dorthin gesichert.

Das Zurückspielen steht für das Windows-Programm unter
[Sicherung zurückspielen](windows.md#sicherung-zurückspielen), für Docker in der
[Installationsanleitung](installation.md#datensicherung).

## Wer was darf

Ein Administrator legt unter **Einstellungen → Benutzer** weitere Konten an. Jedes Konto bekommt ein Einmal-Passwort
und muss bei der ersten Anmeldung ein eigenes vergeben. Konten anlegen und alles, was einem Konto Zugang gibt oder
nimmt (Rolle, E-Mail-Adresse, Passwort, aktiv), bestätigt der Administrator mit seinem eigenen Passwort.

| | Nur lesen | Buchhaltung | Administrator |
| --- | :---: | :---: | :---: |
| Belege ansehen, herunterladen, exportieren | ✓ | ✓ | ✓ |
| Protokoll und Kontrolle ansehen | ✓ | ✓ | ✓ |
| Belege archivieren, Angaben pflegen, buchen, Kontrolle starten | | ✓ | ✓ |
| Rechnungen schreiben, stellen und versenden | | ✓ | ✓ |
| Datei aus der Sicherung wieder einsetzen | | ✓ | ✓ |
| Verlust einer Datei bestätigen | | | ✓ |
| Frist verlängern, nach Fristablauf löschen | | | ✓ |
| Vorhandene Rechnungen aus einem Ordner übernehmen | | | ✓ |
| Einstellungen, Benutzer, Sicherung | | | ✓ |

„Nur lesen“ passt zum Beispiel für die Steuerberatung oder eine Prüferin.

## Was das Archiv nicht kann

RechnungsWerk ist ein Werkzeug und **kein Steuer- oder Rechtsrat**. Es unterstützt dich dabei, die Anforderungen an
eine ordnungsgemäße Aufbewahrung (GoBD) zu erfüllen. Eine Zertifizierung oder ein Testat gibt es nicht.

- **Wer den Rechner selbst in der Hand hat, kann Dateien löschen.** RechnungsWerk verhindert Änderungen über seine
  eigene Oberfläche und sperrt sie in der Datenbank. Gegen jemanden, der den Datenordner von Hand löscht oder die
  Festplatte tauscht, hilft nur die Sicherung – und das Siegel beweist, was fehlt.
- **Kein Texterkennen:** In gescannten Belegen sucht RechnungsWerk nicht nach Text. Trag Lieferant, Nummer, Datum und
  Betrag ein, dann findest du sie wieder.
- **Kein Abruf aus dem Postfach:** Rechnungen aus E-Mails speicherst du und ziehst sie ins Archiv oder legst sie in
  den Eingangsordner.
- **Verfahrensdokumentation:** Die GoBD verlangen eine Beschreibung, wie bei dir Belege eingehen, geprüft, gebucht und
  aufbewahrt werden. Eine [Vorlage](verfahrensdokumentation.md) liegt bei; ausfüllen musst du sie selbst.
