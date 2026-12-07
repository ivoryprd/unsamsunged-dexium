package com.dexium.engine;

import android.annotation.SuppressLint;
import android.os.Build;
import android.os.SystemClock;
import android.view.InputDevice;
import android.view.InputEvent;
import android.view.KeyCharacterMap;
import android.view.KeyEvent;
import android.view.MotionEvent;

import com.dexium.protocol.Protocol;

import java.lang.reflect.Method;

/** Injects the PC's mouse (and, without UHID, keyboard) into the DeX display. */
@SuppressLint({"PrivateApi", "DiscouragedPrivateApi", "BlockedPrivateApi", "SoonBlockedPrivateApi"})
final class InputInjector {
    private static final int INJECT_ASYNC = 0;

    private final Object inputManager;
    private final Method injectMethod;
    private final Method setDisplayId;
    private Method setActionButton;
    private volatile int displayId;

    private final MotionEvent.PointerProperties[] props = {new MotionEvent.PointerProperties()};
    private final MotionEvent.PointerCoords[] coords = {new MotionEvent.PointerCoords()};
    private long mouseDownTime;
    private int buttons;
    private boolean hovering;

    // Fallback keyboard state
    private final byte[] lastReport = new byte[8];
    private int consumerKey;
    private final long[] keyDownTime = new long[256];

    InputInjector(int displayId) throws Exception {
        this.displayId = displayId;
        if (Build.VERSION.SDK_INT >= 34) {
            inputManager = Class.forName("android.hardware.input.InputManagerGlobal").getMethod("getInstance").invoke(null);
        } else {
            inputManager = Class.forName("android.hardware.input.InputManager").getDeclaredMethod("getInstance").invoke(null);
        }
        injectMethod = inputManager.getClass().getMethod("injectInputEvent", InputEvent.class, int.class);
        setDisplayId = InputEvent.class.getMethod("setDisplayId", int.class);
        try {
            setActionButton = MotionEvent.class.getMethod("setActionButton", int.class);
        } catch (NoSuchMethodException e) {
            Ln.w("MotionEvent.setActionButton missing; button events degrade to plain down/up");
        }
        props[0].id = 0;
        props[0].toolType = MotionEvent.TOOL_TYPE_MOUSE;
    }

    void setDisplay(int id) {
        displayId = id;
    }

    private boolean inject(InputEvent e) {
        try {
            setDisplayId.invoke(e, displayId);
            return (Boolean) injectMethod.invoke(inputManager, e, INJECT_ASYNC);
        } catch (Exception ex) {
            Ln.w("inject failed: " + ex);
            return false;
        }
    }

    // ------------------------------------------------------------------ mouse

    private MotionEvent motion(int action, int x, int y, int buttonState, long downTime) {
        coords[0].clear();
        coords[0].x = x;
        coords[0].y = y;
        coords[0].pressure = buttonState != 0 ? 1f : 0f;
        return MotionEvent.obtain(downTime, SystemClock.uptimeMillis(), action, 1, props, coords, 0, buttonState, 1f, 1f, 0, 0,
                InputDevice.SOURCE_MOUSE, 0);
    }

    void mouseMove(int x, int y) {
        MotionEvent e = buttons == 0 ? motion(MotionEvent.ACTION_HOVER_MOVE, x, y, 0, SystemClock.uptimeMillis())
                                     : motion(MotionEvent.ACTION_MOVE, x, y, buttons, mouseDownTime);
        hovering = buttons == 0;
        inject(e);
        e.recycle();
    }

    void mouseButton(boolean down, int button, int x, int y) {
        // Back and forward buttons act as the Back / Forward keys.
        if (button == Protocol.BUTTON_BACK || button == Protocol.BUTTON_FORWARD) {
            int code = button == Protocol.BUTTON_BACK ? KeyEvent.KEYCODE_BACK : KeyEvent.KEYCODE_FORWARD;
            key(down ? KeyEvent.ACTION_DOWN : KeyEvent.ACTION_UP, code, 0);
            return;
        }
        int before = buttons;
        if (down) {
            buttons |= button;
            if (before == 0) {
                if (hovering) {
                    MotionEvent exit = motion(MotionEvent.ACTION_HOVER_EXIT, x, y, 0, SystemClock.uptimeMillis());
                    inject(exit);
                    exit.recycle();
                    hovering = false;
                }
                mouseDownTime = SystemClock.uptimeMillis();
                MotionEvent e = motion(MotionEvent.ACTION_DOWN, x, y, buttons, mouseDownTime);
                inject(e);
                e.recycle();
            }
            MotionEvent press = motion(MotionEvent.ACTION_BUTTON_PRESS, x, y, buttons, mouseDownTime);
            setActionButton(press, button);
            inject(press);
            press.recycle();
        } else {
            buttons &= ~button;
            MotionEvent release = motion(MotionEvent.ACTION_BUTTON_RELEASE, x, y, buttons, mouseDownTime);
            setActionButton(release, button);
            inject(release);
            release.recycle();
            if (buttons == 0 && before != 0) {
                MotionEvent up = motion(MotionEvent.ACTION_UP, x, y, 0, mouseDownTime);
                inject(up);
                up.recycle();
            }
        }
    }

    private void setActionButton(MotionEvent e, int button) {
        if (setActionButton == null) return;
        try {
            setActionButton.invoke(e, button);
        } catch (Exception ignored) {
        }
    }

    void scroll(int x, int y, float h, float v) {
        coords[0].clear();
        coords[0].x = x;
        coords[0].y = y;
        coords[0].setAxisValue(MotionEvent.AXIS_HSCROLL, h);
        coords[0].setAxisValue(MotionEvent.AXIS_VSCROLL, v);
        long now = SystemClock.uptimeMillis();
        MotionEvent e = MotionEvent.obtain(now, now, MotionEvent.ACTION_SCROLL, 1, props, coords, 0, buttons, 1f, 1f, 0, 0,
                InputDevice.SOURCE_MOUSE, 0);
        inject(e);
        e.recycle();
    }

    void hoverExit(int x, int y) {
        if (!hovering) return;
        MotionEvent e = motion(MotionEvent.ACTION_HOVER_EXIT, x, y, 0, SystemClock.uptimeMillis());
        inject(e);
        e.recycle();
        hovering = false;
    }

    /** Releases anything still held (end of session). */
    void releaseAll() {
        for (int b = 1; b <= Protocol.BUTTON_TERTIARY; b <<= 1) if ((buttons & b) != 0) mouseButton(false, b, 0, 0);
        keyboardReport(new byte[8]);
        consumer(0);
    }

    // ------------------------------------------------------------------ keys

    void key(int action, int code, int meta) {
        long now = SystemClock.uptimeMillis();
        KeyEvent e = new KeyEvent(now, now, action, code, 0, meta, KeyCharacterMap.VIRTUAL_KEYBOARD, 0, 0, InputDevice.SOURCE_KEYBOARD);
        inject(e);
    }

    /** Fallback keyboard: turns successive HID boot reports into key events. */
    void keyboardReport(byte[] r) {
        int oldMods = lastReport[0] & 0xFF, newMods = r[0] & 0xFF;
        // Modifiers first on press, last on release.
        for (int bit = 0; bit < 8; bit++) {
            int mask = 1 << bit;
            if ((newMods & mask) != 0 && (oldMods & mask) == 0) key(KeyEvent.ACTION_DOWN, KeyMap.keyboard(0xE0 + bit), KeyMap.metaState(newMods));
        }
        int meta = KeyMap.metaState(newMods);
        for (int i = 2; i < 8; i++) {
            int u = lastReport[i] & 0xFF;
            if (u > 1 && !contains(r, u)) sendUsage(u, false, meta);
        }
        for (int i = 2; i < 8; i++) {
            int u = r[i] & 0xFF;
            if (u > 1 && !contains(lastReport, u)) sendUsage(u, true, meta);
        }
        for (int bit = 0; bit < 8; bit++) {
            int mask = 1 << bit;
            if ((oldMods & mask) != 0 && (newMods & mask) == 0) key(KeyEvent.ACTION_UP, KeyMap.keyboard(0xE0 + bit), KeyMap.metaState(newMods));
        }
        System.arraycopy(r, 0, lastReport, 0, 8);
    }

    private void sendUsage(int usage, boolean down, int meta) {
        int code = KeyMap.keyboard(usage);
        if (code == 0) return;
        if (down) keyDownTime[usage] = SystemClock.uptimeMillis();
        key(down ? KeyEvent.ACTION_DOWN : KeyEvent.ACTION_UP, code, meta);
    }

    private static boolean contains(byte[] r, int usage) {
        for (int i = 2; i < 8; i++) if ((r[i] & 0xFF) == usage) return true;
        return false;
    }

    /** Media/consumer keys: `usage` is the key now held, 0 = none. */
    void consumer(int usage) {
        int code = KeyMap.consumer(usage);
        if (consumerKey != 0) key(KeyEvent.ACTION_UP, consumerKey, 0);
        consumerKey = code;
        if (code != 0) key(KeyEvent.ACTION_DOWN, code, 0);
    }
}
