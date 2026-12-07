# Dexium

**Samsung DeX on your PC again, over Wi-Fi or a USB cable.**

Samsung dropped *DeX for PC* in One UI 7. Dexium brings it back. A small app on the phone runs
the phone's own DeX desktop on a display made for your PC. A native PC client shows that display
in a window, plays the phone's sound, and sends your keyboard, mouse and clipboard back.

```
 Galaxy phone                                         PC (Windows, Linux, macOS)
 ┌──────────────────────────────┐   Wi-Fi or USB   ┌──────────────────────────────┐
 │ Dexium engine (shell user)   │                  │ dexium                       │
 │  DeX on a virtual display ───┼── H.265/H.264 ──▶│  hardware decode (D3D11VA,   │
 │  MediaCodec, adaptive rate   │                  │  VideoToolbox, VAAPI)        │
 │  phone sound (Opus) ─────────┼──── Opus ───────▶│  low-latency audio queue     │
 │  UHID keyboard, mouse ◀──────┼── HID reports ───┤  keyboard grab, mouse        │
 │  clipboard ◀─────────────────┼── both ways ────▶│  clipboard                   │
 └──────────────────────────────┘ encrypted (Wi-Fi)└──────────────────────────────┘
```

- **The phone's own DeX.** Dexium doesn't draw a desktop of its own. It gives One UI a trusted
  external display and turns on desktop mode for it, so DeX starts there with its taskbar, windows and
  apps. Your phone stays usable on its own screen, or turns its screen off (your choice).
- **Wired and wireless.** Over USB, the PC starts DeX through adb: no Wi-Fi, nothing to set up
  on the phone besides USB debugging. Over Wi-Fi, the app runs DeX through
  [Shizuku](https://shizuku.rikka.app/), which can start with Wireless debugging, without a computer.
- **Low latency.** Hardware encoding is tuned for real time: no B-frames, real-time priority,
  frame repeat on static screens. Hardware decoding on the PC, and the newest frame always wins:
  nothing queues up. When the network can't keep up, the phone lowers the bitrate within
  milliseconds, and drops a backlog in favour of a fresh keyframe instead of falling behind.
  The PC shows the round trip and the capture-to-screen latency in its title bar.
- **A real keyboard.** Keys go to the phone as USB HID reports through a virtual keyboard
  (`/dev/uhid`). The phone applies your keyboard layout, key repeat and DeX shortcuts: the Windows
  key, Alt+Tab, Ctrl+Space. The PC client grabs those system keys while it has focus.
- **Sound** is captured from the phone and played on the PC. The phone's speaker stays quiet.
- **Secure pairing.** The PC shows a 6-digit code once. After that, sessions are authenticated
  with a stored key, and wireless traffic is encrypted with ChaCha20-Poly1305 (X25519 key exchange).

## Requirements

**Phone:** a Galaxy phone or tablet with DeX, on One UI 8 (Android 16) or later. Older One UI
versions may work; see [Limitations](#limitations).

**PC:** Windows 10/11 (64-bit), Linux or macOS. A GPU video decoder is used when there is one.

## Getting started

1. **Install the phone app** (`dexium.apk`, from the [CI artifacts](.github/workflows/build.yml) or
   your own build). The Windows package already contains it and installs it over USB if needed.
2. **Start Dexium on the PC.** It opens a window that waits for your phone and shows a pairing code.

### Over USB (wired)

1. On the phone, turn on **Developer options → USB debugging**.
2. Connect the phone, then start the PC client with `--usb`:
   ```bash
   dexium --usb
   ```
3. Allow USB debugging on the phone the first time. DeX starts on the PC.

The Windows package contains adb. On Linux and macOS, install Android platform-tools.

### Over Wi-Fi (wireless)

1. Install and start [Shizuku](https://shizuku.rikka.app/download/) (Wireless debugging start, no
   computer needed). Open Dexium and allow it to use Shizuku.
2. Your PC appears under **PCs nearby**. Tap **Pair** and enter the code from the PC's window.
3. Tap **Start DeX**. Next time, just tap **Start DeX**.

The PC and phone must be on the same network. Allow Dexium through the PC's firewall
(TCP 27183 and UDP 27184). A 5 GHz Wi-Fi network gives the best results.

### Using DeX on the PC

The mouse and keyboard work as soon as the window has focus. Resize the window or go full screen,
and DeX follows at the new resolution.

| Shortcut (hold **Right Ctrl**) | Action |
|---|---|
| F | Full screen |
| Q | Disconnect (quit when not connected) |
| G | Keep system keys (Win, Alt+Tab) on the PC, or send them to DeX |
| V | Paste the PC's clipboard into DeX |
| M | Mute the phone's sound on the PC |
| P | Turn the phone's own screen on or off |
| K | Refresh the picture (new keyframe) |
| R | Fit DeX to the window again |

Copying text on either side makes it available on the other.

## Options

Phone app → **Settings**: DeX resolution (match the PC window, or fixed), frame rate (up to
120 fps), codec (H.265, H.264, AV1), bitrate, sound, keyboard mode, phone screen off, and the DeX
display strategy. USB sessions use these settings too.

PC client: `dexium --help`. The main options are:

```
--usb                 also connect over USB through adb
--size WxH            fixed DeX resolution instead of following the window
--fps N, --bitrate MBPS, --codec h264|h265|av1
--fullscreen, --vsync, --software-decoder, --no-audio, --audio-buffer MS
--list-phones, --forget ID|NAME
```

## Limitations

- **Untested on a real phone.** The PC client, the protocol and the pairing are tested end to end
  against a simulated phone (`pc/tests/e2e.sh`). The phone engine is compiled and its logic is
  unit-tested, but it hasn't run on a Galaxy device yet. Expect issues on first contact; see
  [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md).
- **DeX on a virtual display depends on One UI.** One UI 8 runs its desktop on external displays
  through Android's desktop mode, which Dexium turns on for the session. If your phone shows a
  plain Android desktop instead of DeX, switch **Settings → DeX display** to *Simulated secondary
  display*. On older One UI versions, DeX may only start on real HDMI displays.
- **Wireless needs Shizuku**, because creating a trusted display and capturing system sound
  require shell privileges, which only adb or Shizuku provide. Shizuku must be started again after
  the phone reboots.
- **Protected content** (Netflix and other DRM video) shows black, as with any screen capture.
- **Sound capture** uses Android's remote submix. While a session runs, the phone's own speaker is quiet.

## How it works

[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) explains the design, [docs/PROTOCOL.md](docs/PROTOCOL.md) specifies the
wire protocol, and [docs/BUILDING.md](docs/BUILDING.md) covers builds and tests.

```
android/protocol    Wire protocol, handshake and crypto (pure Java, shared by the app and the tests)
android/app         Phone app (Kotlin, Compose) and the engine (com.dexium.engine, Java)
android/fakephone   A simulated phone for end-to-end tests of the PC client
pc/                 PC client (C++17, SDL2, FFmpeg)
```

## License

MIT. See [LICENSE](LICENSE). Samsung, Galaxy and DeX are trademarks of Samsung Electronics.
Dexium is an independent project, not affiliated with or endorsed by Samsung.
