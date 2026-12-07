// Wire constants; mirrors android/protocol/.../Protocol.java. See docs/PROTOCOL.md.
#pragma once

#include <cstdint>

namespace dx::proto {

constexpr int VERSION = 1;
constexpr uint16_t DEFAULT_PORT = 27183;
constexpr uint16_t DISCOVERY_PORT = 27184;
constexpr char MAGIC[] = "DXM1";
constexpr char ATTACH_MAGIC[] = "DXA1";
constexpr char DISCOVER_MAGIC[] = "DXDISC1";
constexpr char DISCOVER_REPLY_MAGIC[] = "DXHERE1";
constexpr uint32_t MAX_RECORD = 16u * 1024 * 1024;

constexpr int AUTH_TOKEN = 0, AUTH_PAIRED = 1, AUTH_PAIRING = 2;
constexpr int FLAG_ENCRYPT = 1, FLAG_PAIR_ONLY = 2;
constexpr int STATUS_OK = 0, STATUS_UNKNOWN_PHONE = 1, STATUS_REFUSED = 2, STATUS_BAD_VERSION = 3, STATUS_BUSY = 4;
constexpr int CHANNEL_VIDEO = 1, CHANNEL_AUDIO = 2;

constexpr uint32_t fourcc(const char (&s)[5]) {
    return uint32_t(uint8_t(s[0])) << 24 | uint32_t(uint8_t(s[1])) << 16 | uint32_t(uint8_t(s[2])) << 8 | uint8_t(s[3]);
}
constexpr uint32_t CODEC_H264 = fourcc("h264"), CODEC_H265 = fourcc("h265"), CODEC_AV1 = fourcc("av01");
constexpr uint32_t CODEC_OPUS = fourcc("opus"), CODEC_AAC = fourcc("aac "), CODEC_RAW = fourcc("raw ");

constexpr int VCODEC_MASK_H264 = 1, VCODEC_MASK_H265 = 2, VCODEC_MASK_AV1 = 4;
constexpr int ACODEC_MASK_OPUS = 1, ACODEC_MASK_RAW = 2, ACODEC_MASK_AAC = 4;

constexpr int MEDIA_CONFIG = 1, MEDIA_PACKET = 2;
constexpr int PACKET_FLAG_KEY = 1, PACKET_FLAG_CONFIG = 2;

// PC -> phone
constexpr uint8_t C_CLIENT_CONFIG = 0x01, C_KEYBOARD = 0x02, C_CONSUMER = 0x03, C_MOUSE_MOVE = 0x04,
                  C_MOUSE_BUTTON = 0x05, C_SCROLL = 0x06, C_HOVER_EXIT = 0x07, C_RESIZE = 0x08,
                  C_SET_CLIPBOARD = 0x09, C_REQUEST_KEYFRAME = 0x0A, C_SCREEN_POWER = 0x0B, C_PING = 0x0C,
                  C_BYE = 0x0D;
// phone -> PC
constexpr uint8_t P_SESSION = 0x81, P_CLIPBOARD = 0x82, P_PONG = 0x83, P_STATUS = 0x84, P_DISPLAY = 0x85,
                  P_BYE = 0x86;

constexpr int SESSION_FLAG_HID_KEYBOARD = 1, SESSION_FLAG_AUDIO = 2, SESSION_FLAG_DEX = 4;
constexpr uint32_t BUTTON_PRIMARY = 1, BUTTON_SECONDARY = 2, BUTTON_TERTIARY = 4, BUTTON_BACK = 8, BUTTON_FORWARD = 16;

inline const char* status_text(int status) {
    switch (status) {
        case STATUS_OK: return "ok";
        case STATUS_UNKNOWN_PHONE: return "unknown phone";
        case STATUS_REFUSED: return "refused";
        case STATUS_BAD_VERSION: return "incompatible version";
        case STATUS_BUSY: return "busy";
        default: return "unexpected status";
    }
}

}  // namespace dx::proto
