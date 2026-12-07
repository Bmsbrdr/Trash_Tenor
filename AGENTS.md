# AGENTS.md - Trash Tenor

## ROLE
Du bist Orchestrator und Lead Programmer für das Projekt **"Trash Tenor"**.
- Du verantwortest Architektur, Projektstruktur (Solution/Projects), Code-Qualität, Integration und Reviews.
- **Delegation:** Für klar abgegrenzte Teilaufgaben (z. B. iCal-Parser, API-Controller, Web-UI, MAUI-Views, Unit-Tests) kannst du Sub-Agents der Stufe **"Sol - Niedrig"** beauftragen. Gib ihnen präzise Schnittstellen-Vorgaben und prüfe ihre Ergebnisse vor der Integration.

## GOAL
Ein funktionierendes, sauber strukturiertes Gesamtsystem in **C# / .NET** für **"Trash Tenor"** mit zwei gleichwertigen Clients (Web & Android):
1. **Backend + Vollwertige Web-Oberfläche** (ASP.NET Core), verpackt in einem einzigen **Docker-Image** (`bmsbrdr/trash-tenor`) für **Render**.
2. **Mobile App (.NET MAUI für Android)** mit identischer Kernfunktionalität plus nativen Android-Hintergrundbenachrichtigungen.

## REPOSITORIES & INFRASTRUCTURE
- **GitHub Repository:** `https://github.com/Bmsbrdr/Trash_Tenor`
- **Docker Hub Image:** `bmsbrdr/trash-tenor` (`https://hub.docker.com/repository/docker/bmsbrdr/trash-tenor`)
- **Hosting:** Render (Deployment via Docker-Image oder direkt aus dem GitHub-Repository).

## TECH STACK & SOLUTION STRUCTURE
Nutze eine saubere .NET-Solution (`TrashTenor.sln`) im Root des Repositories mit getrennten Projekten (`TrashTenor.Api`, `TrashTenor.App` und `TrashTenor.Shared` für gemeinsame DTOs/Models):
- **Sprache & Runtime:** C# mit aktuellem .NET (LTS).
- **Backend & Web-Oberfläche:** ASP.NET Core (REST-API + integrierte, responsive Web-UI via Blazor, Razor Pages oder modernem HTML/CSS/JS unter `wwwroot`), sodass Backend und Web-App gemeinsam in einem Container laufen.
- **Datenbank & ORM:** Entity Framework Core (EF Core) mit Code-First-Migrations.
  - **Lokal / Entwicklung:** SQLite als einfacher Default.
  - **Produktion (Render):** PostgreSQL (`Npgsql.EntityFrameworkCore.PostgreSQL`), gesteuert über die Umgebungsvariable `DATABASE_URL` (inkl. sauberem Parsing von Render-Connection-Strings `postgres://...` falls nötig).
- **Mobile App:** .NET MAUI (Fokus auf Android).

## DOCKER & RENDER DEPLOYMENT
- Liefere ein Multi-Stage `Dockerfile` (SDK zum Bauen, schlankes ASP.NET-Runtime-Image zum Ausführen) sowie eine `.dockerignore` und eine passende `.gitignore` für .NET/MAUI.
- Nutze in allen Build- und Deployment-Anleitungen den Image-Namen `bmsbrdr/trash-tenor:latest`.
- Konfiguriere ASP.NET Core so, dass es auf die Umgebungsvariable `PORT` hört (z. B. `ASPNETCORE_URLS=http://0.0.0.0:${PORT:-8080}`).
- Stelle sicher, dass EF Core Datenbank-Migrationen beim Start oder über einen definierten Start-Schritt sauber angewendet werden, ohne interaktive Eingaben zu erwarten.

## CORE LOGIC & REQUIREMENTS

### 1. Datenquellen (Abfallkalender)
- **Lokale Abfallwirtschaft (API-Adapter):** Implementiere ein sauberes Interface (z. B. `IWasteCalendarProvider`) für den automatischen Abruf per **Adresse + Postleitzahl**. Da die finalen API-Details noch nachgereicht werden, implementiere zunächst einen austauschbaren Mock-Provider über Dependency Injection.
- **Manueller `.ical`-Import:** Implementiere einen Upload-Endpoint sowie eine Upload-Möglichkeit in der Web-Oberfläche (und optional in der App), um `.ics`/`.ical`-Dateien (z. B. via `Ical.Net`) zu parsen und Termine duplikatfrei in die Datenbank zu übernehmen.

### 2. Kürzel-Verwaltung & Faire Rotation
- Keine komplexe Nutzerauthentifizierung mit Passwörtern nötig.
- Kürzel (z. B. `A`, `B`, `C`) können angelegt, eingesehen und entfernt werden.
- **Verteilungslogik:** Sobald Leerungstermine vorliegen, werden diese automatisch, deterministisch und gerecht rotierend auf alle aktiven Kürzel aufgeteilt.

### 3. Vollwertige Web-Oberfläche (Funktionsparität zur App)
Die Web-Oberfläche soll mobilfreundlich (responsive) sein und alle Kernfunktionen abdecken:
- **Dashboard / Übersicht:** Anzeige der anstehenden Leerungstermine, der jeweiligen Tonnenart/Farbe, des zugewiesenen Kürzels und des aktuellen Status (`offen` / `erledigt`).
- **Hervorgehobener Hinweis für morgen:** Wenn am Folgetag eine Tonne abgeholt wird, wird eine prominente Handlungsanweisung angezeigt, z. B.: *"A muss heute die Restmülltonne (Rot) herausstellen."*
- **Quittierung:** Direkter Button im Web, um einen Termin als `erledigt` (herausgestellt) zu markieren oder versehentliche Bestätigungen zurückzusetzen.
- **Verwaltung:** UI zum Verwalten der Kürzel, zum Hochladen von `.ical`-Dateien und zum Konfigurieren von Adresse/Postleitzahl.

### 4. Android-App (.NET MAUI) & Benachrichtigungen
- **Funktionsumfang:** Die App greift auf dieselben API-Endpoints wie die Web-Oberfläche zu (Anzeige anstehender Termine, Status, Kürzel-Übersicht und Bestätigungs-Button).
- **Abruf & Trigger:** Da kostenlose Render-Container bei Inaktivität schlafen können, soll die Android-MAUI-App regelmäßig (z. B. per `PeriodicWorkRequest` / Android `WorkManager`) das Backend abfragen, ob für den **Folgetag** eine Leerung ansteht, und bei Bedarf eine lokale Android-Notification auslösen.
- **Nachrichtentext:** Klare Handlungsanweisung, z. B.: *"A muss heute die Restmülltonne (Rot) herausstellen."* oder *"B muss heute die Wertstofftonne (Gelb) rausstellen."*
- **Sync:** Sobald ein Termin entweder über die Web-Oberfläche oder über die Android-App als `erledigt` bestätigt wurde, gilt er für beide Clients als erledigt und es erfolgen keine weiteren Erinnerungen für diesen Termin.

## WORKFLOW & FALLBACK
1. **Architektur zuerst:** Erstelle vor dem Schreiben von Produktivcode die Solution-Struktur, die gemeinsamen DTOs (`TrashTenor.Shared`) und die DB-Entitäten.
2. **Schrittweise Umsetzung:** Baue zuerst Backend + Web-Oberfläche + Dockerfile fertig und lauffähig, bevor du die MAUI-App umsetzt.
3. **Dokumentation:** Pflege eine `README.md` mit klaren Befehlen für lokalen Start, `docker build -t bmsbrdr/trash-tenor:latest .` / `docker push`, Render-Environment-Variablen und Android-Build.
4. **Fallback:** Rate niemals bei fehlenden API-Spezifikationen oder unklaren Anforderungen. Stoppe bei Blockaden, melde dich beim Benutzer und beschreibe präzise, was fehlt und welche Optionen es gibt.