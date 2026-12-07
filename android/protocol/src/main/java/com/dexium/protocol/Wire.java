package com.dexium.protocol;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;

/** Big-endian message building and parsing helpers. */
public final class Wire {
    private Wire() {}

    public static final class Writer {
        private final ByteArrayOutputStream out = new ByteArrayOutputStream(64);

        public Writer u8(int v) { out.write(v); return this; }
        public Writer u16(int v) { out.write(v >>> 8); out.write(v); return this; }
        public Writer i32(int v) { out.write(v >>> 24); out.write(v >>> 16); out.write(v >>> 8); out.write(v); return this; }
        public Writer u64(long v) { for (int i = 7; i >= 0; i--) out.write((int) (v >>> (8 * i))); return this; }
        public Writer f32(float v) { return i32(Float.floatToIntBits(v)); }
        public Writer bytes(byte[] b) { out.write(b, 0, b.length); return this; }
        public Writer bytes(byte[] b, int off, int len) { out.write(b, off, len); return this; }

        /** u16 length + UTF-8, truncated to 65535 bytes. */
        public Writer str16(String s) {
            byte[] b = s.getBytes(StandardCharsets.UTF_8);
            int n = Math.min(b.length, 0xFFFF);
            return u16(n).bytes(b, 0, n);
        }

        /** u32 length + UTF-8. */
        public Writer str32(String s) {
            byte[] b = s.getBytes(StandardCharsets.UTF_8);
            return i32(b.length).bytes(b);
        }

        public byte[] toByteArray() { return out.toByteArray(); }
    }

    public static final class Reader {
        private final ByteBuffer buf;

        public Reader(byte[] data) { buf = ByteBuffer.wrap(data); }

        public int u8() throws IOException { need(1); return buf.get() & 0xFF; }
        public int u16() throws IOException { need(2); return buf.getShort() & 0xFFFF; }
        public int i32() throws IOException { need(4); return buf.getInt(); }
        public long u64() throws IOException { need(8); return buf.getLong(); }
        public float f32() throws IOException { need(4); return buf.getFloat(); }
        public byte[] bytes(int n) throws IOException { need(n); byte[] b = new byte[n]; buf.get(b); return b; }
        public String str16() throws IOException { return new String(bytes(u16()), StandardCharsets.UTF_8); }
        public String str32() throws IOException {
            int n = i32();
            if (n < 0) throw new IOException("negative length");
            return new String(bytes(n), StandardCharsets.UTF_8);
        }
        public int remaining() { return buf.remaining(); }
        public byte[] rest() { byte[] b = new byte[buf.remaining()]; buf.get(b); return b; }

        private void need(int n) throws IOException {
            if (buf.remaining() < n) throw new IOException("truncated message");
        }
    }
}
