# Sicherheit

## Sicherheitslücken melden

Bitte melde Sicherheitslücken **nicht** als öffentliches Issue. Nutze stattdessen die private Meldefunktion von
GitHub in diesem Repository („Security“ → „Report a vulnerability“).

Hilfreich sind:

- betroffene Version bzw. Commit,
- eine Beschreibung der Lücke und ihrer Auswirkungen,
- Schritte zum Nachstellen – bitte mit Beispieldaten, nicht mit echten Rechnungen.

Wir melden uns, sobald wir die Meldung geprüft haben, und stimmen eine Veröffentlichung mit dir ab, wenn eine
Korrektur bereitsteht.

## Unterstützte Versionen

Sicherheitskorrekturen gibt es für den aktuellen Stand des Hauptzweigs (`main`) bzw. die jeweils neueste
Version.

## Was RechnungsWerk schützt

- Alle Seiten und Downloads mit Firmendaten, Kunden, Rechnungen oder Belegen sind nur nach Anmeldung erreichbar.
- Drei Rollen: „Nur lesen“ sieht das Archiv, „Buchhaltung“ archiviert und schreibt Rechnungen, „Administrator“ verwaltet
  Einstellungen, Benutzer und Sicherung. Alles, was etwas ändert oder versendet, prüft die Rolle im Dienst selbst, nicht
  nur in der Seite. Jede Seite prüft ihre Berechtigung außerdem in der laufenden Verbindung – auch wenn der Browser
  eine unterbrochene Verbindung fortsetzt: Ohne Berechtigung lädt, zeigt und führt sie nichts aus.
- Anmeldung mit Passwortregeln (mindestens 12 Zeichen) und Sperre nach fünf Fehlversuchen für 15 Minuten.
  Nach Abmelden, Passwort- oder Rollenwechsel und Deaktivieren gilt eine alte Sitzung sofort nicht mehr.
- Neue Konten bekommen ein Einmal-Passwort und erreichen bis zum Wechsel nur die Seite „Konto“.
- Archivierte Dateien lassen sich über die Anwendung weder ändern noch vor Fristende löschen. Die Datenbank weist
  solche Änderungen selbst ab (Trigger); jeder Vorgang steht in einem Protokoll, dessen Einträge über Prüfsummen
  verkettet sind. Eine tägliche Kontrolle rechnet Dateien, Belege und Protokoll nach.
- Ausgeliefert wird eine archivierte Datei nur, wenn ihre Prüfsumme stimmt. Die Vorschau gibt es nur für PDF und
  Bilder, mit dem beim Archivieren festgestellten Typ und nur im Rahmen der eigenen Seite.
- Was eine offene Sitzung allein nicht können soll, verlangt das eigene Passwort: Sicherungs- und Eingangsordner
  ändern, Konten anlegen, Rolle, E-Mail-Adresse oder Passwort eines Kontos ändern, einen Ordner mit vorhandenen
  Rechnungen übernehmen. Fehlversuche zählen wie bei der Anmeldung.
- Im Eingangsordner dürfen oft auch andere schreiben (Scanner, Freigabe). RechnungsWerk liest dort nur Dateien der
  obersten Ebene, verschiebt nur in die Unterordner `archiviert` und `fehler` und nimmt keinen von beiden, wenn er
  eine Verknüpfung an einen anderen Ort ist.
- Die Ersteinrichtung ist nur mit einem einmaligen Code aus dem Datenordner möglich und danach gesperrt.
- Formulare sind gegen Cross-Site Request Forgery geschützt (Antiforgery-Token).
- Strenge Sicherheits-Header: Content-Security-Policy ohne Inline-Skripte, kein Einbetten in fremde Seiten,
  `X-Content-Type-Options: nosniff`, kein Referrer.
- Hochgeladene Dateien („Anzeigen“, „Prüfen“) werden nur im Arbeitsspeicher verarbeitet, sind auf 10 MB begrenzt
  und werden ohne DTD gelesen (kein XXE). Fürs Archiv gilt eine Grenze von 25 MB je Datei; der Typ wird am Inhalt
  erkannt, nicht an der Endung.
- Das SMTP-Passwort und der geheime Schlüssel für Microsoft 365 werden mit ASP.NET Core DataProtection verschlüsselt
  gespeichert, nie angezeigt und nicht protokolliert. Der Schlüssel geht nur an `login.microsoftonline.com`.
- Der Validator läuft in Docker Compose in einem internen Netz ohne Zugang nach außen; beide Container laufen ohne
  root-Rechte mit schreibgeschütztem Dateisystem.
- Das Windows-Programm lauscht nur auf `localhost` und antwortet nur unter diesem Namen. Sein Prüfdienst läuft als
  eigener Prozess auf einem zufälligen Port, ebenfalls nur lokal, und endet mit dem Programm.

## Was RechnungsWerk nicht schützt

- **Zugriff auf den Rechner:** Wer den Datenordner lesen oder schreiben kann, kann Belege lesen, Dateien löschen und
  die Datenbank ersetzen. Die Kontrolle und ein außerhalb aufbewahrtes Siegel machen das sichtbar, verhindern es aber
  nicht. Dagegen helfen Zugriffsschutz, Festplattenverschlüsselung und die Sicherung.
- **Die Sicherung ist nicht verschlüsselt** und enthält alle Belege und die Datenbank mit den Passwort-Hashes.
- **Das Windows-Programm ist nicht signiert.** Vergleiche die SHA-256-Prüfsumme der Setup-Datei mit der auf der
  Download-Seite: `Get-FileHash RechnungsWerk-Setup-<Version>.exe`
- **PDF-Dateien werden im Prozess der Anwendung gelesen**, um eingebettete E-Rechnungen zu finden. Eine eigens
  präparierte Datei könnte die Anwendung zum Absturz bringen; sie startet danach neu (Docker) bzw. muss neu gestartet
  werden (Windows). Eine Datei aus dem Eingangsordner, bei der das zweimal passiert, wird beiseitegelegt und nicht
  erneut gelesen.
- **„Anzeigen“ und „Prüfen“ sind ohne Anmeldung nutzbar.** Wer RechnungsWerk im Netz anbietet, bietet damit auch diese
  beiden Seiten an.

## Was du als Betreiberin oder Betreiber tun solltest

- **HTTPS:** Betreibe RechnungsWerk außerhalb des eigenen Netzes nur hinter einem Reverse Proxy mit HTTPS und setze
  `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`.
- **Datenordner schützen:** Die DataProtection-Schlüssel liegen unverschlüsselt im Datenordner neben der Datenbank.
  Wer den Ordner (oder eine Komplettsicherung davon) lesen kann, kann auch den Zugang für den Mailversand entschlüsseln.
- **Microsoft 365 nur für ein Postfach freigeben:** Die Anleitung zeigt, wie du das Recht zum Senden auf ein Postfach
  [begrenzt](docs/microsoft-365.md#nur-für-ein-postfach-empfohlen). Ohne diese Grenze gilt der Schlüssel für alle.
- **Sicherung einrichten und verwahren:** auf einem anderen Laufwerk, dazu ein Exemplar außer Haus.
- **Eingangsordner nur für Vertraute:** Wer dort schreiben darf, bringt Dateien ins Archiv – und dort bleiben sie. Gib
  das Schreibrecht nur den Konten und Geräten, die Rechnungen abliefern.
- **Siegel nach außen geben:** Trag unter **Einstellungen → Archiv** eine Adresse außerhalb des eigenen Hauses ein.
  Nur ein Siegel, das nicht auf demselben Rechner liegt, beweist später etwas.
- **Aktuell bleiben:** Baue die Images regelmäßig neu, damit Sicherheitsupdates von .NET, Java und den Basis-Images
  ankommen. Das Windows-Programm bringt .NET und Java in festen Versionen mit; Sicherheitsupdates kommen dort mit einer
  neuen Setup-Datei.
- **Starke Passwörter** für alle Konten verwenden.
