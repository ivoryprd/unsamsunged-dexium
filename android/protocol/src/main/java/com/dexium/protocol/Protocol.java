package com.dexium.protocol;

import java.nio.charset.StandardCharsets;

/**
 * Wire constants shared by the phone engine, the phone app and (mirrored in C++) the PC client.
 * All integers are big-endian. See docs/PROTOCOL.md for the full specification.
 */
public final class Protocol {
    private Protocol() {}

    public static final int VERSION = 1;
    public static final int DEFAULT_PORT = 27183;
    public static final int DISCOVERY_PORT = 27184;

    public static final byte[] MAGIC = "DXM1".getBytes(StandardCharsets.US_ASCII);
    public static final byte[] ATTACH_MAGIC = "DXA1".getBytes(StandardCharsets.US_ASCII);
    public static final byte[] DISCOVER_MAGIC = "DXDISC1".getBytes(StandardCharsets.US_ASCII);
    public static final byte[] DISCOVER_REPLY_MAGIC = "DXHERE1".getBytes(StandardCharsets.US_ASCII);

    /** Largest record accepted on any channel (a 4K keyframe fits comfortably). */
    public static final int MAX_RECORD = 16 * 1024 * 1024;

    // Authentication modes (HELLO.mode)
    /** One-time token passed on the engine command line by the PC over ADB (wired). */
    public static final int AUTH_TOKEN = 0;
    /** Phone and PC share a pairing key from an earlier pairing. */
    public static final int AUTH_PAIRED = 1;
    /** First contact: the PC shows a 6-digit code that the user types on the phone. */
    public static final int AUTH_PAIRING = 2;

    // HELLO.flags
    public static final int FLAG_ENCRYPT = 1;
    /** The connection only pairs; no session follows. */
    public static final int FLAG_PAIR_ONLY = 2;

    // WELCOME.status
    public static final int STATUS_OK = 0;
    public static final int STATUS_UNKNOWN_PHONE = 1;
    public static final int STATUS_REFUSED = 2;
    public static final int STATUS_BAD_VERSION = 3;
    public static final int STATUS_BUSY = 4;

    // Channels
    public static final int CHANNEL_VIDEO = 1;
    public static final int CHANNEL_AUDIO = 2;

    // Codecs (fourcc)
    public static final int CODEC_H264 = fourcc("h264");
    public static final int CODEC_H265 = fourcc("h265");
    public static final int CODEC_AV1 = fourcc("av01");
    public static final int CODEC_OPUS = fourcc("opus");
    public static final int CODEC_AAC = fourcc("aac ");
    public static final int CODEC_RAW = fourcc("raw ");

    // CLIENT_CONFIG codec masks
    public static final int VCODEC_MASK_H264 = 1, VCODEC_MASK_H265 = 2, VCODEC_MASK_AV1 = 4;
    public static final int ACODEC_MASK_OPUS = 1, ACODEC_MASK_RAW = 2, ACODEC_MASK_AAC = 4;

    // Media records (video and audio channels, phone -> PC)
    public static final int MEDIA_CONFIG = 1;
    public static final int MEDIA_PACKET = 2;
    public static final int PACKET_FLAG_KEY = 1;
    public static final int PACKET_FLAG_CONFIG = 2;

    // Control messages PC -> phone
    public static final int C_CLIENT_CONFIG = 0x01;
    public static final int C_KEYBOARD = 0x02;
    public static final int C_CONSUMER = 0x03;
    public static final int C_MOUSE_MOVE = 0x04;
    public static final int C_MOUSE_BUTTON = 0x05;
    public static final int C_SCROLL = 0x06;
    public static final int C_HOVER_EXIT = 0x07;
    public static final int C_RESIZE = 0x08;
    public static final int C_SET_CLIPBOARD = 0x09;
    public static final int C_REQUEST_KEYFRAME = 0x0A;
    public static final int C_SCREEN_POWER = 0x0B;
    public static final int C_PING = 0x0C;
    public static final int C_BYE = 0x0D;

    // Control messages phone -> PC
    public static final int P_SESSION = 0x81;
    public static final int P_CLIPBOARD = 0x82;
    public static final int P_PONG = 0x83;
    public static final int P_STATUS = 0x84;
    public static final int P_DISPLAY = 0x85;
    public static final int P_BYE = 0x86;

    // P_SESSION flags
    public static final int SESSION_FLAG_HID_KEYBOARD = 1;
    public static final int SESSION_FLAG_AUDIO = 2;
    public static final int SESSION_FLAG_DEX = 4;

    // Android MotionEvent button bits, as sent in mouse messages
    public static final int BUTTON_PRIMARY = 1, BUTTON_SECONDARY = 2, BUTTON_TERTIARY = 4, BUTTON_BACK = 8, BUTTON_FORWARD = 16;

    public static int fourcc(String s) {
        byte[] b = s.getBytes(StandardCharsets.US_ASCII);
        return (b[0] & 0xFF) << 24 | (b[1] & 0xFF) << 16 | (b[2] & 0xFF) << 8 | (b[3] & 0xFF);
    }

    public static String fourccToString(int v) {
        return new String(new byte[] {(byte) (v >>> 24), (byte) (v >>> 16), (byte) (v >>> 8), (byte) v}, StandardCharsets.US_ASCII);
    }
}
