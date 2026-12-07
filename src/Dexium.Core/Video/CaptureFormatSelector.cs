namespace Dexium.Core.Video;

/// <summary>A video format offered by an HDMI capture device.</summary>
/// <param name="Width">Frame width in pixels.</param>
/// <param name="Height">Frame height in pixels.</param>
/// <param name="FrameRate">Frames per second (numerator / denominator already divided).</param>
/// <param name="Subtype">Media subtype, e.g. "NV12", "YUY2", "MJPG".</param>
/// <param name="Tag">Opaque reference back to the platform object.</param>
public sealed record CaptureFormat(int Width, int Height, double FrameRate, string Subtype, object? Tag = null)
{
    public long Pixels => (long)Width * Height;

    /// <summary>Raw (uncompressed) formats skip a JPEG decode step and add less latency.</summary>
    public bool IsUncompressed => Subtype.ToUpperInvariant() switch
    {
        "NV12" or "YUY2" or "YUYV" or "UYVY" or "I420" or "IYUV" or "RGB24" or "RGB32" or "ARGB32" => true,
        _ => false,
    };

    public override string ToString() => $"{Width}×{Height} @ {FrameRate:0.##} fps ({Subtype})";
}

/// <summary>What the user prefers when the capture card cannot do everything at once.</summary>
public enum CapturePreference
{
    /// <summary>Highest frame rate first (smoothest, lowest latency), then resolution.</summary>
    Smoothness,
    /// <summary>Highest resolution first, then frame rate.</summary>
    Sharpness,
}

/// <summary>
/// Picks the best format for wired DeX through an HDMI capture card.
/// DeX renders at the resolution the HDMI sink (the capture card) advertises in its EDID,
/// typically 1920×1080; the card then may offer that resolution in several pixel formats.
/// </summary>
public static class CaptureFormatSelector
{
    /// <summary>Formats under this frame rate are only chosen if nothing better exists.</summary>
    public const double MinComfortableFrameRate = 50;

    public static CaptureFormat? SelectBest(
        IEnumerable<CaptureFormat> formats,
        CapturePreference preference = CapturePreference.Smoothness,
        int maxWidth = int.MaxValue,
        int maxHeight = int.MaxValue)
    {
        var candidates = formats
            .Where(f => f.Width > 0 && f.Height > 0 && f.FrameRate > 0)
            .Where(f => f.Width <= maxWidth && f.Height <= maxHeight)
            .ToList();
        if (candidates.Count == 0) return null;

        IOrderedEnumerable<CaptureFormat> ordered = preference switch
        {
            CapturePreference.Sharpness => candidates
                .OrderByDescending(f => f.FrameRate >= MinComfortableFrameRate)
                .ThenByDescending(f => f.Pixels)
                .ThenByDescending(f => Math.Round(f.FrameRate)),
            _ => candidates
                .OrderByDescending(f => Math.Round(f.FrameRate) >= MinComfortableFrameRate)
                .ThenByDescending(f => Math.Min(f.Pixels, 1920L * 1080)) // up to 1080p resolution matters most
                .ThenByDescending(f => Math.Round(f.FrameRate))
                .ThenByDescending(f => f.Pixels),
        };

        return ordered
            .ThenByDescending(f => f.IsUncompressed)
            .ThenByDescending(f => SubtypeRank(f.Subtype))
            .First();
    }

    private static int SubtypeRank(string subtype) => subtype.ToUpperInvariant() switch
    {
        "NV12" => 3, // native format of the Windows video pipeline: no conversion
        "YUY2" or "YUYV" => 2,
        "MJPG" => 1,
        _ => 0,
    };
}
