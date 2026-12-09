# Windows Audio Manager

A compact C# WinForms utility for inspecting and controlling Windows playback devices. This portfolio demo was rebuilt from the project idea.

- Lists active playback devices, with the Windows multimedia default marked.
- Reads and adjusts the selected device's master volume and mute state through Windows Core Audio (via NAudio).
- Refreshes the device list and current values on demand after hardware or system settings change.

This is an endpoint controller, not an app-by-app mixer. Choosing a device controls it without changing the Windows default.

## Run

Requires Windows 10 or 11, an active playback device, and the .NET 8 SDK. From this folder:

```powershell
dotnet run --project WindowsAudioManager.csproj
```

Files: `AudioManagerForm.cs` owns the UI, and `CoreAudioService.cs` translates device and volume operations to NAudio. No administration, persistent data or network access is required at runtime.

## Windows smoke test

1. Launch the app and check that the default playback device is labeled.
2. Select a playback device. Note its initial volume and mute state so you can restore them.
3. Adjust its master volume and toggle mute. Confirm the changes in **Settings → System → Sound**.
4. Change the same device externally, then click **Refresh**. The app should show the new settings.
5. Connect or disconnect a USB/Bluetooth playback device and refresh. The list should update without closing the app.
6. Restore the initial playback settings.

The project can be cross-built with `dotnet build WindowsAudioManager.csproj`; the audio smoke test requires Windows and real audio hardware.
