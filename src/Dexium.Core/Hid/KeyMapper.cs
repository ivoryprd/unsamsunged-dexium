namespace Dexium.Core.Hid;

/// <summary>Which HID collection a physical key belongs to.</summary>
public enum HidKeyKind
{
    None,
    /// <summary>Keyboard/Keypad page (0x07) usage, including modifiers 0xE0–0xE7.</summary>
    Keyboard,
    /// <summary>Consumer page (0x0C) usage (media / browser / app-launch keys).</summary>
    Consumer,
}

/// <summary>A resolved HID usage for a PC key.</summary>
public readonly record struct HidKey(HidKeyKind Kind, ushort Usage)
{
    public static readonly HidKey None = new(HidKeyKind.None, 0);
    public bool IsNone => Kind == HidKeyKind.None;
    public bool IsModifier => Kind == HidKeyKind.Keyboard && Usage is >= 0xE0 and <= 0xE7;
    public static HidKey Key(ushort usage) => new(HidKeyKind.Keyboard, usage);
    public static HidKey Consumer(ushort usage) => new(HidKeyKind.Consumer, usage);
}

/// <summary>
/// How the DeX "Meta" key (the Windows/Search key on a real keyboard, which opens the
/// DeX app drawer and drives shortcuts like Meta+D) is produced. Windows reserves the
/// real Windows key for itself, so the user can pick a substitute.
/// </summary>
public enum MetaKeySource
{
    /// <summary>Forward the Windows key when Windows lets the app see it.</summary>
    WindowsKey,
    /// <summary>Right Ctrl acts as Meta.</summary>
    RightCtrl,
    /// <summary>Right Alt acts as Meta.</summary>
    RightAlt,
    /// <summary>Caps Lock acts as Meta.</summary>
    CapsLock,
}

/// <summary>
/// Maps Windows keyboard scan codes (set 1, as reported by <c>CorePhysicalKeyStatus.ScanCode</c>
/// together with <c>IsExtendedKey</c>) to USB HID usages. Scan codes are layout independent,
/// so the phone applies its own keyboard layout exactly like with a physical keyboard.
/// </summary>
public static class KeyMapper
{
    // Windows virtual-key codes needed to disambiguate scan codes Windows reuses.
    public const int VkPause = 0x13;
    public const int VkNumLock = 0x90;
    public const int VkSnapshot = 0x2C;
    public const int VkLWin = 0x5B;
    public const int VkRWin = 0x5C;

    private static readonly Dictionary<int, HidKey> Normal = BuildNormal();
    private static readonly Dictionary<int, HidKey> Extended = BuildExtended();

    /// <summary>Resolves a key event to a HID usage.</summary>
    /// <param name="scanCode">Set-1 scan code (without the E0 prefix).</param>
    /// <param name="isExtended">True if the key carried the E0 prefix.</param>
    /// <param name="virtualKey">Windows virtual-key code, used to disambiguate Pause/NumLock/PrintScreen.</param>
    /// <param name="metaSource">Which physical key should act as the DeX Meta key.</param>
    public static HidKey Map(uint scanCode, bool isExtended, int virtualKey, MetaKeySource metaSource = MetaKeySource.WindowsKey)
    {
        // Keys that Windows reports with scan codes that collide with others.
        switch (virtualKey)
        {
            case VkPause: return HidKey.Key(0x48);
            case VkNumLock: return HidKey.Key(0x53);
            case VkSnapshot: return HidKey.Key(0x46);
        }

        var map = isExtended ? Extended : Normal;
        if (!map.TryGetValue((int)scanCode, out var key))
            return HidKey.None;

        return ApplyMetaSubstitution(key, metaSource);
    }

    private static HidKey ApplyMetaSubstitution(HidKey key, MetaKeySource metaSource)
    {
        if (key.Kind != HidKeyKind.Keyboard) return key;
        return metaSource switch
        {
            MetaKeySource.RightCtrl when key.Usage == 0xE4 => HidKey.Key(0xE3),
            MetaKeySource.RightAlt when key.Usage == 0xE6 => HidKey.Key(0xE3),
            MetaKeySource.CapsLock when key.Usage == 0x39 => HidKey.Key(0xE3),
            _ => key,
        };
    }

    private static Dictionary<int, HidKey> BuildNormal()
    {
        var m = new Dictionary<int, HidKey>
        {
            [0x01] = HidKey.Key(0x29), // Escape
            [0x0C] = HidKey.Key(0x2D), // - _
            [0x0D] = HidKey.Key(0x2E), // = +
            [0x0E] = HidKey.Key(0x2A), // Backspace
            [0x0F] = HidKey.Key(0x2B), // Tab
            [0x1A] = HidKey.Key(0x2F), // [ {
            [0x1B] = HidKey.Key(0x30), // ] }
            [0x1C] = HidKey.Key(0x28), // Enter
            [0x1D] = HidKey.Key(0xE0), // Left Ctrl
            [0x27] = HidKey.Key(0x33), // ; :
            [0x28] = HidKey.Key(0x34), // ' "
            [0x29] = HidKey.Key(0x35), // ` ~
            [0x2A] = HidKey.Key(0xE1), // Left Shift
            [0x2B] = HidKey.Key(0x31), // \ |
            [0x33] = HidKey.Key(0x36), // , <
            [0x34] = HidKey.Key(0x37), // . >
            [0x35] = HidKey.Key(0x38), // / ?
            [0x36] = HidKey.Key(0xE5), // Right Shift
            [0x37] = HidKey.Key(0x55), // Keypad *
            [0x38] = HidKey.Key(0xE2), // Left Alt
            [0x39] = HidKey.Key(0x2C), // Space
            [0x3A] = HidKey.Key(0x39), // Caps Lock
            [0x45] = HidKey.Key(0x53), // Num Lock (when not disambiguated by VK)
            [0x46] = HidKey.Key(0x47), // Scroll Lock
            [0x47] = HidKey.Key(0x5F), // Keypad 7
            [0x48] = HidKey.Key(0x60), // Keypad 8
            [0x49] = HidKey.Key(0x61), // Keypad 9
            [0x4A] = HidKey.Key(0x56), // Keypad -
            [0x4B] = HidKey.Key(0x5C), // Keypad 4
            [0x4C] = HidKey.Key(0x5D), // Keypad 5
            [0x4D] = HidKey.Key(0x5E), // Keypad 6
            [0x4E] = HidKey.Key(0x57), // Keypad +
            [0x4F] = HidKey.Key(0x59), // Keypad 1
            [0x50] = HidKey.Key(0x5A), // Keypad 2
            [0x51] = HidKey.Key(0x5B), // Keypad 3
            [0x52] = HidKey.Key(0x62), // Keypad 0
            [0x53] = HidKey.Key(0x63), // Keypad .
            [0x56] = HidKey.Key(0x64), // Non-US \ |
            [0x57] = HidKey.Key(0x44), // F11
            [0x58] = HidKey.Key(0x45), // F12
            [0x59] = HidKey.Key(0x67), // Keypad =
            [0x70] = HidKey.Key(0x88), // Katakana/Hiragana (International2)
            [0x73] = HidKey.Key(0x87), // Ro (International1)
            [0x79] = HidKey.Key(0x8A), // Henkan (International4)
            [0x7B] = HidKey.Key(0x8B), // Muhenkan (International5)
            [0x7D] = HidKey.Key(0x89), // Yen (International3)
            [0x7E] = HidKey.Key(0x85), // Keypad , (Brazilian)
            [0xF1] = HidKey.Key(0x91), // Hanja (LANG2)
            [0xF2] = HidKey.Key(0x90), // Han/Yeong (LANG1)
        };

        // Digits row: 1..9, 0
        for (int i = 0; i < 10; i++) m[0x02 + i] = HidKey.Key((ushort)(0x1E + i));

        // Letters by scan code row.
        ReadOnlySpan<char> row1 = "QWERTYUIOP";
        for (int i = 0; i < row1.Length; i++) m[0x10 + i] = HidKey.Key(LetterUsage(row1[i]));
        ReadOnlySpan<char> row2 = "ASDFGHJKL";
        for (int i = 0; i < row2.Length; i++) m[0x1E + i] = HidKey.Key(LetterUsage(row2[i]));
        ReadOnlySpan<char> row3 = "ZXCVBNM";
        for (int i = 0; i < row3.Length; i++) m[0x2C + i] = HidKey.Key(LetterUsage(row3[i]));

        // F1..F10
        for (int i = 0; i < 10; i++) m[0x3B + i] = HidKey.Key((ushort)(0x3A + i));
        // F13..F23 (0x64..0x6E), F24 (0x76)
        for (int i = 0; i < 11; i++) m[0x64 + i] = HidKey.Key((ushort)(0x68 + i));
        m[0x76] = HidKey.Key(0x73);

        return m;
    }

    private static Dictionary<int, HidKey> BuildExtended() => new()
    {
        [0x1C] = HidKey.Key(0x58), // Keypad Enter
        [0x1D] = HidKey.Key(0xE4), // Right Ctrl
        [0x35] = HidKey.Key(0x54), // Keypad /
        [0x37] = HidKey.Key(0x46), // Print Screen
        [0x38] = HidKey.Key(0xE6), // Right Alt / AltGr
        [0x45] = HidKey.Key(0x53), // Num Lock
        [0x46] = HidKey.Key(0x48), // Ctrl+Break -> Pause
        [0x47] = HidKey.Key(0x4A), // Home
        [0x48] = HidKey.Key(0x52), // Up
        [0x49] = HidKey.Key(0x4B), // Page Up
        [0x4B] = HidKey.Key(0x50), // Left
        [0x4D] = HidKey.Key(0x4F), // Right
        [0x4F] = HidKey.Key(0x4D), // End
        [0x50] = HidKey.Key(0x51), // Down
        [0x51] = HidKey.Key(0x4E), // Page Down
        [0x52] = HidKey.Key(0x49), // Insert
        [0x53] = HidKey.Key(0x4C), // Delete
        [0x5B] = HidKey.Key(0xE3), // Left Windows -> Left GUI (DeX Meta)
        [0x5C] = HidKey.Key(0xE7), // Right Windows -> Right GUI
        [0x5D] = HidKey.Key(0x65), // Menu / Application

        // Media & browser keys -> Consumer page.
        [0x10] = HidKey.Consumer(0x00B6), // Previous track
        [0x19] = HidKey.Consumer(0x00B5), // Next track
        [0x20] = HidKey.Consumer(0x00E2), // Mute
        [0x21] = HidKey.Consumer(0x0192), // Calculator
        [0x22] = HidKey.Consumer(0x00CD), // Play/Pause
        [0x24] = HidKey.Consumer(0x00B7), // Stop
        [0x2E] = HidKey.Consumer(0x00EA), // Volume down
        [0x30] = HidKey.Consumer(0x00E9), // Volume up
        [0x32] = HidKey.Consumer(0x0223), // Browser home
        [0x65] = HidKey.Consumer(0x0221), // Browser search
        [0x66] = HidKey.Consumer(0x022A), // Browser favorites
        [0x67] = HidKey.Consumer(0x0227), // Browser refresh
        [0x68] = HidKey.Consumer(0x0226), // Browser stop
        [0x69] = HidKey.Consumer(0x0225), // Browser forward
        [0x6A] = HidKey.Consumer(0x0224), // Browser back
        [0x6B] = HidKey.Consumer(0x0194), // My computer -> local file browser
        [0x6C] = HidKey.Consumer(0x018A), // Mail
        [0x6D] = HidKey.Consumer(0x0183), // Media select
    };

    private static ushort LetterUsage(char c) => (ushort)(0x04 + (c - 'A'));
}
