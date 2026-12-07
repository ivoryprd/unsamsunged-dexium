using System.Collections.Concurrent;
using Dexium.Core.Hid;
using Dexium.Diagnostics;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Foundation.Metadata;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;

namespace Dexium.Input;

public enum BleInputState
{
    Off,
    Starting,
    /// <summary>No Bluetooth adapter, or it is turned off.</summary>
    NoAdapter,
    /// <summary>The adapter can't act as a BLE peripheral.</summary>
    NotSupported,
    /// <summary>Visible to the phone, waiting for it to pair/connect.</summary>
    Advertising,
    /// <summary>The phone is connected and listening for keyboard/mouse reports.</summary>
    Connected,
    Error,
}

public sealed record BleInputStatus(BleInputState State, string? PhoneName = null, string? Detail = null);

/// <summary>
/// Makes this PC look like a Bluetooth LE keyboard + mouse (HID over GATT, "HOGP") to the phone.
/// DeX supports Bluetooth keyboards and mice natively, so input works with nothing installed on
/// the phone, with a real DeX cursor, every shortcut (Meta+D, Alt+Tab inside DeX…), and the
/// phone's own keyboard layout. This is used instead of Miracast's input back-channel because
/// the Windows Miracast receiver only exposes a keyboard, not a mouse.
/// </summary>
public sealed partial class BleHidPeripheral : IHidReportSink, IDisposable
{
    private const string Area = "BT input";
    private static readonly Guid HidServiceUuid = BluetoothUuidHelper.FromShortId(0x1812);
    private static readonly Guid DeviceInfoServiceUuid = BluetoothUuidHelper.FromShortId(0x180A);
    private static readonly Guid BatteryServiceUuid = BluetoothUuidHelper.FromShortId(0x180F);
    private static readonly Guid HidInformationUuid = BluetoothUuidHelper.FromShortId(0x2A4A);
    private static readonly Guid ReportMapUuid = BluetoothUuidHelper.FromShortId(0x2A4B);
    private static readonly Guid HidControlPointUuid = BluetoothUuidHelper.FromShortId(0x2A4C);
    private static readonly Guid ReportUuid = BluetoothUuidHelper.FromShortId(0x2A4D);
    private static readonly Guid ProtocolModeUuid = BluetoothUuidHelper.FromShortId(0x2A4E);
    private static readonly Guid ReportReferenceUuid = BluetoothUuidHelper.FromShortId(0x2908);
    private static readonly Guid PnpIdUuid = BluetoothUuidHelper.FromShortId(0x2A50);
    private static readonly Guid ManufacturerNameUuid = BluetoothUuidHelper.FromShortId(0x2A29);
    private static readonly Guid ModelNumberUuid = BluetoothUuidHelper.FromShortId(0x2A24);
    private static readonly Guid BatteryLevelUuid = BluetoothUuidHelper.FromShortId(0x2A19);

    private readonly ConcurrentQueue<(byte ReportId, byte[] Payload)> _ordered = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly List<GattServiceProvider> _providers = new();
    private GattServiceProvider? _hidProvider;
    private GattLocalCharacteristic? _keyboardInput, _mouseInput, _consumerInput;
    private CancellationTokenSource? _pumpCts;
    private Task? _pump;
    private byte _protocolMode = 1; // 1 = Report protocol
    private int _notifyFailures;
    private IDisposable? _connectionParametersRequest;

    public BleHidPeripheral()
    {
        Router = new HidInputRouter(this);
    }

    /// <summary>Feeds keyboard/mouse events in; turns them into HID reports.</summary>
    public HidInputRouter Router { get; }

    public BleInputStatus Status { get; private set; } = new(BleInputState.Off);

    public bool IsConnected => Status.State == BleInputState.Connected;

    public event Action<BleInputStatus>? StatusChanged;

    public async Task StartAsync()
    {
        if (_hidProvider is not null) return;
        Publish(new BleInputStatus(BleInputState.Starting));
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null || !adapter.IsLowEnergySupported)
            {
                Publish(new BleInputStatus(BleInputState.NoAdapter, Detail: "No Bluetooth LE adapter found."));
                return;
            }
            var radio = await adapter.GetRadioAsync();
            if (radio is not null && radio.State != Windows.Devices.Radios.RadioState.On)
            {
                Publish(new BleInputStatus(BleInputState.NoAdapter, Detail: "Bluetooth is turned off."));
                return;
            }
            if (!adapter.IsPeripheralRoleSupported)
            {
                Publish(new BleInputStatus(BleInputState.NotSupported,
                    Detail: "This PC's Bluetooth adapter can't act as a keyboard/mouse (no LE peripheral role)."));
                return;
            }

            await CreateHidServiceAsync();
            await TryCreateDeviceInformationServiceAsync();
            await TryCreateBatteryServiceAsync();

            _pumpCts = new CancellationTokenSource();
            _pump = Task.Run(() => PumpAsync(_pumpCts.Token));

            _hidProvider!.AdvertisementStatusChanged += OnAdvertisementStatusChanged;
            _hidProvider.StartAdvertising(new GattServiceProviderAdvertisingParameters
            {
                IsConnectable = true,
                IsDiscoverable = true,
            });
            foreach (var provider in _providers)
            {
                if (ReferenceEquals(provider, _hidProvider)) continue;
                try
                {
                    provider.StartAdvertising(new GattServiceProviderAdvertisingParameters { IsConnectable = true, IsDiscoverable = false });
                }
                catch (Exception ex) { Log.Debug(Area, $"Secondary service not published: {ex.Message}"); }
            }

            Log.Info(Area, "Bluetooth keyboard/mouse service published");
            Publish(new BleInputStatus(BleInputState.Advertising));
        }
        catch (Exception ex)
        {
            Log.Error(Area, "Starting Bluetooth keyboard/mouse failed", ex);
            Publish(new BleInputStatus(BleInputState.Error, Detail: ex.Message));
            Stop();
        }
    }

    public void Stop()
    {
        try { Router.Release(); } catch { }
        _pumpCts?.Cancel();
        _pumpCts = null;
        _pump = null;
        foreach (var provider in _providers)
        {
            try { provider.StopAdvertising(); } catch { }
        }
        if (_hidProvider is not null) _hidProvider.AdvertisementStatusChanged -= OnAdvertisementStatusChanged;
        _providers.Clear();
        _hidProvider = null;
        _keyboardInput = _mouseInput = _consumerInput = null;
        while (_ordered.TryDequeue(out _)) { }
        if (Status.State is BleInputState.Advertising or BleInputState.Connected or BleInputState.Starting)
            Publish(new BleInputStatus(BleInputState.Off));
    }

    // ---------------- IHidReportSink ----------------

    void IHidReportSink.EnqueueReport(byte reportId, byte[] payload)
    {
        _ordered.Enqueue((reportId, payload));
        Wake();
    }

    void IHidReportSink.MouseDataAvailable() => Wake();

    private void Wake()
    {
        if (_signal.CurrentCount != 0) return;
        try { _signal.Release(); } catch (SemaphoreFullException) { }
    }

    /// <summary>
    /// Sends reports in order. Mouse motion is pulled from the accumulator only when the radio is
    /// free, so motion that arrives while a notification is in flight is merged into the next one —
    /// the link never builds a backlog, which keeps pointer latency at one connection interval.
    /// </summary>
    private async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _signal.WaitAsync(ct).ConfigureAwait(false);
                bool progress;
                do
                {
                    progress = false;
                    while (_ordered.TryDequeue(out var item))
                    {
                        await NotifyAsync(item.ReportId, item.Payload).ConfigureAwait(false);
                        progress = true;
                    }
                    if (Router.Mouse.TakeReport() is { } mouse)
                    {
                        await NotifyAsync(HidReportMap.MouseReportId, mouse).ConfigureAwait(false);
                        progress = true;
                    }
                } while (progress && !ct.IsCancellationRequested);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error(Area, "Report pump stopped", ex);
        }
    }

    private async Task NotifyAsync(byte reportId, byte[] payload)
    {
        var characteristic = reportId switch
        {
            HidReportMap.KeyboardReportId => _keyboardInput,
            HidReportMap.MouseReportId => _mouseInput,
            HidReportMap.ConsumerReportId => _consumerInput,
            _ => null,
        };
        if (characteristic is null || characteristic.SubscribedClients.Count == 0) return;

        try
        {
            var results = await characteristic.NotifyValueAsync(CryptographicBuffer.CreateFromByteArray(payload));
            foreach (var r in results)
            {
                if (r.Status != GattCommunicationStatus.Success && Interlocked.Increment(ref _notifyFailures) % 50 == 1)
                    Log.Warn(Area, $"Notification failed: {r.Status} (protocol error {r.ProtocolError})");
            }
        }
        catch (Exception ex)
        {
            if (Interlocked.Increment(ref _notifyFailures) % 50 == 1)
                Log.Warn(Area, $"Notification failed: {ex.Message}");
        }
    }

    // ---------------- GATT database ----------------

    private async Task CreateHidServiceAsync()
    {
        var result = await GattServiceProvider.CreateAsync(HidServiceUuid);
        if (result.Error != BluetoothError.Success)
            throw new InvalidOperationException($"Creating the HID service failed: {result.Error}");
        _hidProvider = result.ServiceProvider;
        _providers.Add(_hidProvider);
        var service = _hidProvider.Service;

        await AddStaticAsync(service, HidInformationUuid, HidReportMap.GetHidInformation());
        await AddStaticAsync(service, ReportMapUuid, HidReportMap.GetDescriptor());

        var protocolMode = await AddCharacteristicAsync(service, ProtocolModeUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.WriteWithoutResponse,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
            WriteProtectionLevel = GattProtectionLevel.EncryptionRequired,
        });
        protocolMode.ReadRequested += (_, args) => RespondToRead(args, () => [_protocolMode]);
        protocolMode.WriteRequested += (_, args) => HandleWrite(args, value =>
        {
            if (value.Length > 0) _protocolMode = value[0];
            Log.Info(Area, $"Phone set protocol mode {(_protocolMode == 0 ? "boot" : "report")}");
        });

        var controlPoint = await AddCharacteristicAsync(service, HidControlPointUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.WriteWithoutResponse,
            WriteProtectionLevel = GattProtectionLevel.EncryptionRequired,
        });
        controlPoint.WriteRequested += (_, args) => HandleWrite(args, value =>
            Log.Debug(Area, value.Length > 0 && value[0] == 0 ? "Phone suspended HID" : "Phone resumed HID"));

        _keyboardInput = await AddInputReportAsync(service, HidReportMap.KeyboardReportId, () => Router.CurrentKeyboardReport());
        _mouseInput = await AddInputReportAsync(service, HidReportMap.MouseReportId, () => new byte[HidReportMap.MouseInputLength]);
        _consumerInput = await AddInputReportAsync(service, HidReportMap.ConsumerReportId, () => Router.CurrentConsumerReport());

        // Keyboard LED output report: the phone writes Caps/Num lock state here.
        var ledReport = await AddCharacteristicAsync(service, ReportUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Write |
                                       GattCharacteristicProperties.WriteWithoutResponse,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
            WriteProtectionLevel = GattProtectionLevel.EncryptionRequired,
        });
        await AddReportReferenceAsync(ledReport, HidReportMap.KeyboardReportId, HidReportType.Output);
        ledReport.ReadRequested += (_, args) => RespondToRead(args, () => [(byte)Router.Leds]);
        ledReport.WriteRequested += (_, args) => HandleWrite(args, value => Router.OnLedReport(value));
    }

    private async Task<GattLocalCharacteristic> AddInputReportAsync(GattLocalService service, byte reportId, Func<byte[]> current)
    {
        var characteristic = await AddCharacteristicAsync(service, ReportUuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
            // Also guards the client configuration descriptor, which triggers bonding on first subscribe.
            WriteProtectionLevel = GattProtectionLevel.EncryptionRequired,
        });
        await AddReportReferenceAsync(characteristic, reportId, HidReportType.Input);
        characteristic.ReadRequested += (_, args) => RespondToRead(args, current);
        characteristic.SubscribedClientsChanged += OnSubscribedClientsChanged;
        return characteristic;
    }

    private static async Task AddReportReferenceAsync(GattLocalCharacteristic characteristic, byte reportId, HidReportType type)
    {
        var result = await characteristic.CreateDescriptorAsync(ReportReferenceUuid, new GattLocalDescriptorParameters
        {
            StaticValue = CryptographicBuffer.CreateFromByteArray(HidReportMap.GetReportReference(reportId, type)),
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
        });
        if (result.Error != BluetoothError.Success)
            throw new InvalidOperationException($"Creating report reference {reportId}/{type} failed: {result.Error}");
    }

    private static async Task AddStaticAsync(GattLocalService service, Guid uuid, byte[] value,
        GattProtectionLevel protection = GattProtectionLevel.EncryptionRequired)
    {
        await AddCharacteristicAsync(service, uuid, new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read,
            ReadProtectionLevel = protection,
            StaticValue = CryptographicBuffer.CreateFromByteArray(value),
        });
    }

    private static async Task<GattLocalCharacteristic> AddCharacteristicAsync(GattLocalService service, Guid uuid, GattLocalCharacteristicParameters parameters)
    {
        var result = await service.CreateCharacteristicAsync(uuid, parameters);
        if (result.Error != BluetoothError.Success)
            throw new InvalidOperationException($"Creating characteristic {uuid} failed: {result.Error}");
        return result.Characteristic;
    }

    private async Task TryCreateDeviceInformationServiceAsync()
    {
        try
        {
            var result = await GattServiceProvider.CreateAsync(DeviceInfoServiceUuid);
            if (result.Error != BluetoothError.Success) { Log.Debug(Area, $"Device Information service unavailable: {result.Error}"); return; }
            var service = result.ServiceProvider.Service;
            await AddStaticAsync(service, PnpIdUuid, HidReportMap.GetPnpId(), GattProtectionLevel.Plain);
            await AddStaticAsync(service, ManufacturerNameUuid, System.Text.Encoding.UTF8.GetBytes("Dexium"), GattProtectionLevel.Plain);
            await AddStaticAsync(service, ModelNumberUuid, System.Text.Encoding.UTF8.GetBytes("PC keyboard & mouse"), GattProtectionLevel.Plain);
            _providers.Add(result.ServiceProvider);
        }
        catch (Exception ex) { Log.Debug(Area, $"Device Information service skipped: {ex.Message}"); }
    }

    private async Task TryCreateBatteryServiceAsync()
    {
        try
        {
            var result = await GattServiceProvider.CreateAsync(BatteryServiceUuid);
            if (result.Error != BluetoothError.Success) { Log.Debug(Area, $"Battery service unavailable: {result.Error}"); return; }
            await AddCharacteristicAsync(result.ServiceProvider.Service, BatteryLevelUuid, new GattLocalCharacteristicParameters
            {
                CharacteristicProperties = GattCharacteristicProperties.Read,
                ReadProtectionLevel = GattProtectionLevel.Plain,
                StaticValue = CryptographicBuffer.CreateFromByteArray([100]),
            });
            _providers.Add(result.ServiceProvider);
        }
        catch (Exception ex) { Log.Debug(Area, $"Battery service skipped: {ex.Message}"); }
    }

    // ---------------- Requests & connection tracking ----------------

    private static async void RespondToRead(GattReadRequestedEventArgs args, Func<byte[]> value)
    {
        var deferral = args.GetDeferral();
        try
        {
            var request = await args.GetRequestAsync();
            if (request is null) return; // access denied: Windows answers with an error itself
            var bytes = value();
            if (request.Offset > bytes.Length) { request.RespondWithProtocolError(GattProtocolError.InvalidOffset); return; }
            request.RespondWithValue(CryptographicBuffer.CreateFromByteArray(bytes[(int)request.Offset..]));
        }
        catch (Exception ex) { Log.Debug(Area, $"Read request failed: {ex.Message}"); }
        finally { deferral.Complete(); }
    }

    private static async void HandleWrite(GattWriteRequestedEventArgs args, Action<byte[]> apply)
    {
        var deferral = args.GetDeferral();
        try
        {
            var request = await args.GetRequestAsync();
            if (request is null) return;
            CryptographicBuffer.CopyToByteArray(request.Value, out byte[]? bytes);
            apply(bytes ?? []);
            if (request.Option == GattWriteOption.WriteWithResponse) request.Respond();
        }
        catch (Exception ex) { Log.Debug(Area, $"Write request failed: {ex.Message}"); }
        finally { deferral.Complete(); }
    }

    private async void OnSubscribedClientsChanged(GattLocalCharacteristic sender, object args)
    {
        try
        {
            var clients = new[] { _keyboardInput, _mouseInput, _consumerInput }
                .Where(c => c is not null)
                .SelectMany(c => c!.SubscribedClients)
                .ToList();
            if (clients.Count == 0)
            {
                if (Status.State == BleInputState.Connected)
                {
                    Log.Info(Area, "Phone disconnected from Bluetooth keyboard/mouse");
                    Router.Release();
                    _connectionParametersRequest?.Dispose();
                    _connectionParametersRequest = null;
                    Publish(new BleInputStatus(_hidProvider is null ? BleInputState.Off : BleInputState.Advertising));
                }
                return;
            }

            if (Status.State == BleInputState.Connected) return;
            string? name = null;
            try
            {
                var device = await BluetoothLEDevice.FromIdAsync(clients[0].Session.DeviceId.Id);
                name = device?.Name;
                if (device is not null) RequestLowLatencyConnection(device);
            }
            catch (Exception ex) { Log.Debug(Area, $"Could not resolve phone name: {ex.Message}"); }
            Log.Info(Area, $"Phone connected as Bluetooth keyboard/mouse host: {name ?? "unknown"}");
            Publish(new BleInputStatus(BleInputState.Connected, name));
        }
        catch (Exception ex)
        {
            Log.Error(Area, "Tracking subscribers failed", ex);
        }
    }

    /// <summary>
    /// Asks for the shortest connection interval (Windows 11 22H2+), cutting pointer latency.
    /// The preference lasts as long as the request object is alive, so it is kept until disconnect.
    /// </summary>
    private void RequestLowLatencyConnection(BluetoothLEDevice device)
    {
        try
        {
            if (!ApiInformation.IsMethodPresent("Windows.Devices.Bluetooth.BluetoothLEDevice", "RequestPreferredConnectionParameters"))
                return;
            var request = device.RequestPreferredConnectionParameters(BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
            Log.Info(Area, $"Requested fast connection interval: {request.Status}");
            _connectionParametersRequest?.Dispose();
            _connectionParametersRequest = request;
        }
        catch (Exception ex) { Log.Debug(Area, $"Connection parameter request not supported: {ex.Message}"); }
    }

    private void OnAdvertisementStatusChanged(GattServiceProvider sender, GattServiceProviderAdvertisementStatusChangedEventArgs args)
    {
        Log.Debug(Area, $"Advertisement {args.Status} ({args.Error})");
        if (args.Status == GattServiceProviderAdvertisementStatus.Aborted)
            Publish(new BleInputStatus(BleInputState.Error, Detail: $"Bluetooth advertising stopped: {args.Error}"));
    }

    private void Publish(BleInputStatus status)
    {
        Status = status;
        try { StatusChanged?.Invoke(status); }
        catch (Exception ex) { Log.Error(Area, "Status listener failed", ex); }
    }

    public void Dispose()
    {
        Stop();
        _signal.Dispose();
    }
}
