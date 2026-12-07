using Dexium.Diagnostics;
using Dexium.Wireless;
using Windows.Foundation;
using Windows.Media.Playback;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace Dexium.UI;

/// <summary>
/// Full-window DeX view. Shows either the Miracast stream (wireless) or the capture card
/// (wired), with a small heads-up bar that hides itself while keyboard and mouse are captured.
/// </summary>
internal sealed partial class SessionView : UserControl
{
    private readonly AppController _app;
    private readonly Grid _root = new() { Background = Ui.Brush(Windows.UI.Colors.Black) };
    private readonly MediaPlayerElement _player = new()
    {
        AreTransportControlsEnabled = false,
        Stretch = Stretch.Uniform,
        AutoPlay = false,
    };
    private readonly CaptureElement _capture = new() { Stretch = Stretch.Uniform };
    private readonly Canvas _cursorLayer = new() { IsHitTestVisible = false };
    private readonly Image _cursorImage = new() { Stretch = Stretch.None, Visibility = Visibility.Collapsed };
    private readonly Border _hud;
    private readonly TextBlock _title = Ui.Text("", 14, bold: true, wrap: false);
    private readonly TextBlock _details = Ui.Secondary("", 12.5);
    private readonly TextBlock _hint = Ui.Text("", 15, bold: true);
    private readonly Border _hintBox;
    private readonly Button _fullscreenButton;
    private readonly DispatcherTimer _hudTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private MediaPlayer? _mediaPlayer;
    private WirelessSession? _wireless;
    private Size _videoSize;

    public SessionView(AppController app)
    {
        _app = app;

        _fullscreenButton = Ui.Button("Full screen", (_, _) => _app.ToggleFullscreen());
        var disconnect = Ui.Button("Disconnect", async (_, _) => await _app.EndSessionAsync());
        var buttons = Ui.Stack(8, Orientation.Horizontal, _fullscreenButton, disconnect);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;

        var hudGrid = new Grid { ColumnSpacing = 16 };
        hudGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hudGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hudGrid.Children.Add(Ui.Stack(2, Orientation.Vertical, _title, _details));
        Grid.SetColumn(buttons, 1);
        hudGrid.Children.Add(buttons);

        _hud = new Border
        {
            Background = Ui.Brush(Windows.UI.Color.FromArgb(0xD8, 0x0B, 0x0F, 0x17)),
            Padding = new Thickness(16, 10, 16, 10),
            VerticalAlignment = VerticalAlignment.Top,
            Child = hudGrid,
        };

        _hintBox = new Border
        {
            Background = Ui.Brush(Windows.UI.Color.FromArgb(0xE6, 0x15, 0x1B, 0x26)),
            BorderBrush = Ui.Brush(Ui.Stroke),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(18, 12, 18, 12),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 48),
            Child = _hint,
            IsHitTestVisible = false,
        };

        _cursorLayer.Children.Add(_cursorImage);
        _root.Children.Add(_player);
        _root.Children.Add(_capture);
        _root.Children.Add(_cursorLayer);
        _root.Children.Add(_hintBox);
        _root.Children.Add(_hud);
        Content = _root;

        _hudTimer.Tick += (_, _) =>
        {
            _hudTimer.Stop();
            if (_app.IsInputCaptured) _hud.Visibility = Visibility.Collapsed;
        };
        PointerMoved += (_, e) =>
        {
            if (!_app.IsInputCaptured && e.GetCurrentPoint(this).Position.Y < 80) ShowHud();
        };
        SizeChanged += (_, _) => UpdateCursorPosition();
    }

    /// <summary>True if a window point is on the DeX picture (not on the HUD).</summary>
    public bool IsOnVideo(Point windowPoint)
    {
        if (_hud.Visibility == Visibility.Visible)
        {
            var hudBounds = _hud.TransformToVisual(null).TransformBounds(new Rect(0, 0, _hud.ActualWidth, _hud.ActualHeight));
            if (hudBounds.Contains(windowPoint)) return false;
        }
        return true;
    }

    public void ShowWireless(WirelessSession session, MediaPlayer player)
    {
        ClearMedia();
        _wireless = session;
        _mediaPlayer = player;
        _capture.Visibility = Visibility.Collapsed;
        _player.Visibility = Visibility.Visible;
        _player.SetMediaPlayer(player);
        player.PlaybackSession.NaturalVideoSizeChanged += OnNaturalVideoSizeChanged;
        AttachCursorChannel(session);
        _title.Text = $"{session.PhoneName} · Wireless DeX";
        _details.Text = "Connecting video…";
        ShowHud();
    }

    /// <summary>Returns the element the capture card should preview into.</summary>
    public CaptureElement ShowWired(string deviceName)
    {
        ClearMedia();
        _player.Visibility = Visibility.Collapsed;
        _capture.Visibility = Visibility.Visible;
        _title.Text = $"Wired DeX · {deviceName}";
        _details.Text = "Starting capture…";
        ShowHud();
        return _capture;
    }

    public void SetDetails(string details) => _details.Text = details;

    public void SetFullscreen(bool fullscreen) => _fullscreenButton.Content = fullscreen ? "Exit full screen" : "Full screen";

    /// <summary>Updates the centered hint (null hides it).</summary>
    public void SetHint(string? hint)
    {
        _hint.Text = hint ?? "";
        _hintBox.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void OnCaptureChanged(bool captured)
    {
        if (captured)
        {
            _hudTimer.Stop();
            _hud.Visibility = Visibility.Collapsed;
        }
        else
        {
            ShowHud();
        }
    }

    private void ShowHud()
    {
        _hud.Visibility = Visibility.Visible;
        _hudTimer.Stop();
        _hudTimer.Start();
    }

    public void ClearMedia()
    {
        if (_mediaPlayer is not null)
        {
            _mediaPlayer.PlaybackSession.NaturalVideoSizeChanged -= OnNaturalVideoSizeChanged;
            _player.SetMediaPlayer(null);
            try { _mediaPlayer.Pause(); _mediaPlayer.Source = null; _mediaPlayer.Dispose(); } catch { }
            _mediaPlayer = null;
        }
        DetachCursorChannel();
        _wireless = null;
        _capture.Source = null;
        _cursorImage.Visibility = Visibility.Collapsed;
        SetHint(null);
    }

    private void OnNaturalVideoSizeChanged(MediaPlaybackSession sender, object args)
    {
        var size = new Size(sender.NaturalVideoWidth, sender.NaturalVideoHeight);
        _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
        {
            _videoSize = size;
            _app.OnVideoSizeChanged((int)size.Width, (int)size.Height);
            UpdateCursorPosition();
        });
    }

    // ---------------- Cursor image channel ----------------
    // Some Miracast sources send the pointer as a separate image so it moves without waiting for
    // a new video frame. When the phone does that, it is drawn here on top of the video.

    private void AttachCursorChannel(WirelessSession session)
    {
        var channel = session.CursorChannel;
        if (channel is null) return;
        channel.ImageStreamChanged += OnCursorImageChanged;
        channel.PositionChanged += OnCursorPositionChanged;
    }

    private void DetachCursorChannel()
    {
        var channel = _wireless?.CursorChannel;
        if (channel is null) return;
        channel.ImageStreamChanged -= OnCursorImageChanged;
        channel.PositionChanged -= OnCursorPositionChanged;
    }

    private void OnCursorImageChanged(Windows.Media.Miracast.MiracastReceiverCursorImageChannel sender, object args)
    {
        _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.High, async () =>
        {
            try
            {
                if (!sender.IsEnabled || sender.ImageStream is null)
                {
                    _cursorImage.Visibility = Visibility.Collapsed;
                    return;
                }
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(sender.ImageStream.CloneStream());
                _cursorImage.Source = bitmap;
                _cursorImage.Visibility = Visibility.Visible;
                UpdateCursorPosition();
            }
            catch (Exception ex) { Log.Debug("Session", $"Cursor image failed: {ex.Message}"); }
        });
    }

    private void OnCursorPositionChanged(Windows.Media.Miracast.MiracastReceiverCursorImageChannel sender, object args) =>
        _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.High, UpdateCursorPosition);

    private void UpdateCursorPosition()
    {
        var channel = _wireless?.CursorChannel;
        if (channel is null || _cursorImage.Visibility != Visibility.Visible || _videoSize.Width <= 0) return;
        double scale = Math.Min(ActualWidth / _videoSize.Width, ActualHeight / _videoSize.Height);
        double offsetX = (ActualWidth - _videoSize.Width * scale) / 2;
        double offsetY = (ActualHeight - _videoSize.Height * scale) / 2;
        var p = channel.Position;
        _cursorImage.RenderTransform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
        Canvas.SetLeft(_cursorImage, offsetX + p.X * scale);
        Canvas.SetTop(_cursorImage, offsetY + p.Y * scale);
    }
}
