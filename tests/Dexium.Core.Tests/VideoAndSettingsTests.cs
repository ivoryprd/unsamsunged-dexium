using Dexium.Core.Settings;
using Dexium.Core.Video;

namespace Dexium.Core.Tests;

public class VideoAndSettingsTests
{
    [Fact]
    public void Smoothness_prefers_1080p60_raw_over_4k30_and_mjpeg()
    {
        CaptureFormat[] formats =
        [
            new(3840, 2160, 30, "MJPG"),
            new(1920, 1080, 60, "MJPG"),
            new(1920, 1080, 60, "YUY2"),
            new(1920, 1080, 60, "NV12"),
            new(1280, 720, 60, "NV12"),
            new(1920, 1080, 30, "NV12"),
        ];
        var best = CaptureFormatSelector.SelectBest(formats);
        Assert.Equal(new CaptureFormat(1920, 1080, 60, "NV12"), best);
    }

    [Fact]
    public void Sharpness_prefers_highest_resolution_at_comfortable_rate()
    {
        CaptureFormat[] formats = [new(3840, 2160, 30, "MJPG"), new(2560, 1440, 60, "MJPG"), new(1920, 1080, 60, "NV12")];
        Assert.Equal(2560, CaptureFormatSelector.SelectBest(formats, CapturePreference.Sharpness)!.Width);
    }

    [Fact]
    public void Selector_handles_empty_input()
    {
        Assert.Null(CaptureFormatSelector.SelectBest([]));
    }

    [Theory]
    [InlineData(3840, 2160, 1920, 1080)]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(1600, 900, 1600, 900)]
    [InlineData(1366, 768, 1280, 720)]
    public void Auto_resolution_fits_display(int dw, int dh, int ew, int eh)
    {
        Assert.Equal(new VideoSize(ew, eh), StreamSettingsAdvisor.ChooseSize(ResolutionPreset.Auto, new(dw, dh)));
    }

    [Fact]
    public void Auto_bitrate_is_about_20mbps_at_1080p60()
    {
        int bps = StreamSettingsAdvisor.ChooseBitrate(BitratePreset.Auto, new(1920, 1080));
        Assert.InRange(bps, 18_000_000, 22_000_000);
    }

    [Fact]
    public void Settings_round_trip()
    {
        var s = new DexiumSettings
        {
            ReceiverName = "Desk PC",
            Approval = ConnectionApproval.RequirePin,
            Resolution = ResolutionPreset.Qhd1440,
            LowLatency = false,
            MouseSensitivity = 1.75,
            MetaKey = Dexium.Core.Hid.MetaKeySource.CapsLock,
        };
        s.TrustedTransmitters.Add("AA:BB:CC:DD:EE:FF");
        var copy = DexiumSettings.FromDictionary(s.ToDictionary());
        Assert.Equal(s.ToDictionary(), copy.ToDictionary());
    }

    [Fact]
    public void Settings_ignore_garbage()
    {
        var s = DexiumSettings.FromDictionary(new Dictionary<string, string>
        {
            ["Approval"] = "Nonsense",
            ["Resolution"] = "42",
            ["MouseSensitivity"] = "abc",
            ["LowLatency"] = "maybe",
        });
        Assert.Equal(ConnectionApproval.AskFirstTime, s.Approval);
        Assert.Equal(ResolutionPreset.Auto, s.Resolution);
        Assert.Equal(1.0, s.MouseSensitivity);
        Assert.True(s.LowLatency);
    }

    [Theory]
    [InlineData("aa-bb-cc-dd-ee-ff", "AA:BB:CC:DD:EE:FF")]
    [InlineData("AABBCCDDEEFF", "AA:BB:CC:DD:EE:FF")]
    [InlineData(null, "")]
    public void Mac_normalization(string? input, string expected)
    {
        Assert.Equal(expected, ApprovalPolicy.NormalizeMac(input));
    }

    [Fact]
    public void Approval_policy_respects_trust_and_blocks()
    {
        var s = new DexiumSettings();
        Assert.Equal(ApprovalDecision.Ask, ApprovalPolicy.Decide(s, "aa:bb:cc:dd:ee:ff"));
        ApprovalPolicy.Remember(s, "aa-bb-cc-dd-ee-ff", allowed: true);
        Assert.Equal(ApprovalDecision.Accept, ApprovalPolicy.Decide(s, "AABBCCDDEEFF"));
        ApprovalPolicy.Remember(s, "aa:bb:cc:dd:ee:ff", allowed: false);
        Assert.Equal(ApprovalDecision.Reject, ApprovalPolicy.Decide(s, "aa:bb:cc:dd:ee:ff"));
        s.Approval = ConnectionApproval.AskEveryTime;
        Assert.Equal(ApprovalDecision.Ask, ApprovalPolicy.Decide(s, "11:22:33:44:55:66"));
    }
}

public class CaptureDeviceMatcherTests
{
    [Fact]
    public void Prefers_same_usb_container()
    {
        var video = new CaptureEndpoint("v", "USB Video", "{11111111-2222-3333-4444-555555555555}");
        CaptureEndpoint[] audio =
        [
            new("a1", "Microphone (Realtek Audio)", "{00000000-0000-0000-ffff-ffffffffffff}"),
            new("a2", "Digital Audio Interface (USB Digital Audio)", "{11111111-2222-3333-4444-555555555555}"),
        ];
        Assert.Equal("a2", CaptureDeviceMatcher.FindAudioFor(video, audio)!.Id);
    }

    [Fact]
    public void Falls_back_to_name_similarity()
    {
        var video = new CaptureEndpoint("v", "USB3.0 Capture", null);
        CaptureEndpoint[] audio =
        [
            new("a1", "Microphone Array (Intel Smart Sound)", null),
            new("a2", "Digital Audio Interface (USB3.0 Capture)", null),
        ];
        Assert.Equal("a2", CaptureDeviceMatcher.FindAudioFor(video, audio)!.Id);
    }

    [Fact]
    public void Returns_null_when_nothing_looks_related()
    {
        var video = new CaptureEndpoint("v", "Cam Link 4K", null);
        CaptureEndpoint[] audio = [new("a1", "Microphone Array (Intel Smart Sound)", null)];
        Assert.Null(CaptureDeviceMatcher.FindAudioFor(video, audio));
    }
}
