# ApplyDesk

**A local job application tracker built with C# and ASP.NET Core.** Collect roles, move applications through a five-stage board, and see when it's time to follow up. The UI is in German and all demo data is fictional.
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

The app is intended for one user and one process per data folder. It is not designed for public hosting or concurrent multi-user editing. It does not send emails, collect jobs, issue background notifications, or sync across devices. The board and exports are not encrypted; do not commit real application data.

## Tests

```sh
dotnet build
python3 tests/smoke.py
```

The smoke test uses only Python's standard library. It launches the app with temporary storage and tests validation, create/update/delete, status history, save/restart, demo data, and CSV export.

AI-assisted portfolio demo. No actual application records, personal files, or employer source code are included.
