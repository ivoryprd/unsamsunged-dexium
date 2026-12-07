# Architecture

## Why a phone app

Samsung removed the phone side of DeX for PC in One UI 7. A first version of Dexium tried to work
with nothing on the phone: it made the PC a Miracast receiver for Wireless DeX. That approach
falls short. Windows' Miracast receiver API forwards no mouse input, and Windows doesn't let
third-party apps act as Miracast sinks, so the Wi-Fi Direct side can't be replaced either.
Picture quality and latency were the phone's choice, and wired mode needed an HDMI capture card.

Since One UI 8 (Android 16), DeX is built on Android's desktop windowing for external displays.
Any trusted display with desktop mode turned on gets the DeX desktop. Dexium creates such a
display with shell privileges and controls it completely: resolution, codec, bitrate, frame rate
and input.

## Phone side

`android/app` contains two programs in one APK:

- **The app** (Kotlin, Compose): finds PCs, pairs, stores settings and keys, and starts wireless
  sessions. It runs as an ordinary app.
- **The engine** (`com.dexium.engine`, Java): the session itself. It must run as the shell user
  (or root), because it creates a trusted virtual display, captures system audio, creates a UHID
  keyboard and injects input. It starts in one of two ways:
  - **USB:** the PC runs `adb shell CLASSPATH=<apk> app_process / com.dexium.engine.Main ...`,
    with a one-time token. The engine reads the app's settings through an exported provider that
    only the shell user can query.
  - **Wi-Fi:** the app binds `EngineService` as a Shizuku user service, which Shizuku runs as
    the shell user, and passes the PC's address and pairing key.

Engine pipeline:

1. `DesktopSettings` turns on `enable_freeform_support`, `force_desktop_mode_on_external_displays`
   and `enable_non_resizable_multi_window`, and raises the screen-off timeout. The restore commands go to
   `/data/local/tmp/dexium-restore.sh`. A detached watchdog runs that script if the engine dies, and so
   does the next session if it finds the script left over.
2. `VideoEncoder` creates a hardware encoder with an input surface (H.265 when the PC can decode it, H.264
   otherwise). It uses real-time priority, no B-frames, CBR, parameter sets on every keyframe, and repeats
   the last frame after 100 ms of no change.
3. `DisplayHost` creates the display on that surface, with flags PUBLIC, OWN_CONTENT_ONLY, TRUSTED,
   OWN_DISPLAY_GROUP, ALWAYS_UNLOCKED, OWN_FOCUS, system decorations and others. It then waits for DeX
   to appear, and starts the DeX launcher or the secondary home if needed. The alternative "overlay"
   strategy creates an overlay display and mirrors it instead.
4. `VideoStreamer` sends packets from a queue. If a packet waits more than 40 ms, it lowers the bitrate
   by 20%. If it waits more than 250 ms, it drops the backlog up to the newest keyframe (or asks for one)
   and lowers the bitrate to 60%. It raises the bitrate again after 3 seconds without congestion.
5. `AudioCapture` records the remote submix at 48 kHz stereo and encodes Opus with MediaCodec.
6. `UhidKeyboard` creates a USB keyboard from the PC's HID reports. `InputInjector` injects
   mouse events into the display: hover, buttons, scroll, and back/forward as keys.
7. `ClipboardSync` listens to the clipboard service as the shell user.
8. `PowerControl` turns the phone's panel off (`requestDisplayPower`, or `SurfaceControl` power
   modes through `DisplayControl`) without putting the phone to sleep.

## PC side

`pc/` is a single C++17 program using SDL2 (window, input, audio output) and FFmpeg's libavcodec
(decoding).

- `Server` accepts connections, answers discovery, runs handshakes and dispatches media.
- `VideoDecoder` decodes on the network thread, with hardware acceleration where available, into
  a single-frame slot. The UI thread always renders the newest frame, and older ones are dropped.
- `AudioPlayer` decodes Opus into an SDL audio queue. It drops packets when the queue grows past
  twice its target (default 40 ms), so drift can't add latency.
- `App` maps window coordinates to display pixels, turns SDL scancodes into HID reports (SDL
  scancodes are HID usages), grabs system keys, syncs the clipboard, and asks for a new
  resolution when the window size settles.
- `WiredLauncher` drives adb for USB sessions.

## Security

See [PROTOCOL.md](PROTOCOL.md). Every session is authenticated. Wireless sessions are encrypted.
USB sessions use a one-time token over adb's local tunnel and are not encrypted, unless the engine
gets `--encrypt`. The PC's config file holds pairing keys; on Linux and macOS it is created with
mode 0600.
