namespace Dexium.Core.Video;

/// <summary>A capture endpoint as seen by the platform (video or audio).</summary>
public sealed record CaptureEndpoint(string Id, string Name, string? ContainerId);

/// <summary>
/// Finds the audio input that belongs to an HDMI capture card. A USB capture card shows up as
/// two devices — a camera and a microphone — that share the same USB container ID. When the
/// container ID isn't available, falls back to name similarity ("USB3.0 Capture" video ↔
/// "Digital Audio Interface (USB3.0 Capture)" audio).
/// </summary>
public static class CaptureDeviceMatcher
{
    private static readonly string[] CaptureHints = ["capture", "hdmi", "cam link", "video", "usb3", "uvc", "elgato", "avermedia", "ms2109", "ms2130"];
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
        { "usb", "audio", "interface", "digital", "device", "microphone", "mic", "input", "line", "the", "and", "(r)", "-" };

    public static CaptureEndpoint? FindAudioFor(CaptureEndpoint video, IReadOnlyList<CaptureEndpoint> audioInputs)
    {
        if (audioInputs.Count == 0) return null;

        if (!string.IsNullOrEmpty(video.ContainerId) && !IsNullGuid(video.ContainerId))
        {
            var sameContainer = audioInputs.FirstOrDefault(a =>
                string.Equals(a.ContainerId, video.ContainerId, StringComparison.OrdinalIgnoreCase));
            if (sameContainer is not null) return sameContainer;
        }

        var videoTokens = Tokens(video.Name);
        CaptureEndpoint? best = null;
        int bestScore = 0;
        foreach (var audio in audioInputs)
        {
            int score = Tokens(audio.Name).Count(videoTokens.Contains) * 10;
            string lower = audio.Name.ToLowerInvariant();
            score += CaptureHints.Count(lower.Contains);
            if (score > bestScore)
            {
                bestScore = score;
                best = audio;
            }
        }
        // Require a shared meaningful word (10 points) or at least two capture-card hints.
        return bestScore >= 2 ? best : null;
    }

    private static HashSet<string> Tokens(string name) =>
        name.ToLowerInvariant()
            .Split([' ', '(', ')', '[', ']', ',', '_', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length > 1 && !StopWords.Contains(t))
            .ToHashSet();

    private static bool IsNullGuid(string id) =>
        Guid.TryParse(id.Trim('{', '}'), out var g) && (g == Guid.Empty || g == new Guid("00000000-0000-0000-ffff-ffffffffffff"));
}
