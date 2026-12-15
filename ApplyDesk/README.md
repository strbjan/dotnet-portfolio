# ApplyDesk

**A local job application tracker built with C# and ASP.NET Core.** Collect roles, move applications through a five-stage board, and see when it's time to follow up. The UI is in German and all demo data is fictional.

This folder is the local, single-user edition. [Hosted ApplyDesk](https://applydesk.jnstbr.com/login) is a separate, signed-in app; its accounts, hosted link import and AI features are not included here. The Mac wrapper can be built from [MacApps](../MacApps/).
![ApplyDesk board with fictional applications](docs/dashboard.png)

## Start on macOS with VS Code

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (Arm64 for Apple Silicon; x64 for Intel). Check with `dotnet --list-sdks`.
2. From the repository root, open the **ApplyDesk** folder in VS Code. In the VS Code terminal, run:

   ```sh
   dotnet run
   ```

3. Open [http://127.0.0.1:5187](http://127.0.0.1:5187) in your browser. Click **Beispieldaten laden**. No Node.js, Docker, external database, or API key needed. The included VS Code task **ApplyDesk starten** runs the same app.

To try the core flow: open **Application Support Engineer**, move it to **Gespräch**, save, and reopen it to see the status history. Toggle **Fällig / überfällig** to see outstanding follow-ups. **CSV exportieren** downloads the whole board, not only the filtered view.

## What it covers

- Add, edit and delete roles; store job links, salary, notes and follow-up dates.
- Five status columns, searchable cards, dashboard counts and dated status history.
- Local JSON storage that survives a restart. Writes are serialized within the process and replace the saved file only after the new data is written.
- CSV export with quoting and protection against spreadsheet formula evaluation in text cells.
- Server-side validation, loopback-only requests, and browser request checks for writes.

`Program.cs` contains the HTTP routes, `Jobs.cs` contains the data model and validation, `BoardStore.cs` handles local persistence, and `wwwroot/` contains the dependency-free frontend. The default data folder is `ApplyDesk` under .NET's per-user `LocalApplicationData` location. To use a disposable board:

```sh
ApplyDesk__DataDir="$(mktemp -d)" dotnet run
```

The app is intended for one user and one process per data folder. It is not designed for public hosting or concurrent multi-user editing. It does not send emails or applications, crawl job boards, issue background notifications, or sync across devices. Optional local files can feed in confirmed submissions, found roles and assessments as described below. The board and exports are not encrypted; do not commit real application data.

## Tests

```sh
dotnet build
python3 tests/smoke.py
```

The smoke test uses only Python's standard library. It launches the app with temporary storage and tests validation, create/update/delete, status history, save/restart, demo data, and CSV export.

AI-assisted portfolio demo. No actual application records, personal files, or employer source code are included.

## Optional: privater lokaler Import bestätigter Bewerbungen

ApplyDesk liest **keine E-Mails** und benötigt keine Mail-Zugangsdaten. Ein
separat eingerichteter, autorisierter Helfer kann bestätigte Bewerbungen als
reine Metadaten in **`sync-inbox.json`** im jeweiligen ApplyDesk-Datenordner
ablegen (gleicher Ordner wie `board.json`; `ApplyDesk__DataDir` gilt auch
für den Import). Die App prüft beim Start und alle 15 Sekunden, solange sie
läuft, oder direkt über **Import prüfen**. Eine reine Bestätigung ist keine
Termin-, Absage- oder Angebotsaktualisierung.

```json
{
  "version": 1,
  "events": [{
    "eventId": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
    "kind": "application-confirmed",
    "company": "Fiktive Firma",
    "title": "IT Support",
    "location": "Wien",
    "appliedAt": "2026-03-04T15:22:00+01:00"
  }]
}
```

Der Absender erzeugt eine stabile 64-stellige Hex-ID (etwa SHA-256 über
eine interne Quell-ID) und ersetzt die Datei atomar aus einer temporären
Datei im selben Ordner. Unverarbeitete Ereignisse aus der vorigen Datei
bleiben in der neuen Momentaufnahme; die Quell-ID darf sich beim erneuten
Abruf nicht ändern. `location` ist optional. Maximal 500 Ereignisse und
256 KiB pro Datei. Keine Mailtexte, Anhänge, Adressen oder Anmeldedaten.
Keine privaten Dateien ins Git-Repository legen.

Neue Bestätigungen werden als **Beworben** mit ursprünglichem Zeitpunkt
im Statusverlauf angelegt. Existierende Firmen-/Positionskombinationen
werden nach einer Normalisierung nicht verändert. Die lokale
`sync-receipts.json` hält nur stabile IDs und Importstatus vor, damit
wiederholte Ereignisse auch nach Neustart oder manuellem Löschen nicht
neu angelegt werden. Eine ungültige Datei wird vollständig abgelehnt,
bestehende Einträge bleiben unverändert. Ohne eingerichteten Helfer
wartet die App auf eine lokale Datei; es gibt keine Cloud-Synchronisation.

Test mit ausschließlich fiktiven Daten: `dotnet build && python3 tests/sync.py`.

### Stellenvorschläge zusätzlich übernehmen (Schema v2)

Bei gemischten Stapeln `version: 2` setzen. Bestätigungen behalten ihren
bisherigen Aufbau; optional darf eine bestätigte Bewerbung in v2 dieselbe
direkte HTTPS-Inserats-URL angeben. Ein Vorschlag enthält ausschließlich
öffentliche Angaben zur Stelle:

```json
{
  "version": 2,
  "events": [{
    "eventId": "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789",
    "kind": "job-suggestion",
    "company": "Fiktive Firma",
    "title": "IT Support",
    "location": "Wien",
    "url": "https://example.com/jobs/demo",
    "summary": "Ab 3.400 € brutto; hybrid; Erfahrung mit Windows hilfreich.",
    "discoveredAt": "2026-03-04T15:00:00+01:00"
  }]
}
```

`location` und `summary` sind optional; die Kurzinfo darf maximal 600
Zeichen lang sein. Jeder Vorschlag wird als **Gemerkt** angelegt, nicht
als abgeschickte Bewerbung. ApplyDesk erkennt Duplikate über normalisierte
Firma und Rolle oder dieselbe URL (abgesehen von Trackingparametern wie
`utm_source`). Über **Inserat öffnen** bewirbst du dich selbst; erst danach
klickst du in ApplyDesk **Als beworben markieren**. Dieser Klick ändert nur
dein Board und sendet nichts.

Eine echte **Bewerbungsbestätigung** darf einen eindeutig zugeordneten,
noch nie anders bearbeiteten Vorschlag von **Gemerkt** auf **Beworben**
setzen. Alle vorhandenen Eingaben bleiben erhalten; manuell gepflegte
Einträge ohne Vorschlagsherkunft und Fälle mit mehreren Zuordnungen werden
nicht automatisch geändert. Abgeschlossene oder bereits weiter bearbeitete
Einträge werden nicht herabgestuft. Test: `python3 tests/suggestions.py`.

### Neue Stellen und Profilpassung

Das Board öffnet mit **Neue Stellen**. Die Ansicht zeigt noch nicht abgeschickte
importierte Vorschläge, sortiert nach Funddatum. Mit **Bewerbungen** wechselt
man zu Status, Notizen und Wiedervorlagen. Ein Klick auf eine Stelle zeigt das
Originalinserat, Kurzüberblick, Anforderungen und die Einschätzung zu Passung
und Hürden. Sterne sind qualitative Profilpassung, keine Vermittlungs- oder
Zusagechance. Ohne Einschätzung erscheint **Noch nicht bewertet**.

Optionale v2-Felder für `job-suggestion`:

| Feld | Inhalt |
| --- | --- |
| `summary` | Öffentlicher Kurzüberblick, z.B. Gehalt und Benefits (bis 600 Zeichen) |
| `requirements` | Bis 8 kurze Muss-/Wunschbedingungen (je bis 180 Zeichen) |
| `fitStars` | Ganzzahl von 1 bis 5 |
| `fitReason` | Kurze Begründung der Profilpassung (bis 260 Zeichen) |
| `strengths`, `gaps` | Je bis 5 kurze Stärken oder offene Punkte (je bis 160 Zeichen) |

Ergänzt der Helfer die Daten eines bestehenden importierten Inserats, darf
dieselbe Ereignis-ID mit derselben URL erneut erscheinen. Dann aktualisiert
ApplyDesk ausschließlich die importierte Einschätzung und lässt ersten
Fundzeitpunkt, Bewerbungsstatus, Notizen und manuelle Eingaben bestehen.
Die App legt dabei keine gelöschten Einträge erneut an. Nicht übergebene
Felder bleiben bestehen. Ohne übereinstimmende URL gibt es kein Update.

### Bewertungen anfragen

**Neue Stellen → Bewertungen anfragen** legt fehlende Bewertungen lokal zur
nächsten Prüfung vor. Erst dieser Knopf schreibt `rating-requests.json`. Es
werden nur gemerkte, unbewertete Stellen mit öffentlicher HTTPS-Inserats-URL
berücksichtigt, auch manuell angelegte Einträge. Keine privaten Notizen,
Maildaten, Bewerbungsunterlagen oder Bewerbungsstatus werden in die
Anfragedatei geschrieben. Eine Anfrage ist nicht sofort erledigt und die
App selbst kontaktiert weder den Assistenten noch einen Arbeitgeber.

Privater Datenordner, separate Dateien (je maximal 200 Einträge und 256 KiB):

- `rating-requests.json`: `{"version":1,"requests":[{"requestId":"<SHA-256>",
  "jobId":"<UUID>","company":"Beispiel","title":"Testrolle","location":"Wien",
  "url":"https://example.com/job/1","requestedAt":"2026-03-04T15:22:00+01:00"}]}`.
  Nicht erneut verarbeiten, wenn dieselbe `requestId` wieder erscheint.
- `rating-responses.json`: `{"version":1,"responses":[{"jobId":"<UUID>",
  "requestId":"<SHA-256>","url":"https://example.com/job/1","fitStars":4,
  "fitReason":"Fiktive Begründung"}]}`. Der Helfer ersetzt diese Datei atomar.
  Für einen bereits importierten Vorschlag kann statt `jobId` und
  `requestId` dessen `sourceEventId` verwendet werden. Die URL muss
  weiterhin der ursprünglichen Inserats-URL entsprechen. Für Zusatzfelder
  (`summary`, `requirements`, `strengths`, `gaps`) gelten die obigen Limits.

Beim Start und alle 15 Sekunden prüft die App lokal auf Rückmeldungen. Nur
eine noch fehlende Einschätzung wird ergänzt; bestehende Bewertungen und
manuelle Felder werden nicht überschrieben. Gelöschte oder falsche IDs
erzeugen keine Bewerbungen. Fehlen die nötigen Fakten zur Stelle, bleibt
sie unbewertet. Niemals diese privaten Dateien ins öffentliche Repo legen.
Test mit ausschließlich fiktiven Daten: `python3 tests/ratings.py`.

### Sofortanalyse ohne Cloud oder Account

Im Tab **Neue Stellen** das lokale Profil mit Kenntnissen und Wunschorten
hinterlegen, dann bei einer gemerkten Stelle **Jetzt analysieren** wählen.
Für unterstützte Einzelinserate auf karriere.at und DEVjobs.at versucht die App
einen direkten Abruf. Wenn ein Portal den Abruf nicht zulässt oder keine
maschinell lesbare Jobbeschreibung liefert, können Aufgaben und Anforderungen
eingefügt werden. Der Text und das Profil werden nicht an einen KI-Dienst
übermittelt. Der Regeln-Abgleich markiert erkannte Überschneidungen und offene
Punkte und ist keine Zusage- oder Einladungsprognose. Persönliche Bewertungen
bleiben separat und werden durch die Sofortanalyse nicht überschrieben.

`python3 tests/instant.py` (aus dem Ordner `ApplyDesk`) prüft die Sofortanalyse über die lokale
HTTP-Schnittstelle mit einem fiktiven Inserat in einem temporären Board.
