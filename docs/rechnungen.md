# Rechnungen schreiben

RechnungsWerk schreibt Rechnungen, Abschlags- und Schlussrechnungen, Gutschriften und Stornos – als E-Rechnung, die dein
Kunde ansehen, drucken und einlesen kann. Diese Seite erklärt den Weg vom Entwurf bis zur bezahlten Rechnung.

RechnungsWerk ist **kein Steuerrat**. Ob du den richtigen Steuersatz gewählt hast, weiß nur du oder deine
Steuerberatung.

## Bevor du anfängst

Unter **Einstellungen → Firma** steht, was auf jede Rechnung kommt:

- **Name, Anschrift, Ansprechperson, Telefon, E-Mail** – ohne sie lehnen viele Empfänger eine E-Rechnung ab.
- **USt-IdNr. oder Steuernummer** – eine davon muss auf jede Rechnung. Trag am besten beide ein.
- **Kleinunternehmer (§ 19 UStG)** – mit diesem Haken weist RechnungsWerk keine Umsatzsteuer aus und schreibt den Grund
  dazu.
- **Eingetragene Firma** – Registergericht, Registernummer, Geschäftsführung und Sitz. Bei GmbH, UG, OHG, KG und e. K.
  gehören sie auf den Geschäftsbrief, also auch auf die Rechnung.
- **Bank** – IBAN für Überweisungen, Gläubiger-ID nur für Lastschriften. Läuft das Konto auf einen anderen Namen als die
  Firma, trag den Kontoinhaber ein: Banken vergleichen ihn bei jeder Überweisung und warnen deinen Kunden sonst.
- **Nummer, Zahlungsziel, Format** – die Vorgaben für neue Rechnungen.
- **Logo** – PNG oder JPEG, höchstens 1 MB.

Willst du Rechnungen direkt aus RechnungsWerk mailen, richte unter **Einstellungen → Versand** dein Postfach ein. Was
einzelne Anbieter verlangen, steht im [README](../README.md#e-mail-versand); für Microsoft 365 gibt es eine
[eigene Anleitung](microsoft-365.md).

## Eine Rechnung stellen

1. Leg unter **Rechnungen → Kunden** den Kunden an. Was du oft verkaufst, kannst du unter **Artikel** speichern.
2. Klick auf **Neue Rechnung**, wähl den Kunden und trag die Positionen ein. Unter **Weitere Angaben** stehen
   Zahlungsart, Skonto, Bestellnummer, eine andere Lieferanschrift, Hinweis und Anhänge.
3. **Entwurf speichern.** Die Rechnung bekommt ihre Nummer. Sie lässt sich noch ändern, als PDF ansehen (mit dem Vermerk
   „Entwurf“) und löschen.
4. Fehlt etwas, steht es oben auf der Seite – mit dem Weg dorthin, wo du es ergänzt. Mit **Prüfen** läuft die amtliche
   Prüfung schon vorab.
5. Klick auf **Rechnung stellen**, wähl das Format und wie sie zum Kunden kommt: per E-Mail von hier, oder du
   verschickst sie selbst.

Wann du geleistet hast, gehört auf jede Rechnung – auch wenn es der Tag der Rechnung war. Gilt für alles derselbe Tag oder
Zeitraum, trägst du ihn einmal ein. Rechnest du Leistungen aus verschiedenen Monaten zusammen ab, wähl unter **Leistung**
die Einstellung **je Position**: Dann nennt jede Position ihre eigene Zeit.

Beim Stellen prüft RechnungsWerk die Rechnung noch einmal, legt die fertige Datei ins [Archiv](archiv.md) und schreibt
die Rechnung fest. Ab da gibt es genau eine Datei, und nur sie geht an den Kunden. Ändern oder löschen lässt sie sich
nicht mehr – ein Fehler wird mit Gutschrift oder Storno berichtigt.

Arbeitet ihr zu mehreren, überschreibt niemand still die Änderung eines anderen: Hat jemand den Entwurf inzwischen
geändert, siehst du ihn dir vor dem Stellen noch einmal an; ist er schon gestellt, geht keine zweite E-Mail hinaus.

Läuft der Prüfdienst gerade nicht, kannst du die Rechnung trotzdem stellen. RechnungsWerk sagt dir dann, dass sie nicht
amtlich geprüft ist; am Beleg im Archiv holst du die Prüfung nach.

Geht die E-Mail nicht raus, ist die Rechnung trotzdem gestellt; in der Liste steht dann **Versand fehlgeschlagen**.
Versuch es mit **Per E-Mail senden** noch einmal, oder klick in der Meldung auf **Ich verschicke sie selbst**.

### Welches Format?

| Dein Kunde | Format |
| --- | --- |
| Firma, Verein, Privatperson | **ZUGFeRD / Factur-X (PDF)** – sieht aus wie eine normale PDF-Rechnung und enthält die Daten für die Buchhaltung |
| Behörde | **XRechnung (UBL)** – reines XML, mit der Leitweg-ID des Kunden |
| verlangt ausdrücklich „CII“ | **XRechnung (CII)** |

Bei neuen Installationen ist ZUGFeRD voreingestellt. Hat ein Kunde eine Leitweg-ID, nimmt RechnungsWerk von selbst die
XRechnung. Am Kunden kannst du ein Format fest einstellen, beim Stellen jedes Mal ein anderes wählen.

Eine XRechnung lässt sich ohne Programm nicht lesen. Für dich selbst oder zum Ausdrucken gibt es **PDF ansehen**; die
Rechnung im Sinn des Gesetzes ist aber die XML-Datei.

## Abschlag und Schlussrechnung

Bei größeren Aufträgen stellst du zwischendurch Abschläge und rechnest am Ende ab:

1. **Abschlag:** Neue Rechnung mit der Art **Abschlagsrechnung**. Weißt du schon, wann du leistest, trag es ein – der
   Monat als Zeitraum reicht. Sonst bleibt das Feld leer, und auf der Rechnung steht „noch nicht vereinbart“.
2. **Schlussrechnung:** Neue Rechnung mit der Art **Schlussrechnung**. Trag die **ganze** Leistung ein, nicht nur den
   Rest. RechnungsWerk schlägt die bezahlten Abschläge des Kunden vor und zieht die ausgewählten samt ihrer Steuer ab.

Hat der Kunde schon bezahlt, bevor du den Abschlag schreibst, wähl als Zahlungsart zum Beispiel **Schon überwiesen** und
trag den Tag ein. Er muss auf der Rechnung stehen, weil mit dem Geldeingang die Umsatzsteuer entsteht.

Die Schlussrechnung darf nur Abschläge abziehen, die bezahlt sind (§ 14 Abs. 5 UStG). Ist einer noch offen, kommt es
darauf an:

- **Das Geld ist da, nur noch nicht eingetragen:** Wähl den Abschlag aus und trag ein, wann es kam.
- **Der Kunde soll alles mit der Schlussrechnung zahlen:** Storniere den Abschlag vorher, sonst forderst du das Geld
  zweimal.
- **Der Kunde hat nur einen Teil bezahlt:** Schreib über den Rest eine Gutschrift zum Abschlag. Die Schlussrechnung zieht
  dann ab, was von ihm übrig ist, und nennt beide Belege.

Lässt eine Schlussrechnung einen Abschlag des Kunden aus, siehst du das vor dem Stellen. Vergisst du die Schlussrechnung
ganz, erinnert dich ein Hinweis, sobald du dem Kunden eine gewöhnliche Rechnung schreibst.

## Gutschrift und Storno

| | Wann | Was geschieht |
| --- | --- | --- |
| **Gutschreiben** | ein Teil fällt weg: Ware zurück, Preis falsch, Nachlass | Du änderst Mengen und Preise, speicherst den Entwurf und stellst ihn. Auf dem Beleg steht „Rechnungskorrektur“ |
| **Stornieren** | die Rechnung war ganz falsch | Entsteht in einem Schritt, hebt die Rechnung vollständig auf und lässt sich nicht zurücknehmen |

Beide bekommen eine eigene Nummer, nennen die ursprüngliche Rechnung und kommen ins Archiv. Danach schreibst du bei
Bedarf eine neue Rechnung; **Kopieren** übernimmt die Angaben der alten.

„Rechnungskorrektur“ heißt der Beleg, weil das Umsatzsteuerrecht mit „Gutschrift“ etwas anderes meint: eine Abrechnung,
die der Kunde schreibt.

- Mehr, als von der Rechnung übrig ist, lässt sich nicht gutschreiben.
- Gibt es schon eine Gutschrift, geht kein Storno mehr. Schreib über den Rest eine weitere Gutschrift.
- Hat eine Schlussrechnung einen Abschlag schon abgezogen, schreib die Gutschrift zur Schlussrechnung. Willst du den
  Abschlag stornieren, storniere zuerst die Schlussrechnung.

## Umsatzsteuer

Den Steuersatz wählst du je Position:

| Auswahl | Wofür | Was du dafür brauchst |
| --- | --- | --- |
| **19 %**, **7 %** | der Regelfall | |
| **Steuerfrei (§ 4 UStG)** | zum Beispiel bestimmte Schulungen oder Vermietung | den Grund; er kommt auf die Rechnung |
| **0 % Photovoltaik** | Solaranlagen samt Montage, wenn § 12 Abs. 3 UStG erfüllt ist | |
| **§ 13b oder EU-Dienstleistung** | Bauleistungen für Bauunternehmen und andere Fälle des § 13b; Dienstleistungen für Firmen in anderen EU-Ländern | USt-IdNr. des Kunden, im Inland geht auch seine Registernummer |
| **EU-Lieferung von Waren** | Waren an Firmen in anderen EU-Ländern | deine USt-IdNr. und die des Kunden |
| **Ausfuhr von Waren** | Waren in Länder außerhalb der EU | deine USt-IdNr. |
| **Nicht steuerbar** | zum Beispiel Dienstleistungen für Firmen außerhalb der EU | deine Steuer- oder Registernummer; darf nicht mit anderen Positionen gemischt werden |
| **§ 25a** Gebrauchtes, Kunst, Sammlerstück oder Antiquität | Wiederverkauf mit Differenzbesteuerung | den Endpreis: Die Steuer steckt darin und erscheint nicht auf der Rechnung. Je Rechnung nur eine der drei Arten und nichts Steuerfreies daneben |

Die vorgeschriebenen Sätze, etwa „Steuerschuldnerschaft des Leistungsempfängers“, schreibt RechnungsWerk selbst auf die
Rechnung. Unter den Positionen siehst du vorher, welcher Satz es wird.

Weist du zu viel Steuer aus, schuldest du sie dem Finanzamt trotzdem (§ 14c UStG). Sieh bei Sonderfällen deshalb lieber
zweimal hin.

## Rabatt, Skonto, Zahlungsart

- **Rabatt:** **+ Rabatt** blendet eine Spalte je Position und ein Feld für alles zusammen ein, jeweils in Prozent.
- **Skonto:** bis zu drei Stufen, zum Beispiel 2 % bei Zahlung in 10 Tagen. Das Datum rechnet RechnungsWerk aus.
- **Überweisung** mit Fälligkeit ist voreingestellt.
- **SEPA-Lastschrift** braucht deine Gläubiger-ID unter **Einstellungen → Firma** und beim Kunden IBAN und
  Mandatsreferenz. Den Einzug selbst machst du in deinem Bankprogramm.
- **Schon überwiesen, mit Karte oder online bezahlt:** Du trägst ein, wann. Die Rechnung nennt den Tag, gilt sofort als
  bezahlt und fragt nicht nach einer Fälligkeit.

### Bar bezahlt?

RechnungsWerk ist keine Kasse und erfasst mit Absicht keine Barzahlungen. Könnte es das, wäre es nach § 146a AO ein
Kassensystem und bräuchte eine technische Sicherheitseinrichtung (TSE). Bekommst du für eine Rechnung Bargeld, quittiere
es deinem Kunden und trag es in dein Kassenbuch oder deine Kasse ein. **Als bezahlt markieren** ersetzt das nicht:
RechnungsWerk merkt sich dort nur das Datum, nicht die Art der Zahlung.

## Anhänge

Unter **Weitere Angaben** legst du Dateien bei, zum Beispiel ein Aufmaß oder einen Stundenzettel: PDF, PNG, JPEG, CSV,
XLSX und ODS, bis zu 20 Dateien und zusammen höchstens 10 MB. Sie stecken in der Rechnung selbst – im ZUGFeRD-PDF wie in
der XRechnung. Umlaute und Leerzeichen im Dateinamen ersetzt RechnungsWerk, weil manche Portale daran scheitern.

## Wer hat bezahlt?

Die Liste zeigt, wo jede Rechnung steht: Entwurf, offen, überfällig, bezahlt, storniert. Darüber steht, wie viel insgesamt
offen ist. Ist das Geld da, öffne die Rechnung und klick auf **Als bezahlt markieren**. Kommt es in Raten, bleibt die
Rechnung offen, bis alles da ist: Teilbeträge führt RechnungsWerk nicht. Mit deinem Bankkonto ist es nicht verbunden.

## Nummern

Die Nummer besteht aus einem Vorsatz und einem Zähler; beides stellst du unter **Einstellungen → Firma** ein. `{Jahr}` im
Vorsatz wird zum Jahr der Rechnung, aus `RE-{Jahr}-` und 12 wird also `RE-2027-0012`.

- **Schon Rechnungen mit einem anderen Programm geschrieben?** Stell die nächste Nummer so ein, dass keine doppelt
  vorkommt. Liegen die alten Rechnungen als Ausgang im Archiv, weist RechnungsWerk dich auf die höchste Nummer hin. Es
  kennt die Nummern aus E-Rechnungen, aus eingetragenen Angaben und aus Dateinamen wie `RE-2026-0147.pdf`.
- **Jahreswechsel:** Der Zähler läuft weiter. Willst du im neuen Jahr bei 1 beginnen, stell ihn im Januar selbst zurück –
  das geht nur, wenn `{Jahr}` im Vorsatz steht.
- **Lücken:** Löschst du einen Entwurf, fehlt seine Nummer. Im Protokoll des Archivs steht, welche es war. Eine Lücke ist
  erlaubt; eine doppelte Nummer nicht, und die vergibt RechnungsWerk auch nicht.

## Was RechnungsWerk nicht macht

- Angebote, Lieferscheine, Mahnungen und Rechnungen, die sich von selbst wiederholen
- Preise einschließlich Umsatzsteuer eingeben – kommt Steuer dazu, ist der Preis netto
- andere Sprachen als Deutsch, andere Währungen als Euro und Steuersätze anderer Länder, etwa beim Versand an Privatleute
  in der EU (OSS)
- Durchschnittssätze der Landwirtschaft (§ 24 UStG), Reiseleistungen (§ 25 UStG), Dreiecksgeschäfte (§ 25b UStG) und
  Abrechnungen, die der Kunde schreibt (Gutschrift nach § 14 Abs. 2 UStG)
- Kasse und Kassenbuch
- Versand über Peppol oder von selbst an ein Rechnungsportal, etwa das einer Behörde – dort lädst du die Datei selbst hoch
- Buchführung, Umsatzsteuer-Voranmeldung und eine Schnittstelle zu DATEV; für die Steuerberatung gibt es den
  [Export aus dem Archiv](archiv.md#export)
