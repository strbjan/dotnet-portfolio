using System.Runtime.InteropServices;

namespace WindowsAudioManager;

internal sealed class AudioManagerForm : Form
{
    private static readonly Color Ink = Color.FromArgb(22, 38, 60);
    private static readonly Color MutedInk = Color.FromArgb(57, 78, 105);
    private static readonly Color Accent = Color.FromArgb(23, 80, 175);

    private readonly ComboBox _devices = new()
    {
        AccessibleName = "Playback device", DropDownStyle = ComboBoxStyle.DropDownList,
        Dock = DockStyle.Fill, DisplayMember = nameof(PlaybackDevice.DisplayName)
    };
    private readonly TrackBar _volume = new()
    {
        AccessibleName = "Master volume", Minimum = 0, Maximum = 100, LargeChange = 10,
        SmallChange = 1, TickFrequency = 10, Dock = DockStyle.Fill, Enabled = false
    };
    private readonly CheckBox _mute = new()
    {
        Text = "&Mute selected device", AutoSize = true, Enabled = false, Margin = new Padding(3, 10, 3, 4)
    };
    private readonly Label _volumeText = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, Text = "—", ForeColor = Accent
    };
    private readonly Label _status = new()
    {
        Dock = DockStyle.Fill, ForeColor = MutedInk, Text = "Loading playback devices..."
    };

    private bool _refreshing;
    private PlaybackDevice? SelectedDevice => _devices.SelectedItem as PlaybackDevice;

    public AudioManagerForm()
    {
        Text = "Windows Audio Manager";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(243, 247, 252);
        ForeColor = Ink;
        ClientSize = new Size(640, 380);
        MinimumSize = new Size(550, 425);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 2, RowCount = 10
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
        foreach (var height in new[] { 40, 35, 18, 30, 42, 32, 28, 54, 44 })
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        void AddWide(Control control, int row)
        {
            layout.Controls.Add(control, 0, row);
            layout.SetColumnSpan(control, 2);
        }

        AddWide(new Label
        {
            Text = "Windows Audio Manager", Font = new Font("Segoe UI", 21, FontStyle.Bold), Dock = DockStyle.Fill
        }, 0);
        AddWide(new Label
        {
            Text = "Choose a playback device and adjust its master volume.", ForeColor = MutedInk, Dock = DockStyle.Fill
        }, 1);
        AddWide(new Label { Text = "&Playback device", Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomLeft }, 3);
        layout.Controls.Add(_devices, 0, 4);
        var refresh = new Button
        {
            Text = "&Refresh", Dock = DockStyle.Top, Height = 30,
            ForeColor = Color.White, BackColor = Accent, FlatStyle = FlatStyle.Flat
        };
        refresh.FlatAppearance.BorderSize = 0;
        layout.Controls.Add(refresh, 1, 4);
        AddWide(_mute, 5);
        AddWide(new Label { Text = "Master volume", Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomLeft }, 6);
        layout.Controls.Add(_volume, 0, 7);
        layout.Controls.Add(_volumeText, 1, 7);
        AddWide(_status, 8);
        Controls.Add(layout);

        Shown += (_, _) => RefreshDevices();
        refresh.Click += (_, _) => RefreshDevices();
        _devices.SelectedIndexChanged += (_, _) =>
        {
            if (!_refreshing) ShowCurrentState();
        };
        _volume.Scroll += (_, _) =>
        {
            if (!_refreshing && SelectedDevice is { } selected)
                RunAudioOperation(() =>
                {
                    CoreAudioService.SetVolume(selected.Id, _volume.Value);
                    _volumeText.Text = $"{_volume.Value}%";
                    _status.Text = "Master volume updated.";
                });
        };
        _mute.CheckedChanged += (_, _) =>
        {
            if (!_refreshing && SelectedDevice is { } selected)
                RunAudioOperation(() =>
                {
                    CoreAudioService.SetMute(selected.Id, _mute.Checked);
                    _status.Text = _mute.Checked ? "Playback device muted." : "Playback device unmuted.";
                });
        };
    }

    private void RefreshDevices()
    {
        var previousId = SelectedDevice?.Id;
        _refreshing = true;
        try
        {
            RunAudioOperation(() =>
            {
                var devices = CoreAudioService.GetDevices().ToList();
                _devices.DataSource = devices;
                var previousIndex = devices.FindIndex(device => device.Id == previousId);
                if (previousIndex >= 0)
                    _devices.SelectedIndex = previousIndex;
                ShowCurrentState();
            });
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ShowCurrentState()
    {
        var wasRefreshing = _refreshing;
        _refreshing = true;
        try
        {
            RunAudioOperation(() =>
            {
                if (SelectedDevice is not { } selected)
                {
                    _volume.Enabled = _mute.Enabled = false;
                    _volumeText.Text = "—";
                    _status.Text = "No active playback devices. Connect one and click Refresh.";
                    return;
                }
                var state = CoreAudioService.Read(selected.Id);
                _volume.Value = state.VolumePercent;
                _volumeText.Text = $"{state.VolumePercent}%";
                _mute.Checked = state.Muted;
                _volume.Enabled = _mute.Enabled = true;
                _status.Text = "Changes apply to this device in Windows.";
            });
        }
        finally
        {
            _refreshing = wasRefreshing;
        }
    }

    private void RunAudioOperation(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            _volume.Enabled = _mute.Enabled = false;
            _volumeText.Text = "—";
            _status.Text = $"Windows audio is unavailable (0x{ex.HResult:X8}). Connect a device and click Refresh.";
        }
    }
}
