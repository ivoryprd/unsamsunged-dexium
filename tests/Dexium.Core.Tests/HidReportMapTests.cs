using Dexium.Core.Hid;

namespace Dexium.Core.Tests;

public class HidReportMapTests
{
    /// <summary>
    /// Walks the descriptor with a minimal HID item parser and checks collections balance and
    /// that each report ID's input size matches the payload lengths the app sends.
    /// </summary>
    [Fact]
    public void Descriptor_is_well_formed_and_report_sizes_match()
    {
        var d = HidReportMap.GetDescriptor();
        int depth = 0, reportSize = 0, reportCount = 0;
        byte reportId = 0;
        var inputBits = new Dictionary<byte, int>();
        var outputBits = new Dictionary<byte, int>();

        int i = 0;
        while (i < d.Length)
        {
            byte prefix = d[i];
            int size = (prefix & 0x03) == 3 ? 4 : prefix & 0x03;
            int tag = prefix & 0xFC;
            Assert.True(i + size < d.Length, "item overruns descriptor");
            uint data = 0;
            for (int b = 0; b < size; b++) data |= (uint)d[i + 1 + b] << (8 * b);

            switch (tag)
            {
                case 0xA0: depth++; break;                                   // Collection
                case 0xC0: depth--; Assert.True(depth >= 0); break;          // End Collection
                case 0x74: reportSize = (int)data; break;                    // Report Size
                case 0x94: reportCount = (int)data; break;                   // Report Count
                case 0x84: reportId = (byte)data; break;                     // Report ID
                case 0x80: inputBits[reportId] = inputBits.GetValueOrDefault(reportId) + reportSize * reportCount; break;
                case 0x90: outputBits[reportId] = outputBits.GetValueOrDefault(reportId) + reportSize * reportCount; break;
            }
            i += 1 + size;
        }

        Assert.Equal(0, depth);
        Assert.Equal(HidReportMap.KeyboardInputLength * 8, inputBits[HidReportMap.KeyboardReportId]);
        Assert.Equal(HidReportMap.MouseInputLength * 8, inputBits[HidReportMap.MouseReportId]);
        Assert.Equal(HidReportMap.ConsumerInputLength * 8, inputBits[HidReportMap.ConsumerReportId]);
        Assert.Equal(HidReportMap.KeyboardOutputLength * 8, outputBits[HidReportMap.KeyboardReportId]);
    }

    [Fact]
    public void Descriptor_fits_in_a_single_long_attribute_read()
    {
        // GATT long reads support up to 512 bytes per attribute value.
        Assert.True(HidReportMap.GetDescriptor().Length <= 512);
    }

    [Fact]
    public void Pnp_id_is_little_endian()
    {
        Assert.Equal(new byte[] { 0x02, 0x09, 0x12, 0x70, 0xDE, 0x00, 0x01 }, HidReportMap.GetPnpId());
    }
}
