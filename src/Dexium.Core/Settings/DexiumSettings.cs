using System.Globalization;
using Dexium.Core.Hid;
using Dexium.Core.Video;

namespace Dexium.Core.Settings;

/// <summary>How new phones are allowed to start a Wireless DeX session on this PC.</summary>
public enum ConnectionApproval
{
    /// <summary>Ask the first time a phone connects; remember the answer.</summary>
    AskFirstTime,
    /// <summary>Ask every time.</summary>
    AskEveryTime,
    /// <summary>Phone must enter the PIN shown on the PC.</summary>
    RequirePin,
    /// <summary>Accept any phone (only on trusted networks).</summary>
    AllowAll,
}

/// <summary>
/// User settings. Stored as a flat string dictionary so the WinRT layer can persist it in
/// <c>ApplicationData.LocalSettings</c> without any serializer (Native AOT friendly).
/// </summary>
public sealed class DexiumSettings
{
    /// <summary>Name shown in the phone's DeX / Smart View device list. Empty = PC name.</summary>
    public string ReceiverName { get; set; } = "";
    public ConnectionApproval Approval { get; set; } = ConnectionApproval.AskFirstTime;
    public ResolutionPreset Resolution { get; set; } = ResolutionPreset.Auto;
    public BitratePreset Bitrate { get; set; } = BitratePreset.Auto;
    /// <summary>Configure the media pipeline for real-time playback (minimal buffering).</summary>
    public bool LowLatency { get; set; } = true;
    public bool FullscreenOnConnect { get; set; } = true;
    /// <summary>Play the phone's audio on the PC.</summary>
    public bool PlayAudio { get; set; } = true;
    /// <summary>Act as a Bluetooth LE keyboard + mouse for the phone.</summary>
    public bool BluetoothInput { get; set; } = true;
    /// <summary>Use the Miracast keyboard back-channel when Bluetooth input is unavailable.</summary>
    public bool MiracastKeyboardFallback { get; set; } = true;
    public MetaKeySource MetaKey { get; set; } = MetaKeySource.WindowsKey;
    public double MouseSensitivity { get; set; } = 1.0;
    /// <summary>Device ID of the HDMI capture card for wired DeX (empty = first found).</summary>
    public string CaptureDeviceId { get; set; } = "";
    /// <summary>Device ID of the capture card's audio input (empty = auto-match by name).</summary>
    public string CaptureAudioDeviceId { get; set; } = "";
    public CapturePreference CapturePreference { get; set; } = CapturePreference.Smoothness;
    /// <summary>MAC addresses of phones the user allowed permanently.</summary>
    public HashSet<string> TrustedTransmitters { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>MAC addresses of phones the user blocked.</summary>
    public HashSet<string> BlockedTransmitters { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string> ToDictionary() => new()
    {
        [nameof(ReceiverName)] = ReceiverName,
        [nameof(Approval)] = Approval.ToString(),
        [nameof(Resolution)] = Resolution.ToString(),
        [nameof(Bitrate)] = Bitrate.ToString(),
        [nameof(LowLatency)] = LowLatency.ToString(),
        [nameof(FullscreenOnConnect)] = FullscreenOnConnect.ToString(),
        [nameof(PlayAudio)] = PlayAudio.ToString(),
        [nameof(BluetoothInput)] = BluetoothInput.ToString(),
        [nameof(MiracastKeyboardFallback)] = MiracastKeyboardFallback.ToString(),
        [nameof(MetaKey)] = MetaKey.ToString(),
        [nameof(MouseSensitivity)] = MouseSensitivity.ToString(CultureInfo.InvariantCulture),
        [nameof(CaptureDeviceId)] = CaptureDeviceId,
        [nameof(CaptureAudioDeviceId)] = CaptureAudioDeviceId,
        [nameof(CapturePreference)] = CapturePreference.ToString(),
        [nameof(TrustedTransmitters)] = string.Join(';', TrustedTransmitters.Order(StringComparer.OrdinalIgnoreCase)),
        [nameof(BlockedTransmitters)] = string.Join(';', BlockedTransmitters.Order(StringComparer.OrdinalIgnoreCase)),
    };

    /// <summary>Loads settings, ignoring unknown keys and malformed values (keeping defaults).</summary>
    public static DexiumSettings FromDictionary(IReadOnlyDictionary<string, string> values)
    {
        var s = new DexiumSettings();
        string? Get(string key) => values.TryGetValue(key, out var v) ? v : null;

        s.ReceiverName = Get(nameof(ReceiverName)) ?? s.ReceiverName;
        s.Approval = ParseEnum(Get(nameof(Approval)), s.Approval);
        s.Resolution = ParseEnum(Get(nameof(Resolution)), s.Resolution);
        s.Bitrate = ParseEnum(Get(nameof(Bitrate)), s.Bitrate);
        s.LowLatency = ParseBool(Get(nameof(LowLatency)), s.LowLatency);
        s.FullscreenOnConnect = ParseBool(Get(nameof(FullscreenOnConnect)), s.FullscreenOnConnect);
        s.PlayAudio = ParseBool(Get(nameof(PlayAudio)), s.PlayAudio);
        s.BluetoothInput = ParseBool(Get(nameof(BluetoothInput)), s.BluetoothInput);
        s.MiracastKeyboardFallback = ParseBool(Get(nameof(MiracastKeyboardFallback)), s.MiracastKeyboardFallback);
        s.MetaKey = ParseEnum(Get(nameof(MetaKey)), s.MetaKey);
        if (double.TryParse(Get(nameof(MouseSensitivity)), NumberStyles.Float, CultureInfo.InvariantCulture, out var sens))
            s.MouseSensitivity = Math.Clamp(sens, 0.1, 5.0);
        s.CaptureDeviceId = Get(nameof(CaptureDeviceId)) ?? s.CaptureDeviceId;
        s.CaptureAudioDeviceId = Get(nameof(CaptureAudioDeviceId)) ?? s.CaptureAudioDeviceId;
        s.CapturePreference = ParseEnum(Get(nameof(CapturePreference)), s.CapturePreference);
        AddList(s.TrustedTransmitters, Get(nameof(TrustedTransmitters)));
        AddList(s.BlockedTransmitters, Get(nameof(BlockedTransmitters)));
        return s;
    }

    private static T ParseEnum<T>(string? value, T fallback) where T : struct, Enum =>
        value is not null && Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) ? parsed : fallback;

    private static bool ParseBool(string? value, bool fallback) =>
        value is not null && bool.TryParse(value, out var parsed) ? parsed : fallback;

    private static void AddList(HashSet<string> target, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        foreach (var item in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            target.Add(item);
    }
}
