# LabRelay Desktop

**One click. Two real .NET services. One difficult failure to explain.**

Run a lab-report delivery across two local processes and inspect real evidence
from their separate SQLite databases. The app deliberately creates an outage
and an acknowledgement lost after commit. The same delivery ID can be retried
without storing a duplicate result at the practice.

![LabRelay Desktop showing the lost-acknowledgement checkpoint and the committed practice row](Assets/workbench.webp)

### Download

| Platform | Download | Start |
| --- | --- | --- |
| macOS 14+ · Apple Silicon (M series) | [DMG](https://github.com/strbjan/dotnet-portfolio/releases/download/labrelay-desktop-v1.1.0/LabRelay-Desktop-macOS-AppleSilicon.dmg) | Open DMG, drag **LabRelay Desktop** to Applications |
| macOS 14+ · Intel | [DMG](https://github.com/strbjan/dotnet-portfolio/releases/download/labrelay-desktop-v1.1.0/LabRelay-Desktop-macOS-Intel.dmg) | Open DMG, drag **LabRelay Desktop** to Applications |
| Windows 10/11 · x64 | [ZIP](https://github.com/strbjan/dotnet-portfolio/releases/download/labrelay-desktop-v1.1.0/LabRelay-Desktop-Windows-x64.zip) | Extract the **entire** ZIP, then double-click **LabRelayDesktop.exe** |

[Release notes and SHA-256 checksums](https://github.com/strbjan/dotnet-portfolio/releases/tag/labrelay-desktop-v1.1.0) ·
[Package verification runs](https://github.com/strbjan/dotnet-portfolio/actions/workflows/labrelay-desktop.yml)

No SDK, browser, admin rights, database setup, or network connection is
required for the demo. The macOS bundles are ad-hoc signed, **not notarized**.
macOS may block the first launch; this is normal for an independent demo.
On a Mac you manage, check the downloaded file against the release checksum;
after trying to open it you can use **System Settings → Privacy & Security →
Open Anyway** if you choose to trust it. The Windows build is unsigned and may
show a SmartScreen warning. Respect company device policies. If you cannot
run a download, the [recorded HTML replay](https://raw.githubusercontent.com/strbjan/dotnet-portfolio/main/LabRelay/docs/resilience.html)
is a separate no-install alternative.

### Try it

1. Click **Run live demo**. The first report is accepted locally while the practice returns HTTP 503.
2. Watch delivery recover under the same message ID.
3. Reopen **Lost ACK** and compare the unconfirmed sender state with the committed practice row.
4. Compare **Safe retry**: the same ID comes back as a duplicate acknowledgement. There is only one practice application for this revision.
5. Switch between **Sender attempts** and **Receiver receipt** to compare the
   evidence from the two databases. **Copy ID** puts the exact dispatch ID on
   your clipboard. Use the arrow buttons or Left/Right keys after the run.

The interface reveals progressively more detail: delivery path, checkpoint,
then evidence. The signal animation illustrates the currently selected
checkpoint, not a packet capture. Statuses have text labels independent of
color; **Reduce motion** disables the moving signal. The screenshot above
shows the actual app after running the live experiment and opening the receiver view.

The C# Avalonia window calls the same ASP.NET Core transport used in
[LabRelay](../LabRelay/). Neither screenshot playback nor a web view is used.
The desktop launcher starts two child processes on random loopback ports,
requires a per-run request token, and creates fresh temporary databases
containing synthetic fixtures. On normal finish it stops the children and
removes the demo files. Per-run checkpoints stay in the window so reviewers
can inspect evidence at their own pace. The desktop launch mode does not serve
the browser UI or enable direct raw-bundle intake.

### Build or verify

From the repository root with .NET 10 installed:

```bash
dotnet run --project LabRelayDesktop
dotnet run --project LabRelayDesktop -- --verify /tmp/labrelay-desktop-proof.txt
```

The packaged smoke check invokes the executable from each mounted DMG or
extracted ZIP and asserts four live checkpoints, including a real HTTP timeout
and no duplicate application. This is separate from the
[backend test suites](../LabRelay/README.md#reproduce-the-checks).
This is an AI-assisted independent demo, not a medical product or a CGM/ELGA integration.
