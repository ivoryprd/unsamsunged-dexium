package com.dexium.engine;

import android.system.Os;
import android.system.OsConstants;

import java.io.FileDescriptor;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;

/**
 * A virtual USB keyboard created through /dev/uhid. The PC's HID reports reach Android exactly as
 * from a physical keyboard, so the phone applies its own keyboard layout, key repeat and DeX
 * shortcuts (Win key, Alt+Tab...).
 */
final class UhidKeyboard {
    private static final int UHID_DESTROY = 1, UHID_CREATE2 = 11, UHID_INPUT2 = 12;
    private static final int BUS_USB = 0x03;

    // Boot keyboard: modifiers, reserved, 6 keys (usages 0-255), 5 LEDs out.
    private static final byte[] DESCRIPTOR = {
        0x05, 0x01, 0x09, 0x06, (byte) 0xA1, 0x01,
        0x05, 0x07, 0x19, (byte) 0xE0, 0x29, (byte) 0xE7, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, (byte) 0x95, 0x08, (byte) 0x81, 0x02,
        (byte) 0x95, 0x01, 0x75, 0x08, (byte) 0x81, 0x01,
        (byte) 0x95, 0x05, 0x75, 0x01, 0x05, 0x08, 0x19, 0x01, 0x29, 0x05, (byte) 0x91, 0x02,
        (byte) 0x95, 0x01, 0x75, 0x03, (byte) 0x91, 0x01,
        (byte) 0x95, 0x06, 0x75, 0x08, 0x15, 0x00, 0x26, (byte) 0xFF, 0x00, 0x05, 0x07, 0x19, 0x00, 0x2A, (byte) 0xFF, 0x00,
        (byte) 0x81, 0x00,
        (byte) 0xC0,
    };

    private FileDescriptor fd;

    /** Returns false if /dev/uhid can't be used. */
    boolean open() {
        try {
            fd = Os.open("/dev/uhid", OsConstants.O_RDWR, 0);
            ByteBuffer b = ByteBuffer.allocate(4 + 128 + 64 + 64 + 2 + 2 + 4 * 4 + DESCRIPTOR.length).order(ByteOrder.LITTLE_ENDIAN);
            b.putInt(UHID_CREATE2);
            putString(b, "Dexium Keyboard", 128);
            putString(b, "dexium", 64);
            putString(b, "", 64);
            b.putShort((short) DESCRIPTOR.length);
            b.putShort((short) BUS_USB);
            b.putInt(0x1209);  // vendor (pid.codes test range)
            b.putInt(0xD3C5);  // product
            b.putInt(1);       // version
            b.putInt(0);       // country
            b.put(DESCRIPTOR);
            write(b.array());
            return true;
        } catch (Exception e) {
            Ln.w("UHID keyboard unavailable, using injected key events", e);
            close();
            return false;
        }
    }

    void report(byte[] report8) {
        ByteBuffer b = ByteBuffer.allocate(4 + 2 + report8.length).order(ByteOrder.LITTLE_ENDIAN);
        b.putInt(UHID_INPUT2);
        b.putShort((short) report8.length);
        b.put(report8);
        try {
            write(b.array());
        } catch (Exception e) {
            Ln.w("UHID write failed: " + e);
        }
    }

    void close() {
        if (fd == null) return;
        try {
            ByteBuffer b = ByteBuffer.allocate(4).order(ByteOrder.LITTLE_ENDIAN);
            b.putInt(UHID_DESTROY);
            write(b.array());
        } catch (Exception ignored) {
        }
        try {
            Os.close(fd);
        } catch (Exception ignored) {
        }
        fd = null;
    }

    private void write(byte[] data) throws Exception {
        int off = 0;
        while (off < data.length) off += Os.write(fd, data, off, data.length - off);
    }

    private static void putString(ByteBuffer b, String s, int size) {
        byte[] bytes = s.getBytes(StandardCharsets.UTF_8);
        int n = Math.min(bytes.length, size - 1);
        b.put(bytes, 0, n);
        for (int i = n; i < size; i++) b.put((byte) 0);
    }
}
