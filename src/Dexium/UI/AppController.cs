using Dexium.Core.Settings;
using Dexium.Core.Video;
using Dexium.Diagnostics;
using Dexium.Input;
using Dexium.Wired;
using Dexium.Wireless;
using Windows.ApplicationModel.Core;
using Windows.ApplicationModel.ExtendedExecution;
using Windows.Graphics.Display;
using Windows.Media.Playback;
using Windows.System;
using Windows.System.Display;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Dexium.UI;

/// <summary>
/// Wires everything together on the UI thread: the Miracast receiver (wireless DeX), the capture
/// card (wired DeX), Bluetooth keyboard/mouse emulation, input capture and the two screens.
/// </summary>
internal sealed partial class AppController
{
    private enum Mode { Home, Wireless, Wired }

    private const string Area = "App";
    private readonly CoreDispatcher _dispatcher;
    private readonly Grid _shell = new();
    private readonly HomePage _home;
    private readonly SessionView _session;
    private readonly WirelessDexReceiver _receiver = new();
    private readonly BleHidPeripheral _ble = new();
    private readonly DisplayRequest _displayRequest = new();
    private readonly DispatcherTimer _hintTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private InputCapture? _input;
    private CaptureCardSession? _wired;
    private WirelessSession? _wirelessSession;
    private ExtendedExecutionSession? _keepAlive;
    private Mode _mode = Mode.Home;
    private bool _displayRequestActive;
    private bool _initialized;
    private string _videoSizeText = "";

    public AppController(CoreDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        Settings = SettingsStore.Load();
        _home = new HomePage(this);
        _session = new SessionView(this) { Visibility = Visibility.Collapsed };
        _shell.Children.Add(_home);
        _shell.Children.Add(_session);
        _hintTimer.Tick += (_, _) => { _hintTimer.Stop(); _session.SetHint(null); };

        _receiver.StatusChanged += info => RunOnUi(() => _home.UpdateReceiverStatus(info));
        _receiver.PinRequested += c => RunOnUi(() => _home.ShowPin(c));
        _receiver.ApprovalHandler = c => RunOnUiAsync(() => Dialogs.AskApprovalAsync(c));
        _receiver.SessionReadyHandler = s => RunOnUiAsync(() => StartWirelessSessionAsync(s));
        _receiver.SessionEnded += (s, reason) => RunOnUi(() => OnWirelessSessionEnded(s, reason));
        _ble.StatusChanged += status => RunOnUi(() =>
        {
            _home.UpdateBleStatus(status);
            UpdateInputRouting();
        });
    }

    public UIElement Root => _shell;
    public DexiumSettings Settings { get; }
    public ReceiverStatusInfo ReceiverStatus => _receiver.Status;
    public bool IsInputCaptured => _input?.IsCaptured ?? false;
    public bool VerboseLog { get; set; }

    public async Task InitializeAsync()
    {
        if (_initialized) return;
        _initialized = true;
        Log.Info(Area, $"Dexium {typeof(AppController).Assembly.GetName().Version} starting on {Environment.OSVersion}");

        var window = CoreWindow.GetForCurrentThread();
        _input = new InputCapture(window, _ble.Router) { HitTest = _session.IsOnVideo };
        _input.CaptureChanged += OnCaptureChanged;
        window.KeyDown += OnWindowKeyDown;
        ApplyInputSettings();

        _home.UpdateBleStatus(_ble.Status);
        _home.UpdateReceiverStatus(_receiver.Status);
        await RequestKeepAliveAsync();
        await _home.RefreshDevicesAsync();
        if (Settings.BluetoothInput) _ = _ble.StartAsync();
        await RestartReceiverAsync();
    }

    // ---------------- Wireless DeX ----------------

    public Task RestartReceiverAsync() =>
        _receiver.StartAsync(Settings, CoreApplication.GetCurrentView());

    public Task StopReceiverAsync() => _receiver.StopAsync();

    private async Task StartWirelessSessionAsync(WirelessSession session)
    {
        if (_mode == Mode.Wired) await StopWiredAsync();

        var player = new MediaPlayer
        {
            AutoPlay = false,
            // Real-time mode drops the playback buffer the media pipeline would otherwise keep,
            // which is most of the latency difference between Dexium and a TV-style receiver.
            RealTimePlayback = Settings.LowLatency,
            AudioCategory = MediaPlayerAudioCategory.Media,
        };
        player.CommandManager.IsEnabled = false;
        player.MediaFailed += (_, e) => Log.Error("Playback", $"Media failed: {e.Error} {e.ErrorMessage} (0x{e.ExtendedErrorCode?.HResult:X8})");
        player.MediaOpened += (_, _) => Log.Info("Playback", "DeX video started");
        player.Source = session.MediaSource;

        _wirelessSession = session;
        _session.ShowWireless(session, player);
        EnterSession(Mode.Wireless);
        player.Play();
        ReapplyStreamPreferences();
    }

    private void OnWirelessSessionEnded(WirelessSession? session, string reason)
    {
        if (_mode != Mode.Wireless) return;
        if (session is not null && _wirelessSession is not null && !ReferenceEquals(session, _wirelessSession)) return;
        Log.Info(Area, $"Wireless DeX ended: {reason}");
        ExitSession();
    }

    /// <summary>Sends resolution/bitrate/audio preferences to the phone.</summary>
    public void ReapplyStreamPreferences()
    {
        var session = _wirelessSession;
        if (session is null) return;
        var size = StreamSettingsAdvisor.ChooseSize(Settings.Resolution, GetDisplaySize());
        int bitrate = StreamSettingsAdvisor.ChooseBitrate(Settings.Bitrate, size);
        _ = session.ApplyStreamPreferencesAsync(size.Width, size.Height, bitrate, Settings.PlayAudio);
    }

    private static VideoSize GetDisplaySize()
    {
        try
        {
            var info = DisplayInformation.GetForCurrentView();
            return new VideoSize((int)info.ScreenWidthInRawPixels, (int)info.ScreenHeightInRawPixels);
        }
        catch
        {
            return new VideoSize(1920, 1080);
        }
    }

    // ---------------- Wired DeX ----------------

    public async Task StartWiredAsync(CaptureEndpoint video, CaptureEndpoint? audio)
    {
        if (_mode == Mode.Wireless) _receiver.DisconnectActive("Switching to wired DeX");
        if (_mode != Mode.Home) ExitSession();

        var wired = new CaptureCardSession();
        wired.Failed += message => RunOnUi(async () =>
        {
            if (!ReferenceEquals(_wired, wired)) return;
            await StopWiredAsync();
            await Dialogs.ShowMessageAsync("Wired DeX stopped", message);
        });

        var element = _session.ShowWired(video.Name);
        EnterSession(Mode.Wired);
        _wired = wired;
        try
        {
            await wired.StartAsync(video, audio, Settings.CapturePreference, element);
            _session.SetDetails($"{wired.Format?.ToString() ?? "Default format"} · audio: {wired.AudioDeviceName ?? "none"}");
            _videoSizeText = wired.Format is { } f ? $"{f.Width}×{f.Height}" : "";
            UpdateInputRouting();
        }
        catch (UnauthorizedAccessException)
        {
            await StopWiredAsync();
            await Dialogs.ShowMessageAsync("Camera access is off",
                "Windows treats the HDMI capture card as a camera. Allow Dexium under Settings → Privacy & security → Camera (and Microphone for audio).",
                "Open settings", () => OpenUri("ms-settings:privacy-webcam"));
        }
        catch (Exception ex)
        {
            Log.Error("Wired", "Starting the capture card failed", ex);
            await StopWiredAsync();
            await Dialogs.ShowMessageAsync("Couldn't start wired DeX",
                $"{ex.Message}\n\nCheck that the capture card is plugged into a USB 3 port and isn't open in another app (OBS, Camera…).");
        }
    }

    private async Task StopWiredAsync()
    {
        var wired = _wired;
        _wired = null;
        if (wired is not null) await wired.StopAsync();
        if (_mode == Mode.Wired) ExitSession();
    }

    public async Task EndSessionAsync()
    {
        switch (_mode)
        {
            case Mode.Wireless:
                _receiver.DisconnectActive();
                ExitSession();
                break;
            case Mode.Wired:
                await StopWiredAsync();
                break;
        }
    }

    // ---------------- Session screen ----------------

    private void EnterSession(Mode mode)
    {
        _mode = mode;
        _videoSizeText = "";
        _home.Visibility = Visibility.Collapsed;
        _session.Visibility = Visibility.Visible;
        if (!_displayRequestActive)
        {
            try { _displayRequest.RequestActive(); _displayRequestActive = true; } catch { }
        }
        if (Settings.FullscreenOnConnect) SetFullscreen(true);
        UpdateInputRouting();
    }

    private void ExitSession()
    {
        _mode = Mode.Home;
        _wirelessSession = null;
        if (_input is not null) _input.Enabled = false;
        _session.ClearMedia();
        _session.Visibility = Visibility.Collapsed;
        _home.Visibility = Visibility.Visible;
        SetFullscreen(false);
        if (_displayRequestActive)
        {
            try { _displayRequest.RequestRelease(); } catch { }
            _displayRequestActive = false;
        }
    }

    public void OnVideoSizeChanged(int width, int height)
    {
        _videoSizeText = $"{width}×{height}";
        UpdateDetails();
    }

    private void UpdateDetails()
    {
        if (_mode != Mode.Wireless) return;
        string input = _ble.IsConnected ? "Bluetooth keyboard & mouse" :
            Settings.MiracastKeyboardFallback ? "Miracast keyboard" : "no PC input";
        _session.SetDetails(string.Join(" · ", new[] { _videoSizeText, input }.Where(s => s.Length > 0)));
    }

    public void ToggleFullscreen() => SetFullscreen(!ApplicationView.GetForCurrentView().IsFullScreenMode);

    private void SetFullscreen(bool fullscreen)
    {
        var view = ApplicationView.GetForCurrentView();
        if (fullscreen && !view.IsFullScreenMode)
        {
            view.FullScreenSystemOverlayMode = FullScreenSystemOverlayMode.Minimal;
            view.TryEnterFullScreenMode();
        }
        else if (!fullscreen && view.IsFullScreenMode)
        {
            view.ExitFullScreenMode();
        }
        _session.SetFullscreen(fullscreen);
    }

    private void OnWindowKeyDown(CoreWindow sender, KeyEventArgs args)
    {
        // Only reached when input isn't captured (captured keys are consumed earlier).
        if (_mode == Mode.Home) return;
        if (args.VirtualKey == VirtualKey.F11)
        {
            ToggleFullscreen();
            args.Handled = true;
        }
    }

    // ---------------- Input ----------------

    public Task SetBluetoothInputAsync(bool enabled)
    {
        Settings.BluetoothInput = enabled;
        SaveSettings();
        if (enabled) return _ble.StartAsync();
        _ble.Stop();
        UpdateInputRouting();
        return Task.CompletedTask;
    }

    public void ApplyInputSettings()
    {
        _ble.Router.MetaKey = Settings.MetaKey;
        _ble.Router.Mouse.Sensitivity = Settings.MouseSensitivity;
    }

    /// <summary>Chooses between Bluetooth HID input and the Miracast keyboard channel and updates hints.</summary>
    public void UpdateInputRouting()
    {
        bool inSession = _mode != Mode.Home;
        bool ble = _ble.IsConnected;
        if (_input is not null) _input.Enabled = inSession && ble;

        if (_wirelessSession is not null)
            _wirelessSession.SetKeyboardBackChannel(!ble && Settings.MiracastKeyboardFallback);

        UpdateDetails();
        UpdateHint();
    }

    private void OnCaptureChanged(bool captured)
    {
        _session.OnCaptureChanged(captured);
        UpdateHint();
    }

    private void UpdateHint()
    {
        _hintTimer.Stop();
        if (_mode == Mode.Home || IsInputCaptured)
        {
            _session.SetHint(null);
            return;
        }

        if (_ble.IsConnected)
        {
            _session.SetHint("Click to use your mouse and keyboard in DeX  ·  Left Ctrl + Left Alt to release");
            return;
        }

        _session.SetHint(_mode == Mode.Wireless && Settings.MiracastKeyboardFallback
            ? "Typing goes to DeX over Miracast. For the mouse, pair this PC with the phone over Bluetooth (see the home screen)."
            : "To control DeX from this PC, pair it with the phone over Bluetooth (see the home screen).");
        _hintTimer.Start();
    }

    // ---------------- Misc ----------------

    public void SaveSettings() => SettingsStore.Save(Settings);

    public void ForgetPhones()
    {
        Settings.TrustedTransmitters.Clear();
        Settings.BlockedTransmitters.Clear();
        SaveSettings();
        _receiver.ClearKnownTransmitters();
        Log.Info(Area, "Forgot all allowed and blocked phones");
    }

    public void ApplyFix(ReceiverFix fix)
    {
        switch (fix)
        {
            case ReceiverFix.InstallWirelessDisplay:
                OpenUri("ms-settings:optionalfeatures");
                _ = Dialogs.ShowMessageAsync("Install Wireless Display",
                    "In Optional features choose \"View features\" (or \"Add a feature\"), search for \"Wireless Display\", install it, then press Restart receiver in Dexium.");
                break;
            case ReceiverFix.OpenProjectionSettings:
                OpenUri("ms-settings:project");
                break;
            case ReceiverFix.OpenWifiSettings:
                OpenUri("ms-settings:network-wifi");
                break;
        }
    }

    public void OpenUri(string uri) => _ = Launcher.LaunchUriAsync(new Uri(uri));

    /// <summary>
    /// Desktop UWP apps are suspended shortly after being minimized, which would stop the
    /// receiver. An extended execution session keeps Dexium listening in the background.
    /// </summary>
    private async Task RequestKeepAliveAsync()
    {
        try
        {
            var session = new ExtendedExecutionSession
            {
                Reason = ExtendedExecutionReason.Unspecified,
                Description = "Keep the Wireless DeX receiver available",
            };
            session.Revoked += (_, e) => Log.Warn(Area, $"Background execution revoked: {e.Reason}");
            var result = await session.RequestExtensionAsync();
            Log.Info(Area, $"Background execution: {result}");
            if (result == ExtendedExecutionResult.Allowed) _keepAlive = session;
            else session.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn(Area, $"Background execution unavailable: {ex.Message}");
        }
    }

    /// <summary>Called when Windows suspends the app anyway.</summary>
    public async Task OnSuspendingAsync()
    {
        if (_mode == Mode.Wired) await StopWiredAsync();
        await _receiver.StopAsync();
        _ble.Stop();
    }

    public async Task OnResumingAsync()
    {
        if (Settings.BluetoothInput) _ = _ble.StartAsync();
        await RestartReceiverAsync();
    }

    private void RunOnUi(Action action)
    {
        if (_dispatcher.HasThreadAccess) { action(); return; }
        _ = _dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => action());
    }

    private Task RunOnUiAsync(Func<Task> action) => RunOnUiAsync(async () => { await action(); return true; });

    private async Task<T> RunOnUiAsync<T>(Func<Task<T>> action)
    {
        if (_dispatcher.HasThreadAccess) return await action();
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
        {
            try { tcs.SetResult(await action()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return await tcs.Task;
    }
}
