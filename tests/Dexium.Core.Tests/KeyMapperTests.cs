using Dexium.Core.Hid;

namespace Dexium.Core.Tests;

public class KeyMapperTests
{
    [Theory]
    [InlineData(0x1E, false, 0x04)] // A
    [InlineData(0x2C, false, 0x1D)] // Z
    [InlineData(0x10, false, 0x14)] // Q
    [InlineData(0x02, false, 0x1E)] // 1
    [InlineData(0x0B, false, 0x27)] // 0
    [InlineData(0x1C, false, 0x28)] // Enter
    [InlineData(0x1C, true, 0x58)]  // Keypad Enter
    [InlineData(0x3B, false, 0x3A)] // F1
    [InlineData(0x44, false, 0x43)] // F10
    [InlineData(0x57, false, 0x44)] // F11
    [InlineData(0x48, true, 0x52)]  // Up arrow
    [InlineData(0x48, false, 0x60)] // Keypad 8
    [InlineData(0x53, true, 0x4C)]  // Delete
    [InlineData(0x5B, true, 0xE3)]  // Left Windows -> Left GUI
    [InlineData(0x38, true, 0xE6)]  // Right Alt
    public void Maps_scan_codes_to_keyboard_usages(int scan, bool ext, int usage)
    {
        var key = KeyMapper.Map((uint)scan, ext, virtualKey: 0);
        Assert.Equal(HidKeyKind.Keyboard, key.Kind);
        Assert.Equal(usage, key.Usage);
    }

    [Fact]
    public void Every_letter_maps_to_a_distinct_usage()
    {
        int[] letterScans = [.. Enumerable.Range(0x10, 10), .. Enumerable.Range(0x1E, 9), .. Enumerable.Range(0x2C, 7)];
        var usages = letterScans.Select(s => KeyMapper.Map((uint)s, false, 0).Usage).ToHashSet();
        Assert.Equal(26, usages.Count);
        Assert.All(usages, u => Assert.InRange(u, 0x04, 0x1D));
    }

    [Fact]
    public void Virtual_key_disambiguates_pause_and_numlock()
    {
        Assert.Equal(0x48, KeyMapper.Map(0x45, false, KeyMapper.VkPause).Usage);
        Assert.Equal(0x53, KeyMapper.Map(0x45, true, KeyMapper.VkNumLock).Usage);
    }

    [Fact]
    public void Media_keys_map_to_consumer_page()
    {
        var vol = KeyMapper.Map(0x30, true, 0);
        Assert.Equal(HidKeyKind.Consumer, vol.Kind);
        Assert.Equal(0x00E9, vol.Usage);
    }

    [Theory]
    [InlineData(MetaKeySource.RightCtrl, 0x1D, true)]
    [InlineData(MetaKeySource.RightAlt, 0x38, true)]
    [InlineData(MetaKeySource.CapsLock, 0x3A, false)]
    public void Meta_substitution(MetaKeySource source, int scan, bool ext)
    {
        Assert.Equal(0xE3, KeyMapper.Map((uint)scan, ext, 0, source).Usage);
        // Without substitution the key keeps its own meaning.
        Assert.NotEqual(0xE3, KeyMapper.Map((uint)scan, ext, 0, MetaKeySource.WindowsKey).Usage);
    }

    [Fact]
    public void Unknown_scan_code_maps_to_none()
    {
        Assert.True(KeyMapper.Map(0x7F, true, 0).IsNone);
    }
}
