# Architecture

Dexium makes Windows look like hardware a Galaxy phone already supports. The phone's
built-in DeX does all the desktop work, and Dexium only receives, displays and sends input.

## Why this design

| Option | Phone-side software? | Status |
|---|---|---|
| Samsung *DeX for PC* USB/Wi-Fi protocol | Samsung's own service | Removed from phones in One UI 7 |
| ADB + a scrcpy-style server on a virtual display (One UI 8+) | A server pushed over ADB, plus developer options | Works, but needs software on the phone |
| **Wireless DeX → Miracast receiver on the PC** | **None, built in** | **Used by Dexium** |
| **HDMI DeX → capture card** | **None, built in** | **Used by Dexium** |
| Input via Miracast UIBC | None | The Windows API exposes keyboard only, no mouse |
| **Input via Bluetooth LE HID (PC as keyboard + mouse)** | **None, standard Android HID** | **Used by Dexium** |

## Wireless DeX (Miracast)

`Wireless/WirelessDexReceiver.cs` hosts the receiver with `Windows.Media.Miracast`:

1. `MiracastReceiver.GetDefaultSettings()` → set `FriendlyName` (the name in the phone's DeX
   list), `ModelName`, and `AuthorizationMethod`, then `DisconnectAllAndApplySettingsAsync`.
2. `CreateSessionAsync(CoreApplication.GetCurrentView())` → `AllowConnectionTakeover = true`,
   `MaxSimultaneousConnections = 1` → `StartAsync()`.
3. **`ConnectionCreated`:** Dexium makes its own approval decision with `ApprovalPolicy`
   (trusted/blocked MACs are remembered per phone). In PIN mode Windows handles the WPS PIN and
   Dexium only displays it. A rejected phone is disconnected with `ConnectionNotAccepted`.
4. **`MediaSourceCreated`:** the event is deferred until the UI has attached the stream to a
   `MediaPlayer` with `RealTimePlayback = true`. Then `MiracastReceiverStreamControl`
   suggests a resolution and bitrate (`StreamSettingsAdvisor`) and sets `MuteAudio`. The cursor
   image channel is enabled. If the phone uses it, `SessionView` draws the pointer as an overlay.
5. **`Disconnected`:** back to the home screen.

Windows does the Wi-Fi Direct group formation, RTSP capability negotiation, RTP/MPEG-TS
depacketizing, HDCP and hardware H.264 decode. These are the same components behind the
built-in "Wireless Display" app, and Samsung phones already interoperate with them.

`WirelessSession.SetKeyboardBackChannel` switches on the Miracast UIBC keyboard
(`MiracastReceiverKeyboardDevice.TransmitInput`). It is only used when Bluetooth input isn't
connected, so keystrokes never arrive twice.

## Bluetooth LE keyboard and mouse (HID over GATT)

`Input/BleHidPeripheral.cs` publishes a standard HOGP device with `GattServiceProvider`:

| Service | Characteristic | Properties | Notes |
|---|---|---|---|
| HID 0x1812 | HID Information 0x2A4A | Read | bcdHID 1.11, RemoteWake and NormallyConnectable |
| | Report Map 0x2A4B | Read | `HidReportMap.GetDescriptor()` |
| | Protocol Mode 0x2A4E | Read, Write w/o response | report protocol |
| | HID Control Point 0x2A4C | Write w/o response | suspend/exit suspend |
| | Report 0x2A4D (ID 1, input) | Read, Notify | keyboard: modifiers, reserved byte, 6 keys |
| | Report 0x2A4D (ID 2, input) | Read, Notify | mouse: 5 buttons, 16-bit X/Y, wheel, AC pan |
| | Report 0x2A4D (ID 3, input) | Read, Notify | consumer control (media keys) |
| | Report 0x2A4D (ID 1, output) | Read, Write | keyboard LEDs written by the phone |
| Device Information 0x180A | PnP ID, manufacturer, model | Read | optional |
| Battery 0x180F | Battery Level | Read | optional, always 100 % |

Each Report characteristic carries a Report Reference descriptor (0x2908). HID characteristics
require encryption, so the phone's first access starts pairing and bonding. After that, the
phone reconnects by itself.

**Report pump.** Keyboard and consumer reports go through an ordered queue. Mouse motion is
*pulled* from `MouseAccumulator` only when the previous notification has completed. A 1000 Hz
mouse therefore never builds a backlog on a link that delivers one notification per connection
interval (7.5–15 ms): each notification carries all the motion since the last one. Button
transitions are queued separately, so a fast click never collapses into nothing.

**Input capture** (`Input/InputCapture.cs` and `Core/Hid/HidInputRouter.cs`). This works like a VM window:
- Clicking the DeX picture hides the Windows cursor and starts forwarding. Raw deltas come from
  `MouseDevice.MouseMoved`, so the PC's pointer acceleration doesn't stack on top of Android's.
  DeX draws its own cursor.
- Keys come from `CoreDispatcher.AcceleratorKeyActivated`, which also sees Alt and F10, as
  set-1 scan codes. `KeyMapper` maps them to HID usages, so the phone applies its own layout.
- On AltGr layouts, Windows injects a fake Left Ctrl just before Right Alt; it's retracted.
- **Left Ctrl + Left Alt** releases capture. AltGr (Left Ctrl + Right Alt) never triggers it.
- If the window loses focus, all keys and buttons are released so nothing sticks on the phone.

## Wired DeX (HDMI capture)

`Wired/CaptureCardSession.cs`:
- Opens the card with `MediaCapture` in exclusive mode and sets
  `VideoDeviceController.DesiredOptimization = LatencyThenQuality`.
- `CaptureFormatSelector` chooses the stream format. It prefers ≥ 50 fps, then up to 1080p
  resolution, then uncompressed NV12/YUY2 over MJPEG, so there's no decode step.
- Previews into a `CaptureElement`, which is the lowest-latency rendering path for capture devices.
- Audio: `CaptureDeviceMatcher` finds the card's audio input by USB container ID, falling back
  to name similarity. An `AudioGraph` with `QuantumSizeSelectionMode.LowestLatency` connects it
  straight to the speakers.

## App lifecycle

- UWP apps are suspended when minimized. Dexium requests an `ExtendedExecutionSession` so the
  receiver stays available. If Windows suspends it anyway, the receiver and Bluetooth stop
  cleanly and restart on resume.
- While DeX is showing, a `DisplayRequest` keeps the PC screen on.
- Settings live in `ApplicationData.LocalSettings`. The log is written to `LocalState\dexium.log`.

## Code map

| Path | Responsibility |
|---|---|
| `src/Dexium.Core/Hid/HidReportMap.cs` | HID descriptor, HID Information, Report Reference, PnP ID values |
| `src/Dexium.Core/Hid/KeyMapper.cs` | Windows scan code → HID keyboard or consumer usage, Meta substitution |
| `src/Dexium.Core/Hid/HidInputState.cs` | Keyboard 6KRO state, mouse accumulator, consumer state |
| `src/Dexium.Core/Hid/HidInputRouter.cs` | Capture semantics, release chord, AltGr fix, report generation |
| `src/Dexium.Core/Video/*` | Capture-format selection, stream suggestions, audio device matching |
| `src/Dexium.Core/Settings/*` | Settings model (string dictionary), approval policy |
| `src/Dexium/Wireless/*` | Miracast receiver and session |
| `src/Dexium/Wired/*` | Capture-card session |
| `src/Dexium/Input/*` | BLE HID peripheral, CoreWindow input capture |
| `src/Dexium/UI/*` | Code-built XAML UI and `AppController` orchestration |
