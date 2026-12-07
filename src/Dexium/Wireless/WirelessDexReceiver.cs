using Dexium.Core.Settings;
using Dexium.Diagnostics;
using Windows.ApplicationModel.Core;
using Windows.Media.Miracast;

namespace Dexium.Wireless;

/// <summary>Coarse receiver state for the UI.</summary>
public enum ReceiverState
{
    Starting,
    /// <summary>Visible to phones; waiting for Wireless DeX.</summary>
    Listening,
    /// <summary>A phone is negotiating.</summary>
    Connecting,
    /// <summary>A phone is streaming.</summary>
    Connected,
    /// <summary>Not available (see <see cref="ReceiverStatusInfo.Problem"/>).</summary>
    Unavailable,
    Stopped,
}

/// <summary>What the receiver is doing, plus a human-readable problem/fix if it can't work.</summary>
public sealed record ReceiverStatusInfo(
    ReceiverState State,
    string ReceiverName,
    string? Problem = null,
    ReceiverFix Fix = ReceiverFix.None,
    bool WifiNotOptimized = false);

/// <summary>Remedies the UI can offer for receiver problems.</summary>
public enum ReceiverFix
{
    None,
    /// <summary>Install the "Wireless Display" optional Windows feature.</summary>
    InstallWirelessDisplay,
    /// <summary>Open Settings → System → Projecting to this PC.</summary>
    OpenProjectionSettings,
    /// <summary>Turn on Wi-Fi.</summary>
    OpenWifiSettings,
}

/// <summary>The user's answer to "Allow this phone to connect?".</summary>
public enum ApprovalAnswer { AllowOnce, AllowAlways, Deny, DenyAlways }

/// <summary>A phone asking to start Wireless DeX on this PC.</summary>
public sealed record IncomingConnection(string PhoneName, string MacAddress, string? Pin);

/// <summary>
/// Hosts the Windows Miracast receiver so the phone's built-in <b>Wireless DeX</b> can
/// connect to this PC exactly as it would to a TV or monitor. Windows handles Wi-Fi Direct,
/// RTSP negotiation, RTP/MPEG-TS depacketizing and hardware H.264 decoding; this class owns
/// the receiver lifecycle, connection approval and stream tuning.
/// </summary>
public sealed partial class WirelessDexReceiver : IDisposable
{
    private const string Area = "Wireless";
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private MiracastReceiver? _receiver;
    private MiracastReceiverSession? _session;
    private DexiumSettings _settings = new();
    private WirelessSession? _active;
    private string _receiverName = Environment.MachineName;
    private bool _stopping;

    /// <summary>Raised (on a background thread) whenever receiver status changes.</summary>
    public event Action<ReceiverStatusInfo>? StatusChanged;

    /// <summary>Asks the user whether a phone may connect. Return the user's answer.</summary>
    public Func<IncomingConnection, Task<ApprovalAnswer>>? ApprovalHandler { get; set; }

    /// <summary>Shows the pairing PIN the phone must enter.</summary>
    public event Action<IncomingConnection>? PinRequested;

    /// <summary>A DeX stream is ready to be rendered. The receiver waits for the returned task.</summary>
    public Func<WirelessSession, Task>? SessionReadyHandler { get; set; }

    /// <summary>The DeX stream ended.</summary>
    public event Action<WirelessSession?, string>? SessionEnded;

    public ReceiverStatusInfo Status { get; private set; } = new(ReceiverState.Stopped, Environment.MachineName);

    public WirelessSession? ActiveSession => _active;

    /// <summary>Starts (or restarts with new settings) the Miracast receiver.</summary>
    public async Task StartAsync(DexiumSettings settings, CoreApplicationView? view)
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            _stopping = false;
            _settings = settings;
            await StopCoreAsync().ConfigureAwait(false);
            _stopping = false;
            Publish(new ReceiverStatusInfo(ReceiverState.Starting, _receiverName));

            _receiver = new MiracastReceiver();
            _receiver.StatusChanged += OnReceiverStatusChanged;

            var receiverSettings = _receiver.GetDefaultSettings();
            if (!string.IsNullOrWhiteSpace(settings.ReceiverName))
                receiverSettings.FriendlyName = settings.ReceiverName.Trim();
            receiverSettings.ModelName = "Dexium";
            receiverSettings.ModelNumber = typeof(WirelessDexReceiver).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
            // Approval is handled by Dexium itself (remembered per phone); only PIN mode is delegated
            // to Windows because the PIN must be part of the Wi-Fi Direct/WPS handshake.
            receiverSettings.AuthorizationMethod = settings.Approval == ConnectionApproval.RequirePin
                ? MiracastReceiverAuthorizationMethod.PinDisplayRequired
                : MiracastReceiverAuthorizationMethod.None;
            receiverSettings.RequireAuthorizationFromKnownTransmitters = settings.Approval == ConnectionApproval.RequirePin;

            var apply = await _receiver.DisconnectAllAndApplySettingsAsync(receiverSettings);
            if (apply.Status != MiracastReceiverApplySettingsStatus.Success)
            {
                Log.Warn(Area, $"Applying receiver settings failed: {apply.Status} {apply.ExtendedError?.Message}");
                if (apply.Status == MiracastReceiverApplySettingsStatus.FriendlyNameTooLong)
                {
                    PublishProblem("The receiver name is too long. Use a shorter name in Settings.", ReceiverFix.None);
                    return;
                }
                if (apply.Status is MiracastReceiverApplySettingsStatus.AccessDenied or MiracastReceiverApplySettingsStatus.MiracastNotSupported)
                {
                    PublishProblemFor(apply.Status == MiracastReceiverApplySettingsStatus.AccessDenied
                        ? MiracastReceiverSessionStartStatus.AccessDenied
                        : MiracastReceiverSessionStartStatus.MiracastNotSupported);
                    return;
                }
                // Other failures: carry on with whatever settings Windows kept.
            }

            try { _receiverName = _receiver.GetCurrentSettings().FriendlyName; }
            catch { _receiverName = receiverSettings.FriendlyName; }

            _session = await _receiver.CreateSessionAsync(view);
            _session.AllowConnectionTakeover = true;
            try { _session.MaxSimultaneousConnections = 1; }
            catch (Exception ex) { Log.Debug(Area, $"MaxSimultaneousConnections not settable: {ex.Message}"); }
            _session.ConnectionCreated += OnConnectionCreated;
            _session.MediaSourceCreated += OnMediaSourceCreated;
            _session.Disconnected += OnDisconnected;

            var start = await _session.StartAsync();
            if (start.Status != MiracastReceiverSessionStartStatus.Success)
            {
                Log.Warn(Area, $"Receiver session failed to start: {start.Status} {start.ExtendedError?.Message}");
                PublishProblemFor(start.Status);
                return;
            }

            Log.Info(Area, $"Receiver session started as \"{_receiverName}\"");
            PublishFromReceiverStatus();
        }
        catch (Exception ex)
        {
            Log.Error(Area, "Starting the Miracast receiver failed", ex);
            PublishProblem($"Couldn't start the Miracast receiver: {ex.Message}", ReceiverFix.InstallWirelessDisplay);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
            Publish(new ReceiverStatusInfo(ReceiverState.Stopped, _receiverName));
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>Ends the current DeX session (the phone returns to its own screen).</summary>
    public void DisconnectActive(string reason = "Disconnected on PC")
    {
        var active = _active;
        if (active is null) return;
        try { active.Connection.Disconnect(MiracastReceiverDisconnectReason.DisconnectedByUser, reason); }
        catch (Exception ex) { Log.Warn(Area, $"Disconnect failed: {ex.Message}"); }
    }

    /// <summary>Forget every phone Windows remembers for this receiver.</summary>
    public void ClearKnownTransmitters()
    {
        try { _receiver?.ClearKnownTransmitters(); }
        catch (Exception ex) { Log.Warn(Area, $"ClearKnownTransmitters failed: {ex.Message}"); }
    }

    private Task StopCoreAsync()
    {
        _stopping = true;
        var session = _session;
        _session = null;
        if (session is not null)
        {
            session.ConnectionCreated -= OnConnectionCreated;
            session.MediaSourceCreated -= OnMediaSourceCreated;
            session.Disconnected -= OnDisconnected;
            try { session.Dispose(); }
            catch (Exception ex) { Log.Debug(Area, $"Session dispose: {ex.Message}"); }
        }

        var active = _active;
        _active = null;
        active?.Dispose();

        if (_receiver is not null)
        {
            _receiver.StatusChanged -= OnReceiverStatusChanged;
            _receiver = null;
        }
        return Task.CompletedTask;
    }

    private async void OnConnectionCreated(MiracastReceiverSession sender, MiracastReceiverConnectionCreatedEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var transmitter = args.Connection.Transmitter;
            var incoming = new IncomingConnection(
                string.IsNullOrWhiteSpace(transmitter.Name) ? "Unknown phone" : transmitter.Name,
                transmitter.MacAddress ?? "",
                string.IsNullOrEmpty(args.Pin) ? null : args.Pin);
            Log.Info(Area, $"Connection from \"{incoming.PhoneName}\" ({incoming.MacAddress})");
            Publish(Status with { State = ReceiverState.Connecting });

            if (incoming.Pin is not null)
                PinRequested?.Invoke(incoming);

            var decision = ApprovalPolicy.Decide(_settings, incoming.MacAddress);
            bool allow = decision == ApprovalDecision.Accept;
            if (decision == ApprovalDecision.Ask)
            {
                var handler = ApprovalHandler;
                var answer = handler is null ? ApprovalAnswer.Deny : await handler(incoming);
                allow = answer is ApprovalAnswer.AllowOnce or ApprovalAnswer.AllowAlways;
                if (answer is ApprovalAnswer.AllowAlways or ApprovalAnswer.DenyAlways)
                {
                    ApprovalPolicy.Remember(_settings, incoming.MacAddress, allow);
                    SettingsStore.Save(_settings);
                    try
                    {
                        transmitter.AuthorizationStatus = allow
                            ? MiracastTransmitterAuthorizationStatus.Allowed
                            : MiracastTransmitterAuthorizationStatus.Blocked;
                    }
                    catch (Exception ex) { Log.Debug(Area, $"Could not persist transmitter authorization: {ex.Message}"); }
                }
            }

            if (!allow)
            {
                Log.Info(Area, $"Rejected \"{incoming.PhoneName}\"");
                args.Connection.Disconnect(MiracastReceiverDisconnectReason.ConnectionNotAccepted, "Not allowed on this PC");
                PublishFromReceiverStatus();
            }
        }
        catch (Exception ex)
        {
            Log.Error(Area, "Handling the incoming connection failed", ex);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void OnMediaSourceCreated(MiracastReceiverSession sender, MiracastReceiverMediaSourceCreatedEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            // Ask the phone to send its cursor as a separate image (lower latency cursor) when it supports it.
            try
            {
                args.CursorImageChannelSettings.IsEnabled = true;
                args.CursorImageChannelSettings.MaxImageSize = new Windows.Graphics.SizeInt32 { Width = 128, Height = 128 };
            }
            catch (Exception ex) { Log.Debug(Area, $"Cursor channel not available: {ex.Message}"); }

            var session = new WirelessSession(args.Connection, args.MediaSource);
            _active?.Dispose();
            _active = session;
            Log.Info(Area, $"DeX stream from \"{session.PhoneName}\" is ready");
            Publish(Status with { State = ReceiverState.Connected });

            var handler = SessionReadyHandler;
            if (handler is not null) await handler(session);
        }
        catch (Exception ex)
        {
            Log.Error(Area, "Setting up the DeX stream failed", ex);
            try { args.Connection.Disconnect(MiracastReceiverDisconnectReason.AppSpecificError, "Receiver error"); } catch { }
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void OnDisconnected(MiracastReceiverSession sender, MiracastReceiverDisconnectedEventArgs args)
    {
        var ended = _active;
        if (ended is not null && args.Connection is not null && !ended.Connection.Equals(args.Connection))
        {
            // A connection that never produced media (e.g. rejected) went away.
            PublishFromReceiverStatus();
            return;
        }
        _active = null;
        Log.Info(Area, $"DeX session ended ({ended?.PhoneName ?? "phone"})");
        SessionEnded?.Invoke(ended, "The phone disconnected");
        ended?.Dispose();
        PublishFromReceiverStatus();
    }

    private void OnReceiverStatusChanged(MiracastReceiver sender, object args)
    {
        if (!_stopping) PublishFromReceiverStatus();
    }

    private void PublishFromReceiverStatus()
    {
        var receiver = _receiver;
        if (receiver is null) return;
        try
        {
            var status = receiver.GetStatus();
            bool notOptimized = status.WiFiStatus == MiracastReceiverWiFiStatus.MiracastSupportNotOptimized;
            if (status.WiFiStatus == MiracastReceiverWiFiStatus.MiracastNotSupported)
            {
                PublishProblem("This PC's Wi-Fi adapter or driver doesn't support Miracast (Wi-Fi Direct). " +
                               "Use wired DeX with an HDMI capture card, or add a Wi-Fi adapter with Wi-Fi Direct support.",
                               ReceiverFix.None);
                return;
            }

            var info = status.ListeningStatus switch
            {
                MiracastReceiverListeningStatus.Listening => new ReceiverStatusInfo(ReceiverState.Listening, _receiverName),
                MiracastReceiverListeningStatus.ConnectionPending => new ReceiverStatusInfo(ReceiverState.Connecting, _receiverName),
                MiracastReceiverListeningStatus.Connected => new ReceiverStatusInfo(ReceiverState.Connected, _receiverName),
                MiracastReceiverListeningStatus.DisabledByPolicy => new ReceiverStatusInfo(ReceiverState.Unavailable, _receiverName,
                    "Projecting to this PC is disabled by your organization's policy.", ReceiverFix.OpenProjectionSettings),
                MiracastReceiverListeningStatus.TemporarilyDisabled => new ReceiverStatusInfo(ReceiverState.Unavailable, _receiverName,
                    "Paused because this PC is projecting to another screen, or Wi-Fi is off.", ReceiverFix.OpenWifiSettings),
                _ => new ReceiverStatusInfo(ReceiverState.Unavailable, _receiverName,
                    "Not listening. Make sure Wi-Fi is on (it doesn't need to be connected to a network).", ReceiverFix.OpenWifiSettings),
            };
            Publish(info with { WifiNotOptimized = notOptimized });
        }
        catch (Exception ex)
        {
            Log.Warn(Area, $"GetStatus failed: {ex.Message}");
        }
    }

    private void PublishProblemFor(MiracastReceiverSessionStartStatus status)
    {
        switch (status)
        {
            case MiracastReceiverSessionStartStatus.MiracastNotSupported:
                PublishProblem("Miracast receiving isn't available. Install the \"Wireless Display\" optional feature " +
                               "and make sure the Wi-Fi adapter supports Wi-Fi Direct.", ReceiverFix.InstallWirelessDisplay);
                break;
            case MiracastReceiverSessionStartStatus.AccessDenied:
                PublishProblem("Windows refused access to the Miracast receiver. Close the Windows \"Wireless Display\" (Connect) app " +
                               "and check Settings → System → Projecting to this PC.", ReceiverFix.OpenProjectionSettings);
                break;
            default:
                PublishProblem("The Miracast receiver failed to start. Toggle Wi-Fi off and on, then press Restart.", ReceiverFix.OpenWifiSettings);
                break;
        }
    }

    private void PublishProblem(string problem, ReceiverFix fix) =>
        Publish(new ReceiverStatusInfo(ReceiverState.Unavailable, _receiverName, problem, fix));

    private void Publish(ReceiverStatusInfo info)
    {
        Status = info;
        try { StatusChanged?.Invoke(info); }
        catch (Exception ex) { Log.Error(Area, "Status listener failed", ex); }
    }

    public void Dispose()
    {
        _stopping = true;
        StopCoreAsync().GetAwaiter().GetResult();
        _lifecycle.Dispose();
    }
}
