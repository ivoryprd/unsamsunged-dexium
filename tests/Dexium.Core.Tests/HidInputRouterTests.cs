using Dexium.Core.Hid;

namespace Dexium.Core.Tests;

public class HidInputRouterTests
{
    private sealed class Sink : IHidReportSink
    {
        public List<(byte Id, byte[] Payload)> Reports { get; } = new();
        public int MouseSignals;
        public void EnqueueReport(byte reportId, byte[] payload) => Reports.Add((reportId, payload));
        public void MouseDataAvailable() => MouseSignals++;
    }

    [Fact]
    public void Ignores_input_until_captured()
    {
        var sink = new Sink();
        var router = new HidInputRouter(sink);
        Assert.False(router.OnKey(0x1E, false, 0, true));
        router.OnMouseMove(5, 5);
        Assert.Empty(sink.Reports);
        Assert.Equal(0, sink.MouseSignals);
    }

    [Fact]
    public void Forwards_keys_when_captured()
    {
        var sink = new Sink();
        var router = new HidInputRouter(sink);
        router.Capture();
        Assert.True(router.OnKey(0x1E, false, 0, true, 100));
        Assert.Single(sink.Reports);
        Assert.Equal(HidReportMap.KeyboardReportId, sink.Reports[0].Id);
        Assert.Equal(0x04, sink.Reports[0].Payload[2]);
    }

    [Fact]
    public void Left_ctrl_plus_left_alt_releases_capture_and_all_keys()
    {
        var sink = new Sink();
        var router = new HidInputRouter(sink);
        bool released = false;
        router.ReleaseRequested += (_, _) => released = true;
        router.Capture();
        router.OnKey(0x1D, false, 0, true, 100); // LCtrl
        router.OnKey(0x38, false, 0, true, 300); // LAlt
        Assert.True(released);
        Assert.False(router.IsCaptured);
        Assert.Equal(new byte[8], sink.Reports[^1].Payload);
    }

    [Fact]
    public void AltGr_synthetic_ctrl_is_retracted_and_does_not_release()
    {
        var sink = new Sink();
        var router = new HidInputRouter(sink);
        bool released = false;
        router.ReleaseRequested += (_, _) => released = true;
        router.Capture();
        router.OnKey(0x1D, false, 0, true, 1000); // fake LCtrl from AltGr
        router.OnKey(0x38, true, 0, true, 1000);  // RAlt
        Assert.False(released);
        Assert.Equal(0x40, sink.Reports[^1].Payload[0]); // only Right Alt held
        int before = sink.Reports.Count;
        router.OnKey(0x1D, false, 0, false, 1100); // fake LCtrl release is swallowed
        Assert.Equal(before, sink.Reports.Count);
    }

    [Fact]
    public void Real_ctrl_then_right_alt_later_is_kept()
    {
        var sink = new Sink();
        var router = new HidInputRouter(sink);
        router.Capture();
        router.OnKey(0x1D, false, 0, true, 1000);
        router.OnKey(0x38, true, 0, true, 1500);
        Assert.Equal(0x41, sink.Reports[^1].Payload[0]); // LCtrl + RAlt
    }

    [Fact]
    public void Leds_are_tracked()
    {
        var router = new HidInputRouter(new Sink());
        router.OnLedReport([0x02]);
        Assert.Equal(KeyboardLeds.CapsLock, router.Leds);
    }
}
