using Dexium.Core.Hid;
using Dexium.Core.Settings;
using Dexium.Core.Video;
using Dexium.Diagnostics;
using Dexium.Input;
using Dexium.Wired;
using Dexium.Wireless;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Dexium.UI;

/// <summary>Start screen: connection instructions and status for wireless DeX, wired DeX and input, plus settings.</summary>
internal sealed partial class HomePage : UserControl
{
    private readonly AppController _app;
    private readonly Grid _cards = new() { ColumnSpacing = 16, RowSpacing = 16 };
    private readonly Border _wirelessCard, _wiredCard, _inputCard;

    // Wireless card
    private readonly (StackPanel Panel, Windows.UI.Xaml.Shapes.Ellipse Dot, TextBlock Label) _wirelessStatus = Ui.StatusLine();
    private readonly TextBlock _receiverName = Ui.Text("", 20, bold: true);
    private readonly TextBlock _wirelessProblem = Ui.Text("", 13, Ui.Warning);
    private readonly Button _fixButton;
    private readonly Border _pinBox;
    private readonly TextBlock _pinText = Ui.Text("", 34, bold: true);
    private readonly TextBlock _pinCaption = Ui.Secondary("");

    // Wired card
    private readonly ComboBox _videoDevices = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "No capture card found" };
    private readonly ComboBox _audioDevices = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _startWired;

    // Input card
    private readonly (StackPanel Panel, Windows.UI.Xaml.Shapes.Ellipse Dot, TextBlock Label) _inputStatus = Ui.StatusLine();
    private readonly TextBlock _inputDetail = Ui.Secondary("");
    private readonly TextBlock _pairName = Ui.Text("", 13.5, bold: true);

    // Diagnostics
    private readonly TextBlock _log = new()
    {
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 11.5,
        Foreground = Ui.Brush(Ui.TextSecondary),
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
    };
    private readonly Border _logPanel;

    public HomePage(AppController app)
    {
        _app = app;
        Background = Ui.Brush(Ui.Background);

        _fixButton = Ui.Button("Fix…", (_, _) => _app.ApplyFix(_app.ReceiverStatus.Fix));
        _fixButton.Visibility = Visibility.Collapsed;
        _pinBox = Ui.Card(Ui.Stack(4, Orientation.Vertical, _pinCaption, _pinText), 14);
        _pinBox.Background = Ui.Brush(Ui.SurfaceRaised);
        _pinBox.Visibility = Visibility.Collapsed;
        _startWired = Ui.Button("Start wired DeX", async (_, _) => await StartWiredAsync(), primary: true);

        _wirelessCard = BuildWirelessCard();
        _wiredCard = BuildWiredCard();
        _inputCard = BuildInputCard();
        _logPanel = Ui.Card(new ScrollViewer { Content = _log, MaxHeight = 260 }, 14);
        _logPanel.Visibility = Visibility.Collapsed;

        var title = Ui.Text("Dexium", 34, bold: true);
        var subtitle = Ui.Secondary("Samsung DeX on this PC — uses your phone's built-in DeX, nothing to install on the phone.", 15);

        var content = Ui.Stack(18, Orientation.Vertical,
            Ui.Stack(4, Orientation.Vertical, title, subtitle),
            _cards,
            BuildSettings(),
            BuildDiagnostics());
        content.Padding = new Thickness(32, 28, 32, 40);
        content.MaxWidth = 1240;

        Content = new ScrollViewer
        {
            Content = content,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        SizeChanged += (_, e) => LayoutCards(e.NewSize.Width);
        LayoutCards(1200);
        Log.EntryAdded += OnLogEntry;
    }

    // ---------------- Cards ----------------

    private Border BuildWirelessCard()
    {
        var restart = Ui.Button("Restart receiver", async (_, _) => await _app.RestartReceiverAsync());
        var steps = Ui.Stack(2, Orientation.Vertical,
            Ui.NumberedStep(1, "Keep Wi-Fi on for this PC. It doesn't need to join a network, but it must support Wi-Fi Direct."),
            Ui.NumberedStep(2, "On your Galaxy, open Quick settings and tap DeX (or Settings → Connected devices → Samsung DeX)."),
            Ui.NumberedStep(3, "Pick this PC from the list. DeX opens here full-screen."));

        return Ui.Card(Ui.Stack(12, Orientation.Vertical,
            Ui.Text("Wireless DeX", 18, bold: true),
            _wirelessStatus.Panel,
            Ui.Stack(2, Orientation.Vertical, Ui.Secondary("Shown on your phone as"), _receiverName),
            _pinBox,
            _wirelessProblem,
            steps,
            Ui.Stack(8, Orientation.Horizontal, restart, _fixButton)));
    }

    private Border BuildWiredCard()
    {
        var refresh = Ui.Button("Refresh", async (_, _) => await RefreshDevicesAsync());
        return Ui.Card(Ui.Stack(12, Orientation.Vertical,
            Ui.Text("Wired DeX", 18, bold: true),
            Ui.Secondary("Phone → USB-C to HDMI adapter (with charging) → USB HDMI capture card → this PC. " +
                         "DeX starts on the phone exactly as with a monitor. Needs a Galaxy with video output over USB-C."),
            Ui.Field("HDMI capture card", _videoDevices),
            Ui.Field("Audio from", _audioDevices),
            Ui.Stack(8, Orientation.Horizontal, _startWired, refresh)));
    }

    private Border BuildInputCard()
    {
        var enabled = Ui.Toggle("Act as a Bluetooth keyboard and mouse for the phone", _app.Settings.BluetoothInput,
            async on => await _app.SetBluetoothInputAsync(on));
        var openBluetooth = Ui.Button("Bluetooth settings", (_, _) => _app.OpenUri("ms-settings:bluetooth"));

        return Ui.Card(Ui.Stack(12, Orientation.Vertical,
            Ui.Text("Keyboard & mouse", 18, bold: true),
            _inputStatus.Panel,
            _inputDetail,
            enabled,
            Ui.Stack(2, Orientation.Vertical,
                Ui.NumberedStep(1, "On your Galaxy: Settings → Connections → Bluetooth, then scan for devices."),
                Ui.Stack(4, Orientation.Horizontal, Ui.Secondary("2.  Tap", 13.5), _pairName, Ui.Secondary("and confirm pairing on both devices.", 13.5)),
                Ui.NumberedStep(3, "Done once — it reconnects by itself. In DeX, click the picture to control it; Left Ctrl + Left Alt gives the mouse back.")),
            openBluetooth));
    }

    private void LayoutCards(double width)
    {
        _cards.Children.Clear();
        _cards.ColumnDefinitions.Clear();
        _cards.RowDefinitions.Clear();
        Border[] cards = [_wirelessCard, _inputCard, _wiredCard];
        int columns = width >= 1100 ? 3 : width >= 720 ? 2 : 1;
        for (int c = 0; c < columns; c++) _cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < cards.Length; i++)
        {
            if (i % columns == 0) _cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(cards[i], i % columns);
            Grid.SetRow(cards[i], i / columns);
            _cards.Children.Add(cards[i]);
        }
    }

    // ---------------- Settings ----------------

    private UIElement BuildSettings()
    {
        var s = _app.Settings;

        var nameBox = new TextBox { Text = s.ReceiverName, PlaceholderText = Environment.MachineName, MaxLength = 32 };
        var applyName = Ui.Button("Apply", async (_, _) =>
        {
            s.ReceiverName = nameBox.Text.Trim();
            _app.SaveSettings();
            await _app.RestartReceiverAsync();
        });
        var nameRow = new Grid { ColumnSpacing = 8 };
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nameRow.Children.Add(nameBox);
        Grid.SetColumn(applyName, 1);
        nameRow.Children.Add(applyName);

        var approval = Ui.Combo(
        [
            (ConnectionApproval.AskFirstTime, "Ask the first time a phone connects"),
            (ConnectionApproval.AskEveryTime, "Ask every time"),
            (ConnectionApproval.RequirePin, "Require a PIN"),
            (ConnectionApproval.AllowAll, "Allow any phone"),
        ], s.Approval, async v => { s.Approval = v; _app.SaveSettings(); await _app.RestartReceiverAsync(); });

        var resolution = Ui.Combo(
        [
            (ResolutionPreset.Auto, "Auto (match this display, up to 1080p)"),
            (ResolutionPreset.Hd720, "1280 × 720"),
            (ResolutionPreset.FullHd1080, "1920 × 1080"),
            (ResolutionPreset.Qhd1440, "2560 × 1440 (if the phone supports it)"),
            (ResolutionPreset.Uhd2160, "3840 × 2160 (if the phone supports it)"),
        ], s.Resolution, v => { s.Resolution = v; _app.SaveSettings(); _app.ReapplyStreamPreferences(); });

        var bitrate = Ui.Combo(
        [
            (BitratePreset.Auto, "Auto"),
            (BitratePreset.Low10, "10 Mbit/s (busy Wi-Fi)"),
            (BitratePreset.Medium20, "20 Mbit/s"),
            (BitratePreset.High40, "40 Mbit/s"),
            (BitratePreset.Max60, "60 Mbit/s (best quality)"),
        ], s.Bitrate, v => { s.Bitrate = v; _app.SaveSettings(); _app.ReapplyStreamPreferences(); });

        var meta = Ui.Combo(
        [
            (MetaKeySource.WindowsKey, "Windows key (when Windows allows it)"),
            (MetaKeySource.RightCtrl, "Right Ctrl"),
            (MetaKeySource.RightAlt, "Right Alt"),
            (MetaKeySource.CapsLock, "Caps Lock"),
        ], s.MetaKey, v => { s.MetaKey = v; _app.SaveSettings(); _app.ApplyInputSettings(); });

        var capturePref = Ui.Combo(
        [
            (CapturePreference.Smoothness, "Smoothest (highest frame rate)"),
            (CapturePreference.Sharpness, "Sharpest (highest resolution)"),
        ], s.CapturePreference, v => { s.CapturePreference = v; _app.SaveSettings(); });

        var sensitivity = new Slider { Minimum = 0.25, Maximum = 3, StepFrequency = 0.05, Value = s.MouseSensitivity };
        sensitivity.ValueChanged += (_, e) => { s.MouseSensitivity = e.NewValue; _app.SaveSettings(); _app.ApplyInputSettings(); };

        var forget = Ui.Button("Forget allowed and blocked phones", (_, _) => _app.ForgetPhones());

        var left = Ui.Stack(14, Orientation.Vertical,
            Ui.Field("Name shown on the phone", nameRow),
            Ui.Field("When a phone connects", approval),
            Ui.Field("DeX resolution", resolution, "A suggestion to the phone; it picks the closest mode it supports."),
            Ui.Field("Wireless bitrate", bitrate),
            Ui.Field("Wired: capture format", capturePref));

        var right = Ui.Stack(6, Orientation.Vertical,
            Ui.Toggle("Low-latency playback (recommended)", s.LowLatency, v => { s.LowLatency = v; _app.SaveSettings(); }),
            Ui.Toggle("Go full screen when DeX connects", s.FullscreenOnConnect, v => { s.FullscreenOnConnect = v; _app.SaveSettings(); }),
            Ui.Toggle("Play the phone's audio on this PC", s.PlayAudio, v => { s.PlayAudio = v; _app.SaveSettings(); _app.ReapplyStreamPreferences(); }),
            Ui.Toggle("Use the Miracast keyboard channel when Bluetooth isn't connected", s.MiracastKeyboardFallback,
                v => { s.MiracastKeyboardFallback = v; _app.SaveSettings(); _app.UpdateInputRouting(); }),
            Ui.Field("DeX Meta (Search) key", meta, "Windows reserves its own Windows key for shortcuts like Win+L."),
            Ui.Field("Mouse speed", sensitivity),
            forget);

        var grid = new Grid { ColumnSpacing = 32 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        return Ui.Card(Ui.Stack(16, Orientation.Vertical, Ui.Text("Settings", 18, bold: true), grid));
    }

    private UIElement BuildDiagnostics()
    {
        var toggle = Ui.Button("Show log", (_, _) => { });
        toggle.Click += (_, _) =>
        {
            bool show = _logPanel.Visibility == Visibility.Collapsed;
            _logPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = show ? "Hide log" : "Show log";
            if (show) RenderLog();
        };
        var openFolder = Ui.Button("Open log folder", async (_, _) =>
            await Windows.System.Launcher.LaunchFolderAsync(Windows.Storage.ApplicationData.Current.LocalFolder));
        return Ui.Stack(10, Orientation.Vertical, Ui.Stack(8, Orientation.Horizontal, toggle, openFolder), _logPanel);
    }

    private void OnLogEntry(LogEntry entry)
    {
        if (_logPanel.Visibility != Visibility.Visible) return;
        _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, RenderLog);
    }

    private void RenderLog() =>
        _log.Text = string.Join(Environment.NewLine, Log.Snapshot.Where(e => e.Level >= LogLevel.Info || _app.VerboseLog).TakeLast(200));

    // ---------------- Status updates (UI thread) ----------------

    public void UpdateReceiverStatus(ReceiverStatusInfo info)
    {
        _receiverName.Text = info.ReceiverName;
        _pairName.Text = $"\"{Environment.MachineName}\"";
        (string label, Windows.UI.Color color) = info.State switch
        {
            ReceiverState.Listening => ("Ready — waiting for your phone", Ui.Good),
            ReceiverState.Connecting => ("Phone connecting…", Ui.Accent),
            ReceiverState.Connected => ("DeX connected", Ui.Good),
            ReceiverState.Starting => ("Starting…", Ui.Idle),
            ReceiverState.Stopped => ("Stopped", Ui.Idle),
            _ => ("Unavailable", Ui.Bad),
        };
        _wirelessStatus.Label.Text = label;
        _wirelessStatus.Dot.Fill = Ui.Brush(color);

        string? problem = info.Problem;
        if (problem is null && info.WifiNotOptimized)
            problem = "This PC's Wi-Fi driver isn't optimized for Miracast; expect extra lag. A recent driver or a 5 GHz/6 GHz adapter helps.";
        _wirelessProblem.Text = problem ?? "";
        _wirelessProblem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;

        _fixButton.Visibility = info.Fix == ReceiverFix.None ? Visibility.Collapsed : Visibility.Visible;
        _fixButton.Content = info.Fix switch
        {
            ReceiverFix.InstallWirelessDisplay => "Install Wireless Display",
            ReceiverFix.OpenProjectionSettings => "Projection settings",
            ReceiverFix.OpenWifiSettings => "Wi-Fi settings",
            _ => "Fix…",
        };
        if (info.State != ReceiverState.Connecting) ShowPin(null);
    }

    public void ShowPin(IncomingConnection? connection)
    {
        if (connection?.Pin is null)
        {
            _pinBox.Visibility = Visibility.Collapsed;
            return;
        }
        _pinCaption.Text = $"Enter this PIN on {connection.PhoneName}:";
        _pinText.Text = connection.Pin;
        _pinBox.Visibility = Visibility.Visible;
    }

    public void UpdateBleStatus(BleInputStatus status)
    {
        (string label, Windows.UI.Color color) = status.State switch
        {
            BleInputState.Connected => ($"Connected to {status.PhoneName ?? "your phone"}", Ui.Good),
            BleInputState.Advertising => ("Ready to pair — waiting for your phone", Ui.Accent),
            BleInputState.Starting => ("Starting…", Ui.Idle),
            BleInputState.Off => ("Off", Ui.Idle),
            BleInputState.NotSupported => ("Not supported by this PC's Bluetooth adapter", Ui.Warning),
            BleInputState.NoAdapter => ("Bluetooth unavailable", Ui.Warning),
            _ => ("Error", Ui.Bad),
        };
        _inputStatus.Label.Text = label;
        _inputStatus.Dot.Fill = Ui.Brush(color);

        string detail = status.State switch
        {
            BleInputState.NotSupported or BleInputState.NoAdapter or BleInputState.Error =>
                (status.Detail ?? "") + (_app.Settings.MiracastKeyboardFallback
                    ? " Keyboard input still works through Miracast during wireless DeX; for the mouse, pair a Bluetooth mouse with the phone."
                    : " Pair a Bluetooth keyboard and mouse with the phone instead."),
            _ => status.Detail ?? "",
        };
        _inputDetail.Text = detail;
        _inputDetail.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------------- Wired devices ----------------

    public async Task RefreshDevicesAsync()
    {
        var videos = await CaptureCardSession.FindVideoDevicesAsync();
        var audios = await CaptureCardSession.FindAudioInputsAsync();

        _videoDevices.Items.Clear();
        foreach (var v in videos)
        {
            var item = new ComboBoxItem { Content = v.Name, Tag = v };
            _videoDevices.Items.Add(item);
            if (v.Id == _app.Settings.CaptureDeviceId) _videoDevices.SelectedItem = item;
        }
        if (_videoDevices.SelectedItem is null && _videoDevices.Items.Count > 0)
        {
            // Prefer something that looks like a capture card over the built-in webcam.
            var likely = _videoDevices.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
                ((CaptureEndpoint)i.Tag).Name.Contains("capture", StringComparison.OrdinalIgnoreCase) ||
                ((CaptureEndpoint)i.Tag).Name.Contains("hdmi", StringComparison.OrdinalIgnoreCase) ||
                ((CaptureEndpoint)i.Tag).Name.Contains("cam link", StringComparison.OrdinalIgnoreCase));
            _videoDevices.SelectedItem = likely ?? _videoDevices.Items[0];
        }

        _audioDevices.Items.Clear();
        var auto = new ComboBoxItem { Content = "Automatic (the capture card's audio)", Tag = "" };
        _audioDevices.Items.Add(auto);
        _audioDevices.Items.Add(new ComboBoxItem { Content = "No audio", Tag = "none" });
        foreach (var a in audios) _audioDevices.Items.Add(new ComboBoxItem { Content = a.Name, Tag = a });
        _audioDevices.SelectedItem = _audioDevices.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
            (i.Tag is CaptureEndpoint a && a.Id == _app.Settings.CaptureAudioDeviceId) ||
            (i.Tag is string t && t == _app.Settings.CaptureAudioDeviceId)) ?? auto;

        _startWired.IsEnabled = _videoDevices.Items.Count > 0;
        _audioCache = audios;
    }

    private IReadOnlyList<CaptureEndpoint> _audioCache = [];

    private async Task StartWiredAsync()
    {
        if (_videoDevices.SelectedItem is not ComboBoxItem { Tag: CaptureEndpoint video }) return;

        CaptureEndpoint? audio = null;
        string audioSetting = "";
        switch ((_audioDevices.SelectedItem as ComboBoxItem)?.Tag)
        {
            case CaptureEndpoint chosen:
                audio = chosen;
                audioSetting = chosen.Id;
                break;
            case "none":
                audioSetting = "none";
                break;
            default:
                audio = CaptureDeviceMatcher.FindAudioFor(video, _audioCache);
                break;
        }

        _app.Settings.CaptureDeviceId = video.Id;
        _app.Settings.CaptureAudioDeviceId = audioSetting;
        _app.SaveSettings();
        _startWired.IsEnabled = false;
        try { await _app.StartWiredAsync(video, audio); }
        finally { _startWired.IsEnabled = true; }
    }
}
