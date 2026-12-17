# Trash Tenor

Ein gemeinsamer Abfallkalender für einen Haushalt. Ein Kürzel übernimmt den ganzen Abholtag, auch wenn mehrere Tonnen anstehen. Jede Tonne lässt sich einzeln als herausgestellt markieren und wieder öffnen. Im Terminchat können Bewohner den Dienst untereinander besprechen.

[**Android-App herunterladen ↗**](https://github.com/Bmsbrdr/Trash_Tenor/releases/latest/download/Trash-Tenor.apk) · [Installation und Gerätetest](#android)

## Schnellstart für deinen Haushalt

Du brauchst einen Browser und eigene Konten bei [Neon](https://console.neon.tech/) und [Render](https://dashboard.render.com/). Neon speichert eure Daten, Render betreibt eure App. Du kannst direkt das fertige Docker-Image verwenden. Ein GitHub-Konto, eine lokale Docker-Installation und Programmierkenntnisse sind dafür nicht erforderlich.

### 1. Zugang und Datenbank vorbereiten

- [ ] Erzeuge im Passwortmanager ein zufälliges Passwort mit mindestens 32 Buchstaben und Ziffern. Speichere es als **Haushaltsschlüssel**. Alle im Haushalt melden sich damit an.
- [ ] Erstelle in [Neon](https://console.neon.tech/) ein eigenes Projekt mit einer leeren PostgreSQL-Datenbank. Wähle möglichst dieselbe Region wie später bei Render, zum Beispiel Frankfurt.
- [ ] Öffne **Connect → Postgres database**. Wähle deine Datenbank und die zugehörige Eigentümerrolle. Schalte **Connection pooling** für eine direkte Verbindung aus. Kopiere mit **Copy snippet** die vollständige Adresse ab `postgresql://` samt Passwort und SSL-Optionen.

<details>
<summary>Alternativ den Haushaltsschlüssel lokal mit PowerShell erzeugen</summary>

Führe diese Befehle auf deinem eigenen Rechner aus und speichere die Ausgabe sicher.

```powershell
$bytes = New-Object byte[] 32
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
[Convert]::ToBase64String($bytes)
```

</details>

### 2. App auf Render starten

- [ ] Wähle im [Render-Dashboard](https://dashboard.render.com/) **New → Web Service → Existing Image**. Gib `bmsbrdr/trash-tenor:latest` ein und klicke auf **Connect**.
- [ ] Vergib einen verfügbaren Dienstnamen, wähle die Region und den Tarif **Free**.
- [ ] Lege unter **Environment Variables** diese beiden Einträge an.

  | Key | Value |
  | --- | --- |
  | `DATABASE_URL` | Vollständige PostgreSQL-Adresse aus Neon |
  | `HOUSEHOLD_KEY` | Gespeicherter Haushaltsschlüssel aus dem Passwortmanager |

- [ ] Setze unter **Advanced → Health Check Path** den Wert `/health`. Klicke auf **Deploy Web Service**. Die App erstellt die Tabellen beim ersten Start automatisch.
- [ ] Sobald der Dienst **Live** ist, öffne die angezeigte HTTPS-Adresse und melde dich mit dem Haushaltsschlüssel an.

> [!IMPORTANT]
> Verwende pro Haushalt einen eigenen Dienst und eine eigene Datenbank. Ohne `DATABASE_URL` speichert die App lokal in SQLite. Auf [Render Free](https://render.com/docs/free) gehen diese lokalen Daten bei einem Neustart oder Ruhezustand verloren.

### 3. Den ersten Dienst einteilen

- [ ] Lege unter **Verwaltung → Kürzel** für jede Person ein Kürzel an. Wähle unter **Mein Profil** dein eigenes aus.
- [ ] Suche unter **Abfallkalender finden** nach PLZ oder Ort, wähle die Straße und bestätige die Vorschau. Fehlt dein Ort, lade unter **Kalenderdatei importieren** die iCal-Datei deiner Kommune hoch.
- [ ] Prüfe in der Übersicht, ob der nächste Abholtag, die Tonnen und das zuständige Kürzel stimmen.
- [ ] Teile die **App-Adresse und den Haushaltsschlüssel** privat mit den Mitbewohnern. Jeder mit dem Schlüssel kann den Haushalt verwalten. Die Neon-Adresse enthält das Datenbankpasswort und bleibt beim Betreiber.

**Optional** · [Benachrichtigungen einrichten](#web-push) · [Android-App](#android) · [Lokal starten](#lokal-starten)

## Lokal starten

Backend, Web-Oberfläche, Android-App und Tests verwenden .NET 10 LTS. Für Android wird zusätzlich der MAUI-Android-Workload benötigt. Die folgenden Befehle laufen in PowerShell im Projektordner.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:PORT = '8080'
$env:HOUSEHOLD_KEY = [System.Net.NetworkCredential]::new('', (Read-Host 'Gemeinsamen Haushaltsschlüssel eingeben' -AsSecureString)).Password
dotnet run --project TrashTenor.Api
```

[Lokale Web-Oberfläche öffnen](http://localhost:8080). Den gewählten Schlüssel eingeben, unter **Verwaltung** die Kürzel anlegen und eine Kalenderdatei importieren. Für den Testanbieter zuerst Straße, Hausnummer und PLZ speichern und **Beispieltermine abrufen** wählen. Er liefert zwölf wöchentliche Beispieltermine. Für den späteren kommunalen Anbieter ist `IWasteCalendarProvider` der Austauschpunkt.

SQLite legt beim ersten Start im Arbeitsverzeichnis des Dienstes die Datei `trash-tenor.db` an. Beide Datenbankanbieter führen ihre eigenen EF-Core-Migrationen beim Start aus. Der Haushaltsschlüssel gehört ausschließlich in die Laufzeitkonfiguration. Ein Schlüsselwechsel erfordert eine neue Anmeldung. Die Browser-Sitzungen verwenden HttpOnly-Cookies und in der Haushaltsdatenbank gespeicherte ASP.NET-Schlüssel.

## Haushalt organisieren

Unter **Verwaltung → Abfallkalender finden** einen Stadtnamen oder eine fünfstellige deutsche PLZ eingeben. Die PLZ geht an [OpenPLZ](https://openplzapi.org/), der Ortsname wird auf dem Server mit den verfügbaren Orten der 19 konfigurierten [Abfallnavi-Regionen](https://github.com/bundesAPI/abfallnavi-api) verglichen. Straße und ggf. Hausnummer auswählen, Vorschau prüfen und Import bestätigen. Die betreffenden IDs werden beim Anbieter abgefragt. Antworten werden 30 Minuten zwischengespeichert. Keine automatische Aktualisierung. Bei fehlender Abdeckung oder Ausfällen die kommunale Kalenderdatei importieren. Die separate Adresse dient dem Beispielanbieter.

Nach dem Öffnen das eigene Kürzel wählen. Unter **Verwaltung → Mein Profil** ändern. Der Browser merkt sich die Auswahl über ein separates HttpOnly-Cookie für 90 Tage. Beim Wechsel wird Push auf diesem Gerät deaktiviert. **Meine Dienste** filtert die Terminliste. Die rote Zahl im Terminchat zählt fremde Nachrichten seit dem letzten Lesen über alle Geräte desselben Kürzels. Quittierungen speichern nur den aktuellen Status. **Dienst & Leerungen** ermöglicht direkte Übernahme oder Tausch zweier offener Tage nach Absprache im Chat. Manuelle Zuteilungen bleiben bei Neuberechnung bestehen, solange die Person verfügbar ist. Abwesenheiten gelten einschließlich beider Grenzen. Bereits begonnene Tage bleiben unverändert. Die letzte Leerung mit Tageschat kann zum Schutz der Nachrichten weder gelöscht noch verschoben werden. Ein erneuter Import kann gelöschte oder verschobene Termine erneut anlegen.

## Aufbewahrung und Datenbank

Beim Start, im laufenden Betrieb innerhalb einer Minute nach dem Berliner Tageswechsel und beim ersten API-Zugriff nach einer Pause entfernt der Dienst vergangene Abholtage samt Chats, Quittierungen und Tauschen sowie abgelaufene Abwesenheiten. Während der Server schläft, läuft keine Bereinigung. Für die Rotation bleibt nur die ID der zuletzt zuständigen Person. Heute und später geplante Dienste bleiben erhalten. Die erste Migration auf diese Version entfernt auch Namen und Zeitstempel alter Quittierungen. Die Bereinigung betrifft die aktive Datenbank. Sicherungen des Anbieters können länger bestehen.

Für Render Free die direkte PostgreSQL-URL aus Neon (Connect, eigene Datenbank, SSL aktiviert) als geheime Umgebungsvariable `DATABASE_URL` beim Web Service hinterlegen. Ohne diese Variable verwendet das Image SQLite im lokalen Container. Keine Zugangsdaten, Datenbankdateien oder Backups in Git einchecken. Der Dienst legt fehlende Tabellen beim Start an. Ein Wechsel der Datenbank überträgt keine vorhandenen Haushaltsdaten.

## Kalender und Rotation

- Der Import akzeptiert `.ics` und `.ical` bis 4 MB, einschließlich Ganztagsterminen, Zeitzonen und Serien mit Ausnahmen. Serien werden vom aktuellen Berliner Kalendertag bis zwei Jahre im Voraus eingelesen. Ein späterer Import verlängert diesen Zeitraum.
- Ein Import ergänzt Termine. Ein bereits bekannter Eintrag mit gleichem Abholtag und gleicher Tonnenart behält seine Quittierung und den Tageschat. Eine aus einer späteren Datei entfernte Leerung bleibt im Haushalt gespeichert.
- Bei neuen Abholtagen oder Änderungen an der Kürzelliste verteilt das Backend vollständig offene künftige Tage chronologisch in der Anlegereihenfolge der aktiven Kürzel. Begonnene Dienste behalten ihre Zuordnung, heutige offene Dienste nur bei Verfügbarkeit. Ohne aktives Kürzel erscheint „Noch nicht zugeteilt“.
- Die Schreibidentität wird auf jedem Gerät gewählt. Jeder mit dem Haushaltsschlüssel kann den Kalender verwalten und im Namen eines aktiven Kürzels schreiben. Ein geöffneter Tageschat lädt neue Nachrichten automatisch nach.

## Docker und Render

```powershell
docker build -t bmsbrdr/trash-tenor:latest .
docker run --rm -p 8080:8080 -e HOUSEHOLD_KEY -e ASPNETCORE_ENVIRONMENT=Development -v trash-tenor-data:/data bmsbrdr/trash-tenor:latest
```

Das lokale Beispiel verwendet den bereits gesetzten Haushaltsschlüssel und ein benanntes SQLite-Volume. Zum Veröffentlichen auf Docker Hub nach erfolgreichem Login:

```powershell
docker push bmsbrdr/trash-tenor:latest
```

**GitHub Actions → Trash Tenor CI/CD** startet bei relevanten Änderungen auf main, bei Pull Requests und über **Run workflow**. Der Build führt die .NET-Tests im Docker-Target `tests` aus. Bei erfolgreichen Push- und manuellen Builds steht das Linux-amd64-Image 14 Tage als Artefakt bereit. ZIP entpacken und im entpackten Ordner ausführen:

```powershell
if ((Get-FileHash .\trash-tenor.tar.gz).Hash -ne ((Get-Content .\SHA256SUMS) -split ' ')[0]) { throw 'Prüfsumme falsch' }
docker load -i .\trash-tenor.tar.gz
```

Bei einem Push auf main lädt der Deployment-Job das geprüfte Artefakt, verifiziert die Prüfsumme und veröffentlicht es auf Docker Hub mit Commit-SHA und `latest`. Danach löst er den Render-Hook aus und prüft die ausgelieferte Commit-ID unter `/version.txt` sowie `/health`. Pull Requests und manuelle Läufe lösen kein Deployment aus. Das GitHub-Environment `production` benötigt die Secrets `DOCKER_LOGIN` (nur bmsbrdr), `DOCKER_LOGIN_PASSWORD` (Docker-Token mit Schreibrecht) und `RENDER_HOOK_1126` (Deploy-Hook von Trash Tenor).

Der separate Workflow **Android prüfen** stellt bei Push und manuellen Läufen eine Debug-APK für 14 Tage bereit. Die Debug-Signatur kann zwischen Builds wechseln, sodass für ein Update eine Neuinstallation nötig sein kann.

 Der Linux-Runner prüft den abweichenden Port 8181, die Web-Oberfläche, den Zugriffsschutz und die Erstellung einer Sitzung.

Auf Render einen Web Service aus dem Image `bmsbrdr/trash-tenor:latest` oder aus dem GitHub-Repository mit dem Dockerfile im Root erstellen. Den Health-Check auf `/health` setzen. Beim Image-Deployment nach einem neuen Push ein Deployment auslösen. [Render-Dokumentation für Docker-Images](https://render.com/docs/deploying-an-image)

| Umgebungsvariable | Wert |
| --- | --- |
| `HOUSEHOLD_KEY` | Langer, zufälliger gemeinsamer Zugangsschlüssel. Erforderlich. |
| `DATABASE_URL` | Eigene PostgreSQL-Verbindung, z. B. von Neon. Unterstützt werden `postgres://`, `postgresql://` und Npgsql-Verbindungszeichenfolgen. Ohne diese Variable wird SQLite verwendet. |
| `PORT` | Von Render vorgegeben. Im Docker-Image gilt standardmäßig 8080. |
| `ASPNETCORE_ENVIRONMENT` | Auf Render `Production`. Browserzugriff über die HTTPS-Adresse des Dienstes. |
| `ConnectionStrings__Sqlite` | Optionaler alternativer SQLite-Pfad bei lokalem Betrieb ohne `DATABASE_URL`. |

[Render-Webdienste](https://render.com/docs/web-services) · [Render-PostgreSQL](https://render.com/docs/postgresql-creating-connecting)

## Web Push

Unter **Verwaltung → Benachrichtigungen** auf jedem gewünschten Gerät die Optionen wählen (automatisch gespeichert), Push aktivieren, die Betriebssystemfreigabe erteilen und den Test senden. Auf iOS/iPadOS ab 16.4 die HTTPS-Seite über Teilen zum Home-Bildschirm hinzufügen und vom App-Symbol starten. Unter **Push-Status prüfen** sind Browserberechtigung und Abo-Status sichtbar. Bei fehlendem oder abweichendem Abo **Verbindung reparieren** wählen. Das funktioniert unabhängig vom nativen Android-Worker. Bei paralleler Nutzung können doppelte Meldungen auftreten.

Für offene eigene Dienste sind 18 und 20 Uhr am Vorabend voreingestellt. Bestätigungen gehen standardmäßig an alle abonnierten anderen Kürzel. Chat-Push ist optional und enthält Absender und Abholtag ohne Nachrichtentext. Bestätigungen nennen Kürzel und Tonne. Diese Angaben können auf dem Sperrbildschirm stehen. Abos laufen mit dem Geräteprofil ab. Tagesbezogene Lesestände und Zustellbelege werden mit dem Tag entfernt.

### Server und Zeitgeber

Als private Render-Umgebungsvariablen ein dauerhaftes VAPID-Paar (P-256, Base64URL, unkomprimierter öffentlicher Punkt und privater 32-Byte-Schlüssel) unter `VAPID_PUBLIC_KEY` und `VAPID_PRIVATE_KEY` setzen. `VAPID_SUBJECT` ist die HTTPS-Kontaktadresse des Betreibers. Bei einem Schlüsselwechsel Push auf allen Geräten neu aktivieren. Der Browser erhält nur den öffentlichen Schlüssel.

`REMINDER_GITHUB_REPO` bezeichnet das vertrauenswürdige Repo im Format Owner/Name. Der Workflow `reminders.yml` sendet ein kurzlebiges GitHub-OIDC-Token an `POST /jobs/reminders`. Der Server prüft Aussteller, Zieladresse, Repo, Workflow und main-Branch. Für eigene Deployments Repo und Dienst-URL in Workflow und Audience in der API anpassen. Nach einem erfolgreichen Deployment prüft ein Probelauf lediglich die Konfiguration. Zeitplan und manuelle Läufe prüfen offene Dienste nur während der Stunden 18 und 20 in Europe/Berlin, je Gerät und Fenster einmal. Ein zweiter Lauf nach 25 Minuten fängt Ausfälle ab. [GitHub-Zeitpläne](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#schedule) können sich verzögern und müssen bei öffentlichen Repos nach 60 Tagen ohne Aktivität ggf. unter Actions wieder aktiviert werden. Die Zustellung hängt auch von Browser und Betriebssystem ab.

## Android

1. Öffne auf deinem Handy die [GitHub Releases](https://github.com/Bmsbrdr/Trash_Tenor/releases/latest) und lade unter **Assets** die Datei **Trash-Tenor.apk** herunter. Die Datei **SHA256SUMS** enthält die Prüfsumme.
2. Öffne die APK und bestätige die Installation. Falls eine Debug-Version installiert ist, deinstalliere sie zuerst. Dabei gehen die lokalen Einstellungen verloren. Für spätere Updates die neue Release-APK über die alte installieren.
3. Gib die HTTPS-Adresse deines Haushalts und den Haushaltsschlüssel ein. Wähle **Erinnerungen**, erlaube Android-Benachrichtigungen und richte Kürzel, Chat und Bestätigungen ein.

### App aktualisieren

Installiere die erste Version mit Updatefunktion einmal über den [APK-Download](https://github.com/Bmsbrdr/Trash_Tenor/releases/latest/download/Trash-Tenor.apk) über die vorhandene Release-Version. Die Anmeldung bleibt dabei erhalten.

Beim Start prüft die App in der Regel einmal pro Tag das neueste öffentliche Release auf GitHub. Dabei erhält GitHub die IP-Adresse, der Haushaltsschlüssel wird nicht mitgesendet. Unter **Verbindung → Nach Updates suchen** kannst du die Prüfung jederzeit selbst starten. Nach deiner Zustimmung lädt die App die APK herunter und vergleicht Prüfsumme, Paketname, Version und Signatur mit den erwarteten Werten. Die Installation bestätigst du in Android.

Falls Android nach der Berechtigung für diese Installationsquelle fragt, erlaube sie für Trash Tenor und tippe anschließend erneut auf **Nach Updates suchen**. Du kannst die Berechtigung nach der Installation wieder ausschalten.

### Widget für den Startbildschirm

Halte eine freie Stelle auf dem Android-Startbildschirm gedrückt und wähle **Widgets → Trash Tenor · Abholung**. Das Widget zeigt den nächsten Abholtag, das Kürzel und offene (○) oder bestätigte (✓) Tonnen. Antippen öffnet die App. Kürzel und Termine sind damit auf dem Startbildschirm sichtbar.

Mit installiertem Widget ruft Android den Kalender auch außerhalb der Erinnerungszeiten regelmäßig ab. Der Zeitstempel zeigt den letzten erfolgreichen Abruf. Android kann den Abruf verzögern. Das Widget kann einen schlafenden Render-Dienst wecken.

### Test vom Browser oder einem zweiten Android-Handy

1. Auf dem Zielhandy anmelden, **Test empfangen** antippen und Benachrichtigungen erlauben. Die App offen lassen.
2. Im selben Haushalt im Browser oder auf dem zweiten Handy **Verwaltung → Android-Test senden** öffnen. Den sechsstelligen Code des Zielhandys eingeben und senden.
3. Auf dem Zielhandy die Android-Benachrichtigungen prüfen. Der Code gilt zwei Minuten und nur einmal. Während des Tests fragt die App alle zwei Sekunden beim eigenen Server nach. Es wird kein Termin und keine Chatnachricht angelegt.

Der Test prüft die Verbindung zum Server und den nativen Benachrichtigungskanal. Den zeitgesteuerten Hintergrundabruf prüfst du separat.

### Gerätetest ohne Google Play

- [ ] Im gewünschten Android-Profil anmelden und Bestätigungen aktivieren. Eine offene Tonne für morgen auswählen.
- [ ] Die App in den Hintergrund legen und den ersten erfolgreichen Hintergrundabruf abwarten. Er legt den Ausgangsstand fest. Bei eigenem Server ist der Abruf als `GET /api/dashboard` im Zugriffsprotokoll erkennbar, sofern dieses aktiviert ist.
- [ ] Im Browser die Tonne bestätigen. Beim nächsten Abruf sollte genau eine Meldung mit Tonnenart und Datum erscheinen. Beim folgenden Abruf darf sie sich nicht wiederholen.
- [ ] Bei aktivierten Chathinweisen eine Nachricht im Browser schreiben und die Meldung auf dem Handy prüfen.

Android vergleicht den aktuellen Stand mit dem letzten Abruf. Auch eigene Bestätigungen können eine Meldung auslösen. Zwischen zwei Abrufen wieder zurückgenommene Bestätigungen bleiben unsichtbar. Bei parallelem Web Push können doppelte Meldungen erscheinen.

### Eigene Builds

Der Workflow `android.yml` veröffentlicht im Originalprojekt nach Änderungen an App, gemeinsamer Bibliothek oder Build-Konfiguration auf main sowie bei manuellem Start auf main eine APK mit fortlaufender Versionsnummer. Das Environment `production` benötigt `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS` und `ANDROID_KEY_PASSWORD`. Für Updates denselben Signaturschlüssel behalten.

Android SDK und JDK über Visual Studio mit der Komponente „.NET Multi-platform App UI development“ oder den .NET-Android-Werkzeugen einrichten. Aus dem Projektordner bauen und auf einem angeschlossenen Gerät oder Emulator starten:

```powershell
dotnet workload restore TrashTenor.App/TrashTenor.App.csproj
dotnet build TrashTenor.App/TrashTenor.App.csproj -c Debug -f net10.0-android
dotnet build TrashTenor.App/TrashTenor.App.csproj -t:Run -c Debug -f net10.0-android
```

Beim ersten Start die HTTPS-Adresse des Dienstes und den Haushaltsschlüssel eingeben und Android-Benachrichtigungen erlauben. Für den lokalen Emulator ist im Debug-Build `http://10.0.2.2:8080` die Adresse des Entwicklungsrechners.

Unter **Erinnerungen** das eigene Kürzel separat für Android eintragen (leer für alle Dienste) und optional Chathinweise aktivieren. Der erste Abruf setzt den Ausgangsstand. Danach meldet Android neue Nachrichten einschließlich eigener beim nächsten Hintergrundabruf. Mit aktivem Chat oder aktivierten Bestätigungen prüft WorkManager ungefähr alle 15 Minuten, auch außerhalb der Erinnerungsfenster. Das kann einen schlafenden Server wecken. In der Zeitzone Europe/Berlin gibt es am Vorabend je ein Erinnerungsfenster ab 18, 19, 20 und 21 Uhr. Pro Gerät und Fenster erscheint höchstens ein Hinweis für die noch offenen Tonnen. Android bestimmt die tatsächliche Ausführungszeit. Nach einem verspäteten Abruf zählt nur das aktuelle Fenster, ab 22 Uhr endet die Erinnerung. Chatnachrichten erscheinen im geöffneten Gespräch.

## Prüfen

```powershell
dotnet test TrashTenor.Tests/TrashTenor.Tests.csproj -c Release
dotnet publish TrashTenor.Api/TrashTenor.Api.csproj -c Release
```

Die Tests prüfen den Import, Mehrfachleerungen, Änderungen der Rotation, die gemeinsamen Web-/Android-API-Abläufe, Kalenderzeitzone und Erinnerungsfenster. Für einen Gerätetest zwei Kürzel und eine Leerung für morgen anlegen, im Browser quittieren und in der App aktualisieren. Anschließend die Quittierung zurücksetzen und denselben Tageschat auf beiden Geräten öffnen.
