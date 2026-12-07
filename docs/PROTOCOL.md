# Dexium protocol, version 1

All integers are big-endian unless stated otherwise. `str16` is a u16 byte length followed by
UTF-8; `str32` is the same with a u32 length. The reference implementations are
`android/protocol` (Java, phone side) and `pc/src` (C++, PC side).

The PC listens; the phone connects. One session uses three TCP connections to the same port
(default **27183**): control, video and audio.

## Discovery (UDP 27184)

The phone broadcasts on every local network:

```
request = "DXDISC1" | nonce[4]
reply   = "DXHERE1" | nonce[4] | u16 tcp_port | pc_id[16] | str16 pc_name
```

The PC replies to the sender's address and port. Wired sessions don't use discovery: the PC
runs `adb reverse tcp:P tcp:P` and the engine connects to `127.0.0.1:P`.

## Records

Every TCP connection carries records: `u32 length | body`, with `length` at most 16 MiB.
After the handshake, if encryption is on, each body is sealed with ChaCha20-Poly1305 (RFC 8439)
with no associated data. Each direction of each connection has its own key, and the nonce is
`00 00 00 00 | u64 counter`, starting at 0 and increasing by one per record.

## Handshake (control connection)

```
HELLO   phone -> PC: "DXM1" | u8 version=1 | u8 mode | u8 flags | phone_id[16] | eph_pub[32] | nonce[16] | str16 phone_name
WELCOME PC -> phone: "DXM1" | u8 version=1 | u8 status | pc_id[16] | eph_pub[32] | nonce[16] | str16 pc_name
```

| mode | name | pre-shared key (psk) |
|---|---|---|
| 0 | token | the 16-byte one-time token the PC passed on the engine's command line (USB) |
| 1 | paired | the 32-byte pairing key stored by both sides at pairing |
| 2 | pairing | SHA-256("dexium-pairing-code:" + the 6-digit code shown by the PC) |

flags: `1` = encrypt the session, `2` = pairing only (no session follows).

status: `0` OK, `1` unknown phone (pair again), `2` refused, `3` incompatible version, `4` busy.
For any status but 0, the PC closes the connection after WELCOME.

Key schedule:

```
th        = SHA-256(HELLO | WELCOME)
prk       = HKDF-Extract(salt = psk, ikm = X25519(own eph_priv, peer eph_pub))
k(label)  = HKDF-Expand(prk, "dexium/v1/" | label | th, length)
```

Then the phone sends `HMAC-SHA256(k("confirm-phone", 32), th)`. The PC checks it and answers with
`HMAC-SHA256(k("confirm-pc", 32), th)`, or closes the connection if it doesn't match. In pairing mode,
a wrong code makes the PC show a new code, so codes can't be guessed online. The ephemeral DH
means an observer of a pairing can't test codes offline either.

Derived keys (32 bytes unless noted): `control-p2c`, `control-c2p`, `video-p2c`, `audio-p2c`,
`attach`, `session-id` (16 bytes), and `pairing-key`. After a pairing handshake, both sides store
`pairing-key` as the psk for mode 1. With encryption on, the control connection is sealed from
the next record on (phone sends with `control-p2c`, PC with `control-c2p`).

## Media connections

The phone opens the video and audio connections after the handshake:

```
ATTACH phone -> PC: "DXA1" | u8 channel (1 video, 2 audio) | session_id[16] | HMAC-SHA256(attach, "DXA1" | u8 channel | session_id)
reply  PC -> phone: u8 0 (accepted)
```

Media flows only from phone to PC; with encryption on, it is sealed with `video-p2c` or `audio-p2c`.

```
MEDIA_CONFIG  video: u8 1 | u32 codec | u16 width | u16 height
              audio: u8 1 | u32 codec | u32 sample_rate | u8 channels | u16 n | extra[n]
MEDIA_PACKET         u8 2 | u8 flags | u64 pts_us | data
```

Codecs are fourcc values: `h264`, `h265`, `av01`, `opus`, `aac `, `raw ` (raw = signed 16-bit
little-endian interleaved PCM). Packet flags: `1` keyframe, `2` codec configuration (parameter sets;
the PC puts it in front of the next frame). Video data is Annex-B. For Opus, `extra` is the
OpusHead. `pts_us` is the phone's monotonic clock (`System.nanoTime() / 1000`), the same clock as in PONG.

A new video MEDIA_CONFIG (after a resize) restarts the decoder.

## Control messages

The first byte is the type. Unknown types are ignored.

PC → phone:

| type | name | payload |
|---|---|---|
| 0x01 | CLIENT_CONFIG | u16 width, u16 height, u16 dpi, u8 video codec mask (1 H.264, 2 H.265, 4 AV1), u8 audio codec mask (1 Opus, 2 raw, 4 AAC), u32 max bitrate (0 = phone decides), u8 max fps (0 = phone decides). Sent first. width/height 0 = phone decides. |
| 0x02 | KEYBOARD | 8-byte HID boot keyboard report (modifiers, reserved, 6 key usages) |
| 0x03 | CONSUMER | u16 HID consumer usage now held, 0 = released |
| 0x04 | MOUSE_MOVE | i32 x, i32 y, u32 buttons (display pixels) |
| 0x05 | MOUSE_BUTTON | u8 down, u32 button, i32 x, i32 y, u32 buttons after |
| 0x06 | SCROLL | i32 x, i32 y, f32 horizontal, f32 vertical (positive = right, up) |
| 0x07 | HOVER_EXIT | i32 x, i32 y |
| 0x08 | RESIZE | u16 width, u16 height, u16 dpi |
| 0x09 | SET_CLIPBOARD | u8 paste, str32 text |
| 0x0A | REQUEST_KEYFRAME | |
| 0x0B | SCREEN_POWER | u8 mode: 0 off, 1 on, 2 toggle (the phone's own screen) |
| 0x0C | PING | u64 pc_time_us, u64 id |
| 0x0D | BYE | str16 reason |

Buttons use Android's bits: 1 primary, 2 secondary, 4 tertiary, 8 back, 16 forward.

Phone → PC:

| type | name | payload |
|---|---|---|
| 0x81 | SESSION | u16 width, u16 height, u16 dpi, i32 display_id, u8 flags (1 HID keyboard, 2 audio, 4 DeX detected), str16 device model |
| 0x82 | CLIPBOARD | str32 text |
| 0x83 | PONG | u64 pc_time_us (echoed), u64 phone_time_us |
| 0x84 | STATUS | u8 level (0 info, 1 warning, 2 error), str16 text |
| 0x85 | DISPLAY | u16 width, u16 height, u16 dpi (after a resize) |
| 0x86 | BYE | str16 reason |

The PC estimates the clock offset from the PONG with the shortest round trip, and with it the
capture-to-decode latency of each frame.
