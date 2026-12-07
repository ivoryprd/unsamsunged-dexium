package com.dexium.engine;

import android.view.KeyEvent;

/** USB HID keyboard and consumer usages to Android key codes (used when UHID isn't available). */
final class KeyMap {
    private KeyMap() {}

    private static final int[] KEYBOARD = new int[256];
    static {
        for (int i = 0; i < 26; i++) KEYBOARD[0x04 + i] = KeyEvent.KEYCODE_A + i;
        for (int i = 0; i < 9; i++) KEYBOARD[0x1E + i] = KeyEvent.KEYCODE_1 + i;
        KEYBOARD[0x27] = KeyEvent.KEYCODE_0;
        int[][] pairs = {
            {0x28, KeyEvent.KEYCODE_ENTER}, {0x29, KeyEvent.KEYCODE_ESCAPE}, {0x2A, KeyEvent.KEYCODE_DEL}, {0x2B, KeyEvent.KEYCODE_TAB},
            {0x2C, KeyEvent.KEYCODE_SPACE}, {0x2D, KeyEvent.KEYCODE_MINUS}, {0x2E, KeyEvent.KEYCODE_EQUALS},
            {0x2F, KeyEvent.KEYCODE_LEFT_BRACKET}, {0x30, KeyEvent.KEYCODE_RIGHT_BRACKET}, {0x31, KeyEvent.KEYCODE_BACKSLASH},
            {0x32, KeyEvent.KEYCODE_BACKSLASH}, {0x33, KeyEvent.KEYCODE_SEMICOLON}, {0x34, KeyEvent.KEYCODE_APOSTROPHE},
            {0x35, KeyEvent.KEYCODE_GRAVE}, {0x36, KeyEvent.KEYCODE_COMMA}, {0x37, KeyEvent.KEYCODE_PERIOD}, {0x38, KeyEvent.KEYCODE_SLASH},
            {0x39, KeyEvent.KEYCODE_CAPS_LOCK}, {0x46, KeyEvent.KEYCODE_SYSRQ}, {0x47, KeyEvent.KEYCODE_SCROLL_LOCK},
            {0x48, KeyEvent.KEYCODE_BREAK}, {0x49, KeyEvent.KEYCODE_INSERT}, {0x4A, KeyEvent.KEYCODE_MOVE_HOME},
            {0x4B, KeyEvent.KEYCODE_PAGE_UP}, {0x4C, KeyEvent.KEYCODE_FORWARD_DEL}, {0x4D, KeyEvent.KEYCODE_MOVE_END},
            {0x4E, KeyEvent.KEYCODE_PAGE_DOWN}, {0x4F, KeyEvent.KEYCODE_DPAD_RIGHT}, {0x50, KeyEvent.KEYCODE_DPAD_LEFT},
            {0x51, KeyEvent.KEYCODE_DPAD_DOWN}, {0x52, KeyEvent.KEYCODE_DPAD_UP}, {0x53, KeyEvent.KEYCODE_NUM_LOCK},
            {0x54, KeyEvent.KEYCODE_NUMPAD_DIVIDE}, {0x55, KeyEvent.KEYCODE_NUMPAD_MULTIPLY}, {0x56, KeyEvent.KEYCODE_NUMPAD_SUBTRACT},
            {0x57, KeyEvent.KEYCODE_NUMPAD_ADD}, {0x58, KeyEvent.KEYCODE_NUMPAD_ENTER}, {0x62, KeyEvent.KEYCODE_NUMPAD_0},
            {0x63, KeyEvent.KEYCODE_NUMPAD_DOT}, {0x64, KeyEvent.KEYCODE_BACKSLASH}, {0x65, KeyEvent.KEYCODE_MENU},
            {0x67, KeyEvent.KEYCODE_NUMPAD_EQUALS}, {0x7F, KeyEvent.KEYCODE_VOLUME_MUTE}, {0x80, KeyEvent.KEYCODE_VOLUME_UP},
            {0x81, KeyEvent.KEYCODE_VOLUME_DOWN}, {0x87, KeyEvent.KEYCODE_RO}, {0x88, KeyEvent.KEYCODE_KATAKANA_HIRAGANA},
            {0x89, KeyEvent.KEYCODE_YEN}, {0x8A, KeyEvent.KEYCODE_HENKAN}, {0x8B, KeyEvent.KEYCODE_MUHENKAN},
            {0x90, KeyEvent.KEYCODE_LANGUAGE_SWITCH}, {0x91, KeyEvent.KEYCODE_EISU},
            {0xE0, KeyEvent.KEYCODE_CTRL_LEFT}, {0xE1, KeyEvent.KEYCODE_SHIFT_LEFT}, {0xE2, KeyEvent.KEYCODE_ALT_LEFT},
            {0xE3, KeyEvent.KEYCODE_META_LEFT}, {0xE4, KeyEvent.KEYCODE_CTRL_RIGHT}, {0xE5, KeyEvent.KEYCODE_SHIFT_RIGHT},
            {0xE6, KeyEvent.KEYCODE_ALT_RIGHT}, {0xE7, KeyEvent.KEYCODE_META_RIGHT},
        };
        for (int[] p : pairs) KEYBOARD[p[0]] = p[1];
        for (int i = 0; i < 12; i++) KEYBOARD[0x3A + i] = KeyEvent.KEYCODE_F1 + i;
        for (int i = 0; i < 9; i++) KEYBOARD[0x59 + i] = KeyEvent.KEYCODE_NUMPAD_1 + i;
    }

    static int keyboard(int usage) {
        return usage >= 0 && usage < 256 ? KEYBOARD[usage] : 0;
    }

    static int consumer(int usage) {
        switch (usage) {
            case 0xB5: return KeyEvent.KEYCODE_MEDIA_NEXT;
            case 0xB6: return KeyEvent.KEYCODE_MEDIA_PREVIOUS;
            case 0xB7: return KeyEvent.KEYCODE_MEDIA_STOP;
            case 0xCD: return KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE;
            case 0xE2: return KeyEvent.KEYCODE_VOLUME_MUTE;
            case 0xE9: return KeyEvent.KEYCODE_VOLUME_UP;
            case 0xEA: return KeyEvent.KEYCODE_VOLUME_DOWN;
            case 0x183: return KeyEvent.KEYCODE_MUSIC;
            case 0x18A: return KeyEvent.KEYCODE_ENVELOPE;
            case 0x192: return KeyEvent.KEYCODE_CALCULATOR;
            case 0x194: return KeyEvent.KEYCODE_EXPLORER;
            case 0x221: return KeyEvent.KEYCODE_SEARCH;
            case 0x223: return KeyEvent.KEYCODE_HOME;
            case 0x224: return KeyEvent.KEYCODE_BACK;
            case 0x225: return KeyEvent.KEYCODE_FORWARD;
            case 0x226: return KeyEvent.KEYCODE_MEDIA_STOP;
            case 0x227: return KeyEvent.KEYCODE_REFRESH;
            case 0x22A: return KeyEvent.KEYCODE_BOOKMARK;
            case 0x6F: return KeyEvent.KEYCODE_BRIGHTNESS_UP;
            case 0x70: return KeyEvent.KEYCODE_BRIGHTNESS_DOWN;
            default: return 0;
        }
    }

    /** Android meta state for an HID modifier byte. */
    static int metaState(int modifiers) {
        int m = 0;
        if ((modifiers & 0x01) != 0) m |= KeyEvent.META_CTRL_LEFT_ON | KeyEvent.META_CTRL_ON;
        if ((modifiers & 0x02) != 0) m |= KeyEvent.META_SHIFT_LEFT_ON | KeyEvent.META_SHIFT_ON;
        if ((modifiers & 0x04) != 0) m |= KeyEvent.META_ALT_LEFT_ON | KeyEvent.META_ALT_ON;
        if ((modifiers & 0x08) != 0) m |= KeyEvent.META_META_LEFT_ON | KeyEvent.META_META_ON;
        if ((modifiers & 0x10) != 0) m |= KeyEvent.META_CTRL_RIGHT_ON | KeyEvent.META_CTRL_ON;
        if ((modifiers & 0x20) != 0) m |= KeyEvent.META_SHIFT_RIGHT_ON | KeyEvent.META_SHIFT_ON;
        if ((modifiers & 0x40) != 0) m |= KeyEvent.META_ALT_RIGHT_ON | KeyEvent.META_ALT_ON;
        if ((modifiers & 0x80) != 0) m |= KeyEvent.META_META_RIGHT_ON | KeyEvent.META_META_ON;
        return m;
    }
}
