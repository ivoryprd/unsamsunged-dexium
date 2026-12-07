namespace Dexium.Core.Hid;

/// <summary>
/// The HID report descriptor ("Report Map" in HID-over-GATT terms) that the PC exposes
/// to the phone. It describes three top-level collections, each with its own report ID:
/// <list type="bullet">
/// <item><description>ID 1 – boot-compatible keyboard (8-byte input, 1-byte LED output)</description></item>
/// <item><description>ID 2 – 5-button relative mouse with 16-bit X/Y, vertical wheel and horizontal pan</description></item>
/// <item><description>ID 3 – consumer control (media / browser keys), one 16-bit usage</description></item>
/// </list>
/// Android's HID stack (hid-generic via uhid, used by the Bluetooth HOGP host) handles
/// all of these natively, so Samsung DeX treats the PC exactly like a Bluetooth keyboard
/// and mouse — no software is needed on the phone.
/// </summary>
public static class HidReportMap
{
    public const byte KeyboardReportId = 1;
    public const byte MouseReportId = 2;
    public const byte ConsumerReportId = 3;

    /// <summary>Length of the keyboard input report payload (without report ID).</summary>
    public const int KeyboardInputLength = 8;
    /// <summary>Length of the mouse input report payload (without report ID).</summary>
    public const int MouseInputLength = 7;
    /// <summary>Length of the consumer-control input report payload (without report ID).</summary>
    public const int ConsumerInputLength = 2;
    /// <summary>Length of the keyboard LED output report payload (without report ID).</summary>
    public const int KeyboardOutputLength = 1;

    private static readonly byte[] Descriptor =
    [
        // ---------------- Keyboard (report ID 1) ----------------
        0x05, 0x01,       // Usage Page (Generic Desktop)
        0x09, 0x06,       // Usage (Keyboard)
        0xA1, 0x01,       // Collection (Application)
        0x85, KeyboardReportId, // Report ID (1)
        0x05, 0x07,       //   Usage Page (Keyboard/Keypad)
        0x19, 0xE0,       //   Usage Minimum (Left Control)
        0x29, 0xE7,       //   Usage Maximum (Right GUI)
        0x15, 0x00,       //   Logical Minimum (0)
        0x25, 0x01,       //   Logical Maximum (1)
        0x75, 0x01,       //   Report Size (1)
        0x95, 0x08,       //   Report Count (8)
        0x81, 0x02,       //   Input (Data, Variable, Absolute)  ; modifier bits
        0x95, 0x01,       //   Report Count (1)
        0x75, 0x08,       //   Report Size (8)
        0x81, 0x01,       //   Input (Constant)                  ; reserved byte
        0x95, 0x05,       //   Report Count (5)
        0x75, 0x01,       //   Report Size (1)
        0x05, 0x08,       //   Usage Page (LEDs)
        0x19, 0x01,       //   Usage Minimum (Num Lock)
        0x29, 0x05,       //   Usage Maximum (Kana)
        0x91, 0x02,       //   Output (Data, Variable, Absolute)  ; LED bits
        0x95, 0x01,       //   Report Count (1)
        0x75, 0x03,       //   Report Size (3)
        0x91, 0x01,       //   Output (Constant)                  ; LED padding
        0x95, 0x06,       //   Report Count (6)
        0x75, 0x08,       //   Report Size (8)
        0x15, 0x00,       //   Logical Minimum (0)
        0x26, 0xFF, 0x00, //   Logical Maximum (255)
        0x05, 0x07,       //   Usage Page (Keyboard/Keypad)
        0x19, 0x00,       //   Usage Minimum (0)
        0x2A, 0xFF, 0x00, //   Usage Maximum (255)
        0x81, 0x00,       //   Input (Data, Array, Absolute)      ; 6 key slots
        0xC0,             // End Collection

        // ---------------- Mouse (report ID 2) ----------------
        0x05, 0x01,       // Usage Page (Generic Desktop)
        0x09, 0x02,       // Usage (Mouse)
        0xA1, 0x01,       // Collection (Application)
        0x85, MouseReportId, // Report ID (2)
        0x09, 0x01,       //   Usage (Pointer)
        0xA1, 0x00,       //   Collection (Physical)
        0x05, 0x09,       //     Usage Page (Button)
        0x19, 0x01,       //     Usage Minimum (Button 1)
        0x29, 0x05,       //     Usage Maximum (Button 5)
        0x15, 0x00,       //     Logical Minimum (0)
        0x25, 0x01,       //     Logical Maximum (1)
        0x95, 0x05,       //     Report Count (5)
        0x75, 0x01,       //     Report Size (1)
        0x81, 0x02,       //     Input (Data, Variable, Absolute)  ; buttons
        0x95, 0x01,       //     Report Count (1)
        0x75, 0x03,       //     Report Size (3)
        0x81, 0x01,       //     Input (Constant)                  ; padding
        0x05, 0x01,       //     Usage Page (Generic Desktop)
        0x09, 0x30,       //     Usage (X)
        0x09, 0x31,       //     Usage (Y)
        0x16, 0x01, 0x80, //     Logical Minimum (-32767)
        0x26, 0xFF, 0x7F, //     Logical Maximum (32767)
        0x75, 0x10,       //     Report Size (16)
        0x95, 0x02,       //     Report Count (2)
        0x81, 0x06,       //     Input (Data, Variable, Relative)  ; X, Y
        0x09, 0x38,       //     Usage (Wheel)
        0x15, 0x81,       //     Logical Minimum (-127)
        0x25, 0x7F,       //     Logical Maximum (127)
        0x75, 0x08,       //     Report Size (8)
        0x95, 0x01,       //     Report Count (1)
        0x81, 0x06,       //     Input (Data, Variable, Relative)  ; wheel
        0x05, 0x0C,       //     Usage Page (Consumer)
        0x0A, 0x38, 0x02, //     Usage (AC Pan)
        0x15, 0x81,       //     Logical Minimum (-127)
        0x25, 0x7F,       //     Logical Maximum (127)
        0x75, 0x08,       //     Report Size (8)
        0x95, 0x01,       //     Report Count (1)
        0x81, 0x06,       //     Input (Data, Variable, Relative)  ; horizontal scroll
        0xC0,             //   End Collection
        0xC0,             // End Collection

        // ---------------- Consumer control (report ID 3) ----------------
        0x05, 0x0C,       // Usage Page (Consumer)
        0x09, 0x01,       // Usage (Consumer Control)
        0xA1, 0x01,       // Collection (Application)
        0x85, ConsumerReportId, // Report ID (3)
        0x15, 0x00,       //   Logical Minimum (0)
        0x26, 0xFF, 0x03, //   Logical Maximum (1023)
        0x19, 0x00,       //   Usage Minimum (0)
        0x2A, 0xFF, 0x03, //   Usage Maximum (1023)
        0x75, 0x10,       //   Report Size (16)
        0x95, 0x01,       //   Report Count (1)
        0x81, 0x00,       //   Input (Data, Array, Absolute)
        0xC0,             // End Collection
    ];

    /// <summary>Returns a copy of the report descriptor bytes.</summary>
    public static byte[] GetDescriptor() => (byte[])Descriptor.Clone();

    /// <summary>
    /// HID Information characteristic value (0x2A4A): bcdHID 1.11, country code 0,
    /// flags = RemoteWake | NormallyConnectable.
    /// </summary>
    public static byte[] GetHidInformation() => [0x11, 0x01, 0x00, 0x03];

    /// <summary>Report Reference descriptor (0x2908) value: report ID + report type.</summary>
    public static byte[] GetReportReference(byte reportId, HidReportType type) => [reportId, (byte)type];

    /// <summary>
    /// PnP ID characteristic value (0x2A50) for the Device Information service.
    /// Vendor ID source 0x02 = USB-IF. The VID/PID pair below is the generic
    /// "pid.codes" test range and just needs to be stable.
    /// </summary>
    public static byte[] GetPnpId(ushort vendorId = 0x1209, ushort productId = 0xDE70, ushort version = 0x0100) =>
    [
        0x02,
        (byte)(vendorId & 0xFF), (byte)(vendorId >> 8),
        (byte)(productId & 0xFF), (byte)(productId >> 8),
        (byte)(version & 0xFF), (byte)(version >> 8),
    ];
}

/// <summary>HID report types as used by the HOGP Report Reference descriptor.</summary>
public enum HidReportType : byte
{
    Input = 1,
    Output = 2,
    Feature = 3,
}
