namespace Dexium.Core.Video;

/// <summary>Resolution the user asks the phone to render DeX at.</summary>
public enum ResolutionPreset
{
    /// <summary>Match this PC's display (capped at what Wireless DeX typically supports).</summary>
    Auto,
    Hd720,
    FullHd1080,
    Qhd1440,
    Uhd2160,
}

/// <summary>Bitrate the user asks the phone to stream at.</summary>
public enum BitratePreset
{
    Auto,
    Low10,
    Medium20,
    High40,
    Max60,
}

public readonly record struct VideoSize(int Width, int Height)
{
    public long Pixels => (long)Width * Height;
    public override string ToString() => $"{Width}×{Height}";
}

/// <summary>
/// Computes the video stream settings Dexium suggests to the phone over Miracast
/// (<c>MiracastReceiverStreamControl.SuggestVideoStreamSettings</c>). The phone is free to
/// ignore a suggestion; these are hints that steer it toward a sharp, low-latency stream.
/// </summary>
public static class StreamSettingsAdvisor
{
    /// <summary>Largest size suggested in Auto mode. Wireless DeX encodes 1080p reliably;
    /// larger sizes are left to explicit user choice because many phones/Wi-Fi links can't sustain them.</summary>
    public static readonly VideoSize AutoCap = new(1920, 1080);

    public static VideoSize ToSize(ResolutionPreset preset) => preset switch
    {
        ResolutionPreset.Hd720 => new(1280, 720),
        ResolutionPreset.FullHd1080 => new(1920, 1080),
        ResolutionPreset.Qhd1440 => new(2560, 1440),
        ResolutionPreset.Uhd2160 => new(3840, 2160),
        _ => AutoCap,
    };

    /// <summary>
    /// Chooses the size to suggest. In Auto mode, picks the largest 16:9 preset that fits both
    /// the PC display and <see cref="AutoCap"/>, so DeX is never upscaled into blur.
    /// </summary>
    public static VideoSize ChooseSize(ResolutionPreset preset, VideoSize displaySize)
    {
        if (preset != ResolutionPreset.Auto) return ToSize(preset);

        VideoSize[] ladder = [new(1920, 1080), new(1600, 900), new(1280, 720)];
        foreach (var s in ladder)
        {
            if (s.Width <= AutoCap.Width && s.Height <= AutoCap.Height &&
                s.Width <= Math.Max(displaySize.Width, 1280) && s.Height <= Math.Max(displaySize.Height, 720))
                return s;
        }
        return new(1280, 720);
    }

    /// <summary>
    /// Bitrate in bits per second. Auto scales with pixel count: about 0.16 bits per pixel per
    /// frame at 60 fps, giving ~20 Mbit/s at 1080p — text in DeX stays crisp while staying well
    /// inside a 5 GHz Wi-Fi Direct link's budget.
    /// </summary>
    public static int ChooseBitrate(BitratePreset preset, VideoSize size, int fps = 60) => preset switch
    {
        BitratePreset.Low10 => 10_000_000,
        BitratePreset.Medium20 => 20_000_000,
        BitratePreset.High40 => 40_000_000,
        BitratePreset.Max60 => 60_000_000,
        _ => (int)Math.Clamp(size.Pixels * fps * 0.16, 8_000_000, 50_000_000),
    };
}
