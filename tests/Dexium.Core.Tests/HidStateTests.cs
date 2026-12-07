using Dexium.Core.Hid;

namespace Dexium.Core.Tests;

public class HidStateTests
{
    [Fact]
    public void Keyboard_report_contains_modifiers_and_keys()
    {
        var kb = new KeyboardState();
        Assert.True(kb.Apply(0xE1, true));   // Left Shift
        Assert.True(kb.Apply(0x04, true));   // A
        Assert.False(kb.Apply(0x04, true));  // auto-repeat ignored
        Assert.Equal(new byte[] { 0x02, 0, 0x04, 0, 0, 0, 0, 0 }, kb.BuildReport());
        Assert.True(kb.Apply(0x04, false));
        Assert.True(kb.Apply(0xE1, false));
        Assert.Equal(new byte[8], kb.BuildReport());
    }

    [Fact]
    public void Keyboard_reports_rollover_beyond_six_keys()
    {
        var kb = new KeyboardState();
        for (ushort u = 0x04; u < 0x0B; u++) kb.Apply(u, true); // 7 keys
        var r = kb.BuildReport();
        Assert.All(r.Skip(2), b => Assert.Equal(0x01, b));
    }

    [Fact]
    public void Mouse_motion_is_coalesced_into_one_report()
    {
        var m = new MouseAccumulator();
        for (int i = 0; i < 10; i++) m.AddMotion(3, -2);
        var r = m.TakeReport();
        Assert.NotNull(r);
        Assert.Equal(30, (short)(r![1] | r[2] << 8));
        Assert.Equal(-20, (short)(r[3] | r[4] << 8));
        Assert.Null(m.TakeReport());
    }

    [Fact]
    public void Large_motion_is_split_without_loss()
    {
        var m = new MouseAccumulator();
        m.AddMotion(40000, 0);
        var r1 = m.TakeReport()!;
        var r2 = m.TakeReport()!;
        Assert.Equal(32767, (short)(r1[1] | r1[2] << 8));
        Assert.Equal(40000 - 32767, (short)(r2[1] | r2[2] << 8));
    }

    [Fact]
    public void Fast_click_produces_separate_press_and_release_reports()
    {
        var m = new MouseAccumulator();
        m.SetButtons(MouseButtons.Left);
        m.SetButtons(MouseButtons.None);
        Assert.Equal((byte)MouseButtons.Left, m.TakeReport()![0]);
        Assert.Equal((byte)MouseButtons.None, m.TakeReport()![0]);
        Assert.Null(m.TakeReport());
    }

    [Fact]
    public void Wheel_accumulates_partial_notches()
    {
        var m = new MouseAccumulator();
        m.AddWheel(60, horizontal: false);
        Assert.Null(m.TakeReport());
        m.AddWheel(60, horizontal: false);
        var r = m.TakeReport()!;
        Assert.Equal(1, (sbyte)r[5]);
        m.AddWheel(-240, horizontal: true);
        Assert.Equal(-2, (sbyte)m.TakeReport()![6]);
    }

    [Fact]
    public void Sensitivity_keeps_fractional_remainder()
    {
        var m = new MouseAccumulator { Sensitivity = 0.5 };
        m.AddMotion(1, 0);
        Assert.Null(m.TakeReport());
        m.AddMotion(1, 0);
        Assert.Equal(1, m.TakeReport()![1]);
    }

    [Fact]
    public void Reset_releases_held_buttons()
    {
        var m = new MouseAccumulator();
        m.SetButtons(MouseButtons.Right);
        m.TakeReport();
        m.Reset();
        Assert.Equal(0, m.TakeReport()![0]);
    }
}
