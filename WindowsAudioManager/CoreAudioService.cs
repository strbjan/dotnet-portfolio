using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace WindowsAudioManager;

internal sealed record PlaybackDevice(string Id, string Name, bool IsDefault)
{
    public string DisplayName => IsDefault ? $"{Name} (Windows default)" : Name;
}

internal readonly record struct PlaybackState(int VolumePercent, bool Muted);

// Translate between WinForms' integer percentage and Core Audio's 0..1 scalar.
internal static class CoreAudioService
{
    public static IReadOnlyList<PlaybackDevice> GetDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        string? defaultId = null;
        try
        {
            using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            defaultId = defaultDevice.ID;
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490))
        {
            // Core Audio reports ERROR_NOT_FOUND when no default endpoint exists.
        }

        var result = new List<PlaybackDevice>();
        foreach (var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using var device = endpoint;
            result.Add(new(device.ID, device.FriendlyName, device.ID == defaultId));
        }

        return result.OrderByDescending(device => device.IsDefault).ThenBy(device => device.Name).ToArray();
    }

    public static PlaybackState Read(string deviceId)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDevice(deviceId);
        return new(
            Math.Clamp((int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100), 0, 100),
            device.AudioEndpointVolume.Mute);
    }

    public static void SetVolume(string deviceId, int percent)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDevice(deviceId);
        device.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(percent, 0, 100) / 100f;
    }

    public static void SetMute(string deviceId, bool muted)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDevice(deviceId);
        device.AudioEndpointVolume.Mute = muted;
    }
}
