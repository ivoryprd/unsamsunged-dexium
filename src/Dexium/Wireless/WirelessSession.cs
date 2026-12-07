using Dexium.Diagnostics;
using Windows.Graphics;
using Windows.Media.Core;
using Windows.Media.Miracast;

namespace Dexium.Wireless;

/// <summary>One Wireless DeX connection: its media stream plus the controls Miracast offers.</summary>
public sealed partial class WirelessSession : IDisposable
{
    private const string Area = "Wireless";
    private bool _disposed;

    public WirelessSession(MiracastReceiverConnection connection, MediaSource mediaSource)
    {
        Connection = connection;
        MediaSource = mediaSource;
        var transmitter = connection.Transmitter;
        PhoneName = string.IsNullOrWhiteSpace(transmitter?.Name) ? "Galaxy phone" : transmitter!.Name;
        PhoneMac = transmitter?.MacAddress ?? "";
    }

    public MiracastReceiverConnection Connection { get; }
    public MediaSource MediaSource { get; }
    public string PhoneName { get; }
    public string PhoneMac { get; }

    /// <summary>The cursor image channel, when the phone sends its pointer separately from the video.</summary>
    public MiracastReceiverCursorImageChannel? CursorChannel
    {
        get
        {
            try { return Connection.CursorImageChannel; }
            catch { return null; }
        }
    }

    /// <summary>
    /// Suggests resolution and bitrate to the phone, and whether audio plays here.
    /// The phone may adjust or ignore the suggestion.
    /// </summary>
    public async Task ApplyStreamPreferencesAsync(int width, int height, int bitrate, bool playAudio)
    {
        try
        {
            var control = Connection.StreamControl;
            control.MuteAudio = !playAudio;
            var current = await control.GetVideoStreamSettingsAsync();
            Log.Info(Area, $"Phone stream: {current.Size.Width}×{current.Size.Height} @ {current.Bitrate / 1_000_000.0:0.#} Mbit/s");
            if (current.Size.Width == width && current.Size.Height == height && Math.Abs(current.Bitrate - bitrate) < 1_000_000)
                return;
            current.Size = new SizeInt32 { Width = width, Height = height };
            current.Bitrate = bitrate;
            await control.SuggestVideoStreamSettingsAsync(current);
            Log.Info(Area, $"Suggested {width}×{height} @ {bitrate / 1_000_000.0:0.#} Mbit/s");
        }
        catch (Exception ex)
        {
            Log.Warn(Area, $"Stream suggestion not accepted: {ex.Message}");
        }
    }

    /// <summary>Reads what the phone is actually sending.</summary>
    public async Task<(int Width, int Height, int Bitrate)?> GetStreamInfoAsync()
    {
        try
        {
            var s = await Connection.StreamControl.GetVideoStreamSettingsAsync();
            return (s.Size.Width, s.Size.Height, s.Bitrate);
        }
        catch
        {
            return null;
        }
    }

    public void SetAudioEnabled(bool playAudio)
    {
        try { Connection.StreamControl.MuteAudio = !playAudio; }
        catch (Exception ex) { Log.Warn(Area, $"MuteAudio failed: {ex.Message}"); }
    }

    /// <summary>
    /// Enables the Miracast UIBC keyboard back-channel: Windows forwards keystrokes typed into
    /// this window to the phone. Used when Bluetooth keyboard emulation isn't available.
    /// </summary>
    public bool SetKeyboardBackChannel(bool enable)
    {
        try
        {
            var keyboard = Connection.InputDevices.Keyboard;
            keyboard.TransmitInput = enable;
            Log.Info(Area, $"Miracast keyboard back-channel {(enable ? "on" : "off")} " +
                           $"(requested by phone: {keyboard.IsRequestedByTransmitter}, active: {keyboard.IsTransmittingInput})");
            return keyboard.IsTransmittingInput || !enable;
        }
        catch (Exception ex)
        {
            Log.Warn(Area, $"Keyboard back-channel unavailable: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Connection.Dispose(); } catch { }
    }
}
