namespace Dexium.Core.Hid;

/// <summary>
/// Tracks pressed keys and produces boot-protocol style 8-byte keyboard reports
/// (modifiers, reserved, 6 key slots). Not thread-safe: callers serialize access.
/// </summary>
public sealed class KeyboardState
{
    private const byte ErrorRollOver = 0x01;
    private readonly List<byte> _pressed = new(capacity: 16);
    private byte _modifiers;

    /// <summary>Current LED state reported by the phone (Num/Caps/Scroll lock...).</summary>
    public KeyboardLeds Leds { get; set; }

    public byte Modifiers => _modifiers;
    public IReadOnlyList<byte> PressedKeys => _pressed;
    public bool AnyPressed => _modifiers != 0 || _pressed.Count > 0;

    /// <summary>Applies a key transition. Returns true if the report changed.</summary>
    public bool Apply(ushort usage, bool down)
    {
        if (usage is >= 0xE0 and <= 0xE7)
        {
            byte bit = (byte)(1 << (usage - 0xE0));
            byte before = _modifiers;
            _modifiers = down ? (byte)(_modifiers | bit) : (byte)(_modifiers & ~bit);
            return before != _modifiers;
        }

        if (usage == 0 || usage > 0xFF) return false;
        byte code = (byte)usage;
        int idx = _pressed.IndexOf(code);
        if (down)
        {
            if (idx >= 0) return false; // auto-repeat: the phone generates repeats itself
            _pressed.Add(code);
            return true;
        }
        if (idx < 0) return false;
        _pressed.RemoveAt(idx);
        return true;
    }

    /// <summary>Releases everything (e.g. on focus loss) so no key stays stuck on the phone.</summary>
    public bool ReleaseAll()
    {
        bool changed = AnyPressed;
        _pressed.Clear();
        _modifiers = 0;
        return changed;
    }

    /// <summary>Builds the 8-byte input report payload (report ID not included).</summary>
    public byte[] BuildReport()
    {
        var report = new byte[HidReportMap.KeyboardInputLength];
        report[0] = _modifiers;
        if (_pressed.Count > 6)
        {
            // Phantom state: more than 6 non-modifier keys held.
            for (int i = 2; i < 8; i++) report[i] = ErrorRollOver;
            return report;
        }
        for (int i = 0; i < _pressed.Count; i++) report[2 + i] = _pressed[i];
        return report;
    }
}

[Flags]
public enum KeyboardLeds : byte
{
    None = 0,
    NumLock = 1 << 0,
    CapsLock = 1 << 1,
    ScrollLock = 1 << 2,
    Compose = 1 << 3,
    Kana = 1 << 4,
}

[Flags]
public enum MouseButtons : byte
{
    None = 0,
    Left = 1 << 0,
    Right = 1 << 1,
    Middle = 1 << 2,
    Back = 1 << 3,
    Forward = 1 << 4,
}

/// <summary>
/// Accumulates relative mouse motion, wheel and button changes between reports.
/// PC mice can report at 1000 Hz while a BLE link delivers a notification every
/// 7.5–15 ms, so motion is coalesced: nothing is lost, it is just batched into the
/// next report. Button changes are never merged away — each transition yields its
/// own report so fast clicks are preserved. Thread-safe.
/// </summary>
public sealed class MouseAccumulator
{
    private const int WheelDeltaPerDetent = 120; // Windows WHEEL_DELTA
    private readonly object _gate = new();
    private readonly Queue<MouseButtons> _buttonTransitions = new();
    private MouseButtons _buttons;
    private MouseButtons _reportedButtons;
    private long _dx, _dy;
    private int _wheelRemainder, _panRemainder;
    private int _wheelDetents, _panDetents;

    /// <summary>Multiplier applied to raw mouse deltas before reporting.</summary>
    public double Sensitivity { get; set; } = 1.0;
    private double _fracX, _fracY;

    public void AddMotion(int dx, int dy)
    {
        lock (_gate)
        {
            double fx = dx * Sensitivity + _fracX;
            double fy = dy * Sensitivity + _fracY;
            long ix = (long)Math.Truncate(fx);
            long iy = (long)Math.Truncate(fy);
            _fracX = fx - ix;
            _fracY = fy - iy;
            _dx += ix;
            _dy += iy;
        }
    }

    /// <summary>Adds wheel movement in Windows units (120 per notch, positive = away from user / right).</summary>
    public void AddWheel(int delta, bool horizontal)
    {
        lock (_gate)
        {
            if (horizontal)
            {
                _panRemainder += delta;
                _panDetents += _panRemainder / WheelDeltaPerDetent;
                _panRemainder %= WheelDeltaPerDetent;
            }
            else
            {
                _wheelRemainder += delta;
                _wheelDetents += _wheelRemainder / WheelDeltaPerDetent;
                _wheelRemainder %= WheelDeltaPerDetent;
            }
        }
    }

    public void SetButtons(MouseButtons buttons)
    {
        lock (_gate)
        {
            if (buttons == _buttons) return;
            _buttons = buttons;
            _buttonTransitions.Enqueue(buttons);
        }
    }

    public MouseButtons Buttons
    {
        get { lock (_gate) return _buttons; }
    }

    /// <summary>Clears all motion and releases buttons (queues a release report if needed).</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _dx = _dy = 0;
            _fracX = _fracY = 0;
            _wheelRemainder = _panRemainder = 0;
            _wheelDetents = _panDetents = 0;
            _buttonTransitions.Clear();
            _buttons = MouseButtons.None;
            if (_reportedButtons != MouseButtons.None) _buttonTransitions.Enqueue(MouseButtons.None);
        }
    }

    public bool HasPendingReport
    {
        get
        {
            lock (_gate)
                return _buttonTransitions.Count > 0 || _dx != 0 || _dy != 0 || _wheelDetents != 0 || _panDetents != 0;
        }
    }

    /// <summary>
    /// Takes the next 7-byte mouse report, or null if nothing is pending.
    /// Motion larger than the 16-bit range is split across several reports.
    /// </summary>
    public byte[]? TakeReport()
    {
        lock (_gate)
        {
            MouseButtons buttons = _reportedButtons;
            bool buttonChange = false;
            if (_buttonTransitions.Count > 0)
            {
                buttons = _buttonTransitions.Dequeue();
                buttonChange = buttons != _reportedButtons;
            }

            if (!buttonChange && _dx == 0 && _dy == 0 && _wheelDetents == 0 && _panDetents == 0)
                return null;

            short x = (short)Math.Clamp(_dx, -32767, 32767);
            short y = (short)Math.Clamp(_dy, -32767, 32767);
            sbyte wheel = (sbyte)Math.Clamp(_wheelDetents, -127, 127);
            sbyte pan = (sbyte)Math.Clamp(_panDetents, -127, 127);
            _dx -= x;
            _dy -= y;
            _wheelDetents -= wheel;
            _panDetents -= pan;
            _reportedButtons = buttons;

            return
            [
                (byte)buttons,
                (byte)(x & 0xFF), (byte)((x >> 8) & 0xFF),
                (byte)(y & 0xFF), (byte)((y >> 8) & 0xFF),
                (byte)wheel,
                (byte)pan,
            ];
        }
    }
}

/// <summary>Tracks the currently held consumer-control usage (media keys).</summary>
public sealed class ConsumerState
{
    private ushort _usage;

    public bool Apply(ushort usage, bool down)
    {
        if (down)
        {
            if (_usage == usage) return false;
            _usage = usage;
            return true;
        }
        if (_usage != usage) return false;
        _usage = 0;
        return true;
    }

    public bool ReleaseAll()
    {
        bool changed = _usage != 0;
        _usage = 0;
        return changed;
    }

    public byte[] BuildReport() => [(byte)(_usage & 0xFF), (byte)(_usage >> 8)];
}
