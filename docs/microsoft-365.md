# Rechnungen über Microsoft 365 verschicken

Microsoft schaltet die Anmeldung mit Benutzername und Passwort für den Mailversand ab Ende Januar 2027 nach und nach ab.
RechnungsWerk kann deshalb auch ohne das Passwort eines Postfachs senden: Du meldest es einmal als Anwendung in deinem
Microsoft 365 an, und die Rechnungen gehen über die Schnittstelle von Microsoft (Microsoft Graph) hinaus.

Das brauchst du:

- **Microsoft 365 für Firmen oder Schulen** mit einem Postfach, aus dem die Rechnungen kommen sollen. Ein freigegebenes
  Postfach genügt, ein Verteiler nicht. Private Konten bei Outlook.com, Hotmail oder Live können diesen Weg nicht nutzen.
- **Administratorrechte** in diesem Microsoft 365. Hat sie jemand anderes, gib diese Seite weiter: RechnungsWerk braucht
  am Ende nur zwei IDs und einen Schlüssel.

## 1. RechnungsWerk als Anwendung anlegen

1. Öffne <https://entra.microsoft.com> und melde dich an.
2. Geh zu **Entra ID → App-Registrierungen** und klick auf **Neue Registrierung**.
3. Trag als Namen `RechnungsWerk` ein. Wähl unter **Unterstützte Kontotypen** nur dein eigenes Verzeichnis (einzelner
   Mandant) und lass die Umleitungs-URI leer. Klick auf **Registrieren**.
4. Auf der Übersicht der Anwendung stehen die beiden IDs, die du später einträgst: **Anwendungs-ID (Client)** und
   **Verzeichnis-ID (Mandant)**.

## 2. Schlüssel erstellen

1. Öffne in der Anwendung **Zertifikate & Geheimnisse** und dort die geheimen Clientschlüssel (Microsoft nennt sie auch
   „Clientgeheimnisse“).
2. Leg einen neuen an. Er gilt höchstens 24 Monate.
3. Kopier sofort seinen **Wert** – Microsoft zeigt ihn nur dieses eine Mal. Die ID daneben ist nicht der Schlüssel.
4. **Trag dir in den Kalender ein, wann er abläuft.** Ab dem Tag verschickt RechnungsWerk nichts mehr, bis du einen neuen
   Schlüssel anlegst und einträgst.

## 3. Das Senden erlauben

Die Anwendung darf zunächst gar nichts. Es gibt zwei Wege, ihr das Senden zu erlauben – nimm **einen** davon.

### Nur für ein Postfach (empfohlen)

Hier vergibt Exchange Online das Recht, und zwar nur für das Postfach, das du bestimmst.

1. Öffne in Microsoft Entra die **Unternehmensanwendungen** (auch „Enterprise-Anwendungen“), wähl **RechnungsWerk** und
   kopier die **Objekt-ID**. Nimm sie von dieser Seite: Unter „App-Registrierungen“ steht eine andere.
2. Öffne PowerShell und gib die folgenden Befehle ein. Setz vorher in den drei Zeilen in der Mitte deine Werte ein.

   ```powershell
   Install-Module ExchangeOnlineManagement -Scope CurrentUser
   Connect-ExchangeOnline

   $anwendung = "<Anwendungs-ID>"
   $objekt = "<Objekt-ID>"
   $postfach = "rechnung@deine-firma.de"

   Set-Mailbox $postfach -CustomAttribute1 "RechnungsWerk"
   New-ServicePrincipal -AppId $anwendung -ObjectId $objekt -DisplayName "RechnungsWerk"
   New-ManagementScope -Name "RechnungsWerk" -RecipientRestrictionFilter "CustomAttribute1 -eq 'RechnungsWerk'"
   New-ManagementRoleAssignment -App $objekt -Role "Application Mail.Send" -CustomResourceScope "RechnungsWerk"
   Test-ServicePrincipalAuthorization -Identity $objekt -Resource $postfach
   ```

   Benutzt ihr `CustomAttribute1` schon für etwas anderes, nimm an beiden Stellen ein freies, zum Beispiel
   `CustomAttribute15`.
3. Der letzte Befehl zeigt das Ergebnis: Unter **InScope** muss **True** stehen.
4. Erteil in Microsoft Entra **nicht** zusätzlich die Berechtigung aus dem nächsten Abschnitt. Beide Rechte zählen
   zusammen, und das aus Entra gilt für alle Postfächer.

Bis das Recht wirkt, können zwei Stunden vergehen.

### Für alle Postfächer

Schneller eingerichtet, aber weitreichend: Wer an den Schlüssel kommt, kann aus **jedem** Postfach deiner Firma Mails
verschicken.

1. Öffne unter **App-Registrierungen → RechnungsWerk** die **API-Berechtigungen** und klick auf **Berechtigung
   hinzufügen → Microsoft Graph → Anwendungsberechtigungen**.
2. Such `Mail.Send`, setz den Haken und füg die Berechtigung hinzu. „Delegierte Berechtigungen“ helfen hier nicht.
3. Klick auf **Administratorzustimmung erteilen** und bestätige.

## 4. In RechnungsWerk eintragen

1. Öffne **Einstellungen → Versand** und wähl bei **Versand über** den Eintrag **Microsoft 365**.
2. Trag Verzeichnis-ID, Anwendungs-ID und den Wert des Schlüssels ein.
3. Trag unter **Absender** Name und E-Mail-Adresse ein. Meldet sich das Postfach bei Microsoft mit einem anderen Namen
   an – etwa `info@deine-firma.de`, während die Rechnungen von `rechnung@deine-firma.de` kommen –, gehört der ins Feld
   **Anmeldename des Postfachs, falls anders**.
4. Klick auf **Testmail senden** und, wenn sie ankommt, auf **Speichern**.

Jede verschickte Rechnung liegt danach auch im Postfach unter „Gesendete Elemente“.

## Wenn es nicht klappt

RechnungsWerk schreibt dazu, was Microsoft beanstandet. Am häufigsten:

- **Der geheime Schlüssel stimmt nicht:** Du hast die ID des Schlüssels kopiert statt seines Werts. Leg einen neuen an.
- **Die Anwendung darf aus dem Postfach nicht senden:** Das Recht aus Schritt 3 fehlt, gilt für ein anderes Postfach oder
  wirkt noch nicht. Warte nach einer Änderung bis zu zwei Stunden.
- **Die E-Mail ist zu groß:** Auf diesem Weg gehen samt Anlagen nur rund 2 MB. Lade die Rechnung herunter und verschick
  sie aus deinem Mailprogramm.
- **Keine Verbindung:** RechnungsWerk muss `login.microsoftonline.com` und `graph.microsoft.com` über HTTPS (Port 443)
  erreichen.

## Sicherheit

- Der Schlüssel liegt verschlüsselt im Datenordner. RechnungsWerk zeigt ihn nie an und schreibt ihn in kein Protokoll.
  In der Sicherung des Archivs lässt er sich nicht entschlüsseln; nach dem Zurückspielen trägst du ihn deshalb neu ein.
- Brauchst du den Weg nicht mehr, lösch die Anwendung unter **App-Registrierungen**. Damit ist der Schlüssel wertlos.

Mehr dazu bei Microsoft:
[App registrieren](https://learn.microsoft.com/de-de/entra/identity-platform/quickstart-register-app),
[Schlüssel anlegen](https://learn.microsoft.com/de-de/entra/identity-platform/how-to-add-credentials),
[Rechte auf einzelne Postfächer begrenzen](https://learn.microsoft.com/de-de/exchange/permissions-exo/application-rbac),
[Passwort-Anmeldung läuft aus](https://techcommunity.microsoft.com/blog/exchange/reminder-smtp-auth-basic-authentication-will-be-disabled-by-default-soon/4583078).
