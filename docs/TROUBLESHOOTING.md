# Troubleshooting

The PC client logs to its console and to `dexium.log` in its config folder
(`%APPDATA%\Dexium` on Windows, `~/.config/dexium` elsewhere). On the phone, run
`adb logcat -s Dexium`. For USB sessions, `dexium --usb --engine-output --engine-arg --verbose`
shows the engine's output on the PC.

## The phone doesn't find the PC

- Both must be on the same network, and some guest networks block devices from seeing each other.
  Use **Pair with a PC by its address** with the address shown in the PC's window.
- Allow Dexium in the PC's firewall: TCP 27183 and UDP 27184. Windows asks the first time.

## "Wireless DeX needs Shizuku"

Install Shizuku and start it. With Wireless debugging (Android 11+) it starts without a computer.
It needs to be started again after each reboot.

## A plain Android desktop shows instead of DeX, or nothing shows

- In the phone app, try **Settings → DeX display → Simulated secondary display**.
- Keep **Enable desktop mode on external displays** on.
- Check that DeX works with a real HDMI monitor on this phone. Some models or One UI versions
  only start DeX on physical displays.
- The PC shows a message when it connects but DeX wasn't detected. The engine log lists the
  activities on the display (`adb logcat -s Dexium`).

## USB: "the phone didn't connect"

- `adb devices` must list the phone as `device`. Accept the USB debugging prompt on the phone.
- Run with `--engine-output --engine-arg --verbose` to see why the engine stopped.

## Choppy or delayed picture

- Use 5 GHz Wi-Fi, or USB. The title bar shows frame rate, bitrate, round trip and latency.
- Lower **Settings → Frame rate** or **Video bitrate**, or the PC window size. The DeX resolution
  follows the window.
- If H.265 decodes slowly on an old PC, use `--codec h264`.
- `--vsync` removes tearing at the cost of about one frame of latency.

## No sound on the PC

- The phone must allow sound capture from the shell user (One UI does on Android 11+). The PC
  shows a message if capture failed.
- `--audio-buffer 80` helps on unsteady Wi-Fi.

## Keys are wrong

With the default keyboard mode, the phone applies its own layout to "Dexium Keyboard". Choose
the layout in the phone's **Settings → General management → Physical keyboard**. If the UHID
keyboard can't be created, the engine falls back to key events, which use a US layout.

## Settings stayed changed after a crash

The engine restores everything it changed when the session ends, even if it is killed: a watchdog
and the next session both run `/data/local/tmp/dexium-restore.sh`. To restore by hand:
`adb shell sh /data/local/tmp/dexium-restore.sh`.
