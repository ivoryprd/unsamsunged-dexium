# Dexium

**Samsung DeX on your Windows PC, with nothing to install on the phone.**

Samsung retired *DeX for PC* in One UI 7. Dexium brings the experience back by making the PC
look like hardware the phone already knows how to drive with its built-in DeX:

| Mode | The phone sees… | Video & audio | Keyboard & mouse |
|---|---|---|---|
| **Wireless** | a Miracast display (like a smart TV) | Wireless DeX → Wi-Fi Direct → Windows Miracast receiver, hardware-decoded | PC acts as a **Bluetooth LE keyboard + mouse** for the phone |
| **Wired** | an HDMI monitor | USB-C → HDMI adapter → USB HDMI capture card → PC | same Bluetooth keyboard + mouse |

Everything on the phone side is stock Samsung: Wireless DeX, the HDMI DeX launcher, and the
standard Android Bluetooth HID driver. No APK, no ADB, no developer options.

```
 Galaxy phone (stock One UI)                         Windows PC (Dexium)
 ┌──────────────────────────┐   Wi-Fi Direct / Miracast   ┌───────────────────────────────┐
 │ Wireless DeX ────────────┼────────────────────────────▶│ MiracastReceiver → MediaPlayer│
 │  (H.264 video + audio)   │                             │   (real-time, HW decode)      │
 │                          │   USB-C→HDMI→capture card   │ MediaCapture → CaptureElement │
 │ HDMI DeX ────────────────┼────────────────────────────▶│ AudioGraph (lowest latency)   │
 │                          │                             │                               │
 │ Bluetooth HID host ◀─────┼──── BLE HID over GATT ──────┤ GattServiceProvider (HOGP)    │
 │  (keyboard + mouse)      │   keyboard/mouse reports    │ ◀── raw mouse + scan codes    │
 └──────────────────────────┘                             └───────────────────────────────┘
```

## Requirements

**PC**
- Windows 10 version 2004 (build 19041) or later; Windows 11 recommended.
- For **wireless**: a Wi-Fi adapter and driver that support Miracast receive. Check with
  `netsh wlan show drivers` and look for `Wireless Display Supported: Yes`.
  Then install the **Wireless Display** optional feature (Settings → System → Optional features → Add a feature).
  Dexium links you there if it's missing.
- For **keyboard and mouse**: a Bluetooth adapter that supports the LE *peripheral* role
  (most Intel and Realtek Bluetooth 5.x adapters do). Dexium tells you if yours doesn't.
- For **wired**: a USB 3 HDMI capture card (for example MS2130-based dongles or an Elgato Cam Link).

**Phone**
- A Galaxy phone or tablet with Samsung DeX. Wireless DeX is in Quick settings → **DeX**
  (on older One UI: Settings → Connected devices → Samsung DeX → DeX on TV or monitor).
- For wired mode: a model with video output over USB-C (Galaxy S, Note, Z Fold and Tab S series),
  plus a USB-C → HDMI adapter, ideally with power pass-through so the phone charges.

## Using it

1. Start Dexium. The **Wireless DeX** card shows *Ready — waiting for your phone* and the name
   the phone will see.
2. **Once only, pair keyboard and mouse:** on the phone open Settings → Connections → Bluetooth,
   scan, tap this PC's name and confirm pairing. It reconnects by itself after that.
3. **Wireless:** on the phone, tap **DeX** in Quick settings and choose this PC.
   **Wired:** plug the phone into the HDMI adapter and capture card, pick the card in the
   **Wired DeX** card, and press *Start wired DeX*.
4. DeX opens full-screen. **Click the picture** to control DeX with your PC's mouse and
   keyboard. Press **Left Ctrl + Left Alt** to give them back to Windows.

| Key | Action |
|---|---|
| Click on the DeX picture | Capture keyboard and mouse for DeX |
| Left Ctrl + Left Alt | Release keyboard and mouse |
| F11 (while not captured) | Toggle full screen |
| Windows key / Right Ctrl / Right Alt / Caps Lock | DeX *Meta* (Search) key, configurable in Settings |

Media keys, volume keys and browser keys are forwarded as consumer-control keys. The phone
uses its own keyboard layout, because Dexium sends physical scan codes, just like a real keyboard.

## Performance and latency

Dexium does what it can on the PC side:
- **Video:** Windows decodes the Miracast stream in hardware. Dexium plays it with
  `MediaPlayer.RealTimePlayback`, which drops the playback buffer a TV-style receiver keeps.
  It also asks the phone for a resolution and bitrate that suit your display (Settings → DeX resolution / Wireless bitrate).
- **Input:** raw mouse deltas are coalesced, so every Bluetooth notification carries all the
  motion since the last one and no queue builds up. On Windows 11 22H2+ Dexium also asks for
  the fastest Bluetooth connection interval.
- **Wired:** Dexium picks a 1080p60 uncompressed (NV12/YUY2) format when the card offers one,
  so there's no MJPEG decode. It turns on the latency-first capture optimization and routes the
  card's audio through a lowest-latency `AudioGraph`.

Tips: use a 5 GHz Wi-Fi network, or none at all (Wi-Fi Direct works without a network). Keep the
phone near the PC, and update the Wi-Fi and graphics drivers. If wireless lag still bothers you,
use wired mode.

## Limitations

- **Untested on real hardware.** This code compiles against the Windows SDK and its core logic
  passes 56 unit tests. It has not yet been run end-to-end with a Galaxy phone, a Miracast-capable
  PC, or a capture card. Expect to fix issues on first contact (see
  [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md)).
- **There is no wired mode over plain USB.** DeX's native wired path is HDMI/DisplayPort, so wired
  mode needs a capture card. DeX for PC's USB protocol was removed from the phone side in One UI 7.
- **No mouse over Miracast.** The Windows Miracast receiver API forwards keyboard input but not
  the mouse, so Dexium uses Bluetooth. Without a suitable Bluetooth adapter, you get keyboard via
  Miracast only, plus whatever mouse you pair with the phone directly.
- **Some keys stay with Windows:** Alt+Tab, Ctrl+Alt+Del, Win+L and similar system shortcuts
  can't be captured by a store-style (UWP) app.
- **Picture quality and frame rate in wireless mode are the phone's choice.** Dexium only sends
  suggestions. DRM-protected video may show black, exactly as on a TV without HDCP.
- **UWP app.** Windows lets only packaged UWP apps host the Miracast receiver and render its
  video, which is why Dexium is one. It runs on .NET 9 with Native AOT.

## Building

See [docs/BUILDING.md](docs/BUILDING.md). In short:

```bash
dotnet test tests/Dexium.Core.Tests          # any OS
dotnet build src/Dexium                      # any OS: compiles against the Windows SDK projections
```

To produce an installable MSIX you need Windows with Visual Studio 2022 (17.12 or later) and the
UWP workload. CI does this in [.github/workflows/build.yml](.github/workflows/build.yml).

## Project layout

```
src/Dexium.Core/        Platform-independent logic, unit-tested on any OS
  Hid/                  HID report descriptor, scan-code→HID mapping, keyboard/mouse state, input router
  Video/                Capture-format choice, stream-setting suggestions, capture-card audio matching
  Settings/             Settings model and connection-approval policy
src/Dexium/             The Windows app (UWP on .NET 9, UI built in code)
  Wireless/             Miracast receiver host (WirelessDexReceiver, WirelessSession)
  Wired/                HDMI capture-card session (video + audio passthrough)
  Input/                Bluetooth LE HID peripheral, keyboard/mouse capture
  UI/                   Home screen, DeX session view, dialogs, AppController (orchestration)
tests/Dexium.Core.Tests xUnit tests
docs/                   Architecture, building, troubleshooting
```

## License

MIT. See [LICENSE](LICENSE). Samsung, Galaxy and DeX are trademarks of Samsung Electronics.
Dexium is an independent project, not affiliated with or endorsed by Samsung or Microsoft.
