# Troubleshooting

The log is in Dexium → *Show log* / *Open log folder* (`dexium.log`). Include it when reporting a problem.

## The phone doesn't list the PC under DeX

- Check that the PC can receive Miracast: `netsh wlan show drivers` should say
  `Wireless Display Supported: Yes (Graphics Driver: Yes, Wi-Fi Driver: Yes)`. If the Wi-Fi
  driver says *No*, the adapter can't do Wi-Fi Direct. Use wired mode or a different adapter.
- Install the **Wireless Display** optional feature. The *Install Wireless Display* button
  appears in the Wireless DeX card when it's missing.
- Wi-Fi must be **on**. The PC doesn't need to be connected to a network.
- *Access denied*: close the Windows **Wireless Display** (Connect) app; only one receiver can
  run at a time. If your organization manages the PC, projection may be blocked by policy.
- Restart the receiver from the Wireless DeX card, then rescan on the phone.
- Some phones only show the device list after you turn on **Smart View** once. DeX and
  Smart View use the same Miracast connection.

## DeX connects but the picture is laggy or blocky

- Use 5 GHz Wi-Fi, or disconnect the PC from 2.4 GHz networks: Wi-Fi Direct usually shares the
  channel of the network the PC is connected to.
- Lower *Wireless bitrate* to 10 or 20 Mbit/s on busy air, or raise it on a clean 5 GHz channel.
- *Wi-Fi driver isn't optimized for Miracast* means Windows itself flagged the driver; update it
  from the PC or adapter manufacturer.
- Keep *Low-latency playback* on.
- Wired mode avoids the radio entirely.

## The phone doesn't see the PC over Bluetooth / pairing fails

- The keyboard & mouse card must say *Ready to pair*. *Not supported* means the Bluetooth adapter
  can't act as a peripheral; a recent Intel or Realtek USB Bluetooth 5 dongle usually can.
- If the phone was paired with this PC before (for file transfer or Phone Link), remove the PC
  from the phone's Bluetooth list and remove the phone from Windows Bluetooth settings. Then pair
  again from the phone.
- Accept the pairing prompt on **both** devices.
- After pairing, the phone may show the PC as an input device. If DeX ignores the mouse, toggle
  the phone's Bluetooth off and on once.

## Keys do something unexpected

- The phone uses its own keyboard layout. Set it in the phone's Settings → General management →
  Physical keyboard, to match your PC keyboard.
- Windows keeps Alt+Tab, Win+L and Ctrl+Alt+Del. In DeX, use Meta (see *DeX Meta key* in Settings)
  for shortcuts instead.

## Wired: black screen

- The phone must support video output over USB-C. Try the adapter with a normal monitor first.
- Plug the capture card into a USB 3 port, and close other apps that use it (OBS, Camera, Teams).
- Allow camera and microphone access for Dexium in Settings → Privacy & security.
- Some cards need a moment after the phone starts DeX. Press *Disconnect*, then *Start wired DeX* again.
- HDCP-protected video (streaming apps) shows black through capture cards by design.
