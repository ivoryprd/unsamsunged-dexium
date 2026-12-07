namespace Dexium.Core.Hid;

/// <summary>Receives HID reports ready to be delivered to the phone.</summary>
public interface IHidReportSink
{
    /// <summary>Queues an input report for the given report ID. Must preserve order per report ID.</summary>
    void EnqueueReport(byte reportId, byte[] payload);

    /// <summary>Signals that the mouse accumulator has pending data to be pulled.</summary>
    void MouseDataAvailable();
}

/// <summary>
/// Turns PC keyboard/mouse events into HID reports for the phone, and implements
/// "input capture" semantics like a VM window: while captured every key and mouse
/// movement goes to DeX; pressing Left Ctrl + Left Alt together releases capture.
/// Platform code feeds raw events in; this class holds all the logic so it can be tested.
/// </summary>
public sealed class HidInputRouter
{
    private readonly object _gate = new();
    private readonly KeyboardState _keyboard = new();
    private readonly ConsumerState _consumer = new();
    private readonly IHidReportSink _sink;

    private const byte ReleaseChordModifiers = 0x01 | 0x04; // Left Ctrl | Left Alt
    private const long AltGrWindowMs = 15;
    private bool _lastKeyWasLeftCtrlDown;
    private long _lastKeyTimeMs;
    private bool _suppressedFakeCtrl;

    public HidInputRouter(IHidReportSink sink) => _sink = sink;

    private void RecordKey(HidKey key, bool down, long timestampMs)
    {
        _lastKeyWasLeftCtrlDown = down && key.Usage == 0xE0;
        _lastKeyTimeMs = timestampMs;
    }

    public MouseAccumulator Mouse { get; } = new();
    public MetaKeySource MetaKey { get; set; } = MetaKeySource.WindowsKey;
    public bool IsCaptured { get; private set; }
    public KeyboardLeds Leds => _keyboard.Leds;

    /// <summary>Raised when capture is released by the Ctrl+Alt chord.</summary>
    public event EventHandler? ReleaseRequested;

    public void Capture()
    {
        lock (_gate) IsCaptured = true;
    }

    /// <summary>Stops forwarding input and releases every held key/button on the phone.</summary>
    public void Release()
    {
        lock (_gate)
        {
            IsCaptured = false;
            _suppressedFakeCtrl = false;
            _lastKeyWasLeftCtrlDown = false;
            if (_keyboard.ReleaseAll()) _sink.EnqueueReport(HidReportMap.KeyboardReportId, _keyboard.BuildReport());
            if (_consumer.ReleaseAll()) _sink.EnqueueReport(HidReportMap.ConsumerReportId, _consumer.BuildReport());
        }
        Mouse.Reset();
        _sink.MouseDataAvailable();
    }

    /// <summary>Handles a key transition. Returns true if the event was consumed (forwarded to the phone).</summary>
    /// <param name="scanCode">Set-1 scan code.</param>
    /// <param name="isExtended">E0-prefixed key.</param>
    /// <param name="virtualKey">Windows virtual-key code.</param>
    /// <param name="down">Key pressed (true) or released (false).</param>
    /// <param name="timestampMs">Monotonic event time in milliseconds, used to detect AltGr's synthetic Ctrl.</param>
    public bool OnKey(uint scanCode, bool isExtended, int virtualKey, bool down, long timestampMs = 0)
    {
        bool releaseChord = false;
        lock (_gate)
        {
            if (!IsCaptured) return false;

            var key = KeyMapper.Map(scanCode, isExtended, virtualKey, MetaKey);
            if (key.IsNone) return true; // swallow unknown keys while captured

            // On layouts with AltGr, Windows injects a fake Left Ctrl press right before Right Alt.
            // Android handles AltGr itself, so retract that synthetic Ctrl.
            if (key.Kind == HidKeyKind.Keyboard)
            {
                if (down && key.Usage == 0xE6 && _lastKeyWasLeftCtrlDown && timestampMs - _lastKeyTimeMs <= AltGrWindowMs)
                {
                    _suppressedFakeCtrl = true;
                    _keyboard.Apply(0xE0, down: false);
                }
                else if (!down && key.Usage == 0xE0 && _suppressedFakeCtrl)
                {
                    _suppressedFakeCtrl = false;
                    RecordKey(key, down, timestampMs);
                    return true;
                }
                RecordKey(key, down, timestampMs);
            }

            if (key.Kind == HidKeyKind.Consumer)
            {
                if (_consumer.Apply(key.Usage, down))
                    _sink.EnqueueReport(HidReportMap.ConsumerReportId, _consumer.BuildReport());
                return true;
            }

            if (_keyboard.Apply(key.Usage, down))
                _sink.EnqueueReport(HidReportMap.KeyboardReportId, _keyboard.BuildReport());

            // Left Ctrl + Left Alt (nothing else held) releases capture, VM-style.
            // Left-side only, so AltGr (Left Ctrl + Right Alt) keeps working for typing.
            if (down && _keyboard.Modifiers == ReleaseChordModifiers && _keyboard.PressedKeys.Count == 0)
                releaseChord = true;
        }

        if (releaseChord)
        {
            Release();
            ReleaseRequested?.Invoke(this, EventArgs.Empty);
        }
        return true;
    }

    public void OnMouseMove(int dx, int dy)
    {
        if (!IsCaptured || (dx == 0 && dy == 0)) return;
        Mouse.AddMotion(dx, dy);
        _sink.MouseDataAvailable();
    }

    public void OnMouseButtons(MouseButtons buttons)
    {
        if (!IsCaptured) return;
        Mouse.SetButtons(buttons);
        _sink.MouseDataAvailable();
    }

    public void OnMouseWheel(int delta, bool horizontal)
    {
        if (!IsCaptured || delta == 0) return;
        Mouse.AddWheel(delta, horizontal);
        _sink.MouseDataAvailable();
    }

    /// <summary>Applies an LED output report written by the phone (Caps/Num lock state).</summary>
    public void OnLedReport(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 1) return;
        lock (_gate) _keyboard.Leds = (KeyboardLeds)(payload[0] & 0x1F);
    }

    /// <summary>Current keyboard report (for GATT read requests).</summary>
    public byte[] CurrentKeyboardReport()
    {
        lock (_gate) return _keyboard.BuildReport();
    }

    public byte[] CurrentConsumerReport()
    {
        lock (_gate) return _consumer.BuildReport();
    }
}
