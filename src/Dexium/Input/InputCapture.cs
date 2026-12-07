using Dexium.Core.Hid;
using Dexium.Diagnostics;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.UI.Core;

namespace Dexium.Input;

/// <summary>
/// Captures the PC's keyboard and mouse for DeX, like a virtual-machine window: click into the
/// DeX picture to start, press Left Ctrl + Left Alt to give the mouse back to Windows.
/// While captured, the Windows cursor is hidden and raw mouse deltas drive the DeX cursor
/// (DeX draws its own pointer, so there is no double cursor and no acceleration mismatch).
/// </summary>
public sealed partial class InputCapture : IDisposable
{
    private readonly CoreWindow _window;
    private readonly HidInputRouter _router;
    private readonly MouseDevice? _mouse;
    private readonly CoreCursor _arrow = new(CoreCursorType.Arrow, 0);
    private bool _enabled;

    public InputCapture(CoreWindow window, HidInputRouter router)
    {
        _window = window;
        _router = router;
        _window.Dispatcher.AcceleratorKeyActivated += OnAcceleratorKeyActivated;
        _window.PointerPressed += OnPointerPressed;
        _window.PointerReleased += OnPointerReleased;
        _window.PointerWheelChanged += OnPointerWheelChanged;
        _window.Activated += OnWindowActivated;
        _router.ReleaseRequested += OnRouterReleaseRequested;
        try
        {
            _mouse = MouseDevice.GetForCurrentView();
            _mouse.MouseMoved += OnMouseMoved;
        }
        catch (Exception ex)
        {
            Log.Warn("Input", $"Raw mouse input unavailable: {ex.Message}");
        }
    }

    /// <summary>True while keyboard and mouse go to DeX.</summary>
    public bool IsCaptured => _router.IsCaptured;

    /// <summary>Capture is only offered while a DeX session is visible and the phone is connected over Bluetooth.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value) Release();
        }
    }

    /// <summary>Returns true if a window point is on the DeX picture (clicks elsewhere don't capture).</summary>
    public Func<Point, bool>? HitTest { get; set; }

    public event Action<bool>? CaptureChanged;

    public void Capture()
    {
        if (!_enabled || _router.IsCaptured) return;
        _router.Capture();
        _window.PointerCursor = null;
        try { _window.SetPointerCapture(); } catch { }
        Log.Debug("Input", "Keyboard and mouse captured for DeX");
        CaptureChanged?.Invoke(true);
    }

    public void Release()
    {
        bool wasCaptured = _router.IsCaptured;
        if (wasCaptured) _router.Release();
        RestoreCursor();
        if (wasCaptured)
        {
            Log.Debug("Input", "Keyboard and mouse released");
            CaptureChanged?.Invoke(false);
        }
    }

    private void RestoreCursor()
    {
        _window.PointerCursor = _arrow;
        try { _window.ReleasePointerCapture(); } catch { }
    }

    private void OnRouterReleaseRequested(object? sender, EventArgs e)
    {
        // Raised from OnKey on the UI thread: restore the Windows cursor.
        RestoreCursor();
        CaptureChanged?.Invoke(false);
    }

    private void OnAcceleratorKeyActivated(CoreDispatcher sender, AcceleratorKeyEventArgs args)
    {
        if (!_router.IsCaptured) return;
        bool down;
        switch (args.EventType)
        {
            case CoreAcceleratorKeyEventType.KeyDown:
            case CoreAcceleratorKeyEventType.SystemKeyDown:
                down = true;
                break;
            case CoreAcceleratorKeyEventType.KeyUp:
            case CoreAcceleratorKeyEventType.SystemKeyUp:
                down = false;
                break;
            default:
                // Character messages: swallow while captured so Windows doesn't beep or act on them.
                args.Handled = true;
                return;
        }

        var status = args.KeyStatus;
        if (down && status.WasKeyDown)
        {
            args.Handled = true; // Windows auto-repeat: the phone repeats keys itself
            return;
        }

        if (_router.OnKey(status.ScanCode, status.IsExtendedKey, (int)args.VirtualKey, down, Environment.TickCount64))
            args.Handled = true;
    }

    private void OnPointerPressed(CoreWindow sender, PointerEventArgs args)
    {
        var point = args.CurrentPoint;
        if (point.PointerDevice.PointerDeviceType != PointerDeviceType.Mouse) return;

        if (!_router.IsCaptured)
        {
            if (_enabled && point.Properties.IsLeftButtonPressed && (HitTest?.Invoke(point.Position) ?? true))
            {
                Capture();
                args.Handled = true; // the capturing click is not forwarded, like a VM window
            }
            return;
        }

        _router.OnMouseButtons(ButtonsOf(point.Properties));
        args.Handled = true;
    }

    private void OnPointerReleased(CoreWindow sender, PointerEventArgs args)
    {
        if (!_router.IsCaptured) return;
        _router.OnMouseButtons(ButtonsOf(args.CurrentPoint.Properties));
        args.Handled = true;
    }

    private void OnPointerWheelChanged(CoreWindow sender, PointerEventArgs args)
    {
        if (!_router.IsCaptured) return;
        var props = args.CurrentPoint.Properties;
        _router.OnMouseWheel(props.MouseWheelDelta, props.IsHorizontalMouseWheel);
        args.Handled = true;
    }

    private void OnMouseMoved(MouseDevice sender, MouseEventArgs args)
    {
        if (!_router.IsCaptured) return;
        var delta = args.MouseDelta;
        _router.OnMouseMove(delta.X, delta.Y);
    }

    private void OnWindowActivated(CoreWindow sender, WindowActivatedEventArgs args)
    {
        // Alt+Tab, Win key, notifications: never leave keys held down on the phone.
        if (args.WindowActivationState == CoreWindowActivationState.Deactivated)
            Release();
    }

    private static MouseButtons ButtonsOf(Windows.UI.Input.PointerPointProperties p)
    {
        var b = MouseButtons.None;
        if (p.IsLeftButtonPressed) b |= MouseButtons.Left;
        if (p.IsRightButtonPressed) b |= MouseButtons.Right;
        if (p.IsMiddleButtonPressed) b |= MouseButtons.Middle;
        if (p.IsXButton1Pressed) b |= MouseButtons.Back;
        if (p.IsXButton2Pressed) b |= MouseButtons.Forward;
        return b;
    }

    public void Dispose()
    {
        Release();
        _window.Dispatcher.AcceleratorKeyActivated -= OnAcceleratorKeyActivated;
        _window.PointerPressed -= OnPointerPressed;
        _window.PointerReleased -= OnPointerReleased;
        _window.PointerWheelChanged -= OnPointerWheelChanged;
        _window.Activated -= OnWindowActivated;
        _router.ReleaseRequested -= OnRouterReleaseRequested;
        if (_mouse is not null) _mouse.MouseMoved -= OnMouseMoved;
    }
}
