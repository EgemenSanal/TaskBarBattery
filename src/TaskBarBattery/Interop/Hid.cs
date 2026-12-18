using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TaskBarBattery.Interop;

/// <summary>
/// Standard USB HID access: report descriptor inspection and reading the battery usages defined by
/// the HID Usage Tables. No vendor-specific protocols.
/// </summary>
internal static class Hid
{
    public const string InterfaceClassGuid = "{4D1E55B2-F16F-11CF-88CB-001111000030}";

    private const int HIDP_STATUS_SUCCESS = 0x00110000;
    private const int ValueCapsSize = 72; // sizeof(HIDP_VALUE_CAPS)
    private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ_WRITE = 3, OPEN_EXISTING = 3;

    public enum ReportType { Input = 0, Output = 1, Feature = 2 }

    /// <summary>One value usage from the descriptor.</summary>
    public readonly record struct ValueUsage(ReportType Type, ushort UsagePage, ushort UsageMin, ushort UsageMax,
        byte ReportId, ushort LinkCollection, int LogicalMin, int LogicalMax);

    public sealed record Descriptor(ushort UsagePage, ushort Usage, string? Product, IReadOnlyList<ValueUsage> Values,
        int InputLength, int FeatureLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsed);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr preparsed);
    [DllImport("hid.dll")] private static extern bool HidD_GetProductString(SafeFileHandle device, byte[] buffer, uint length);
    [DllImport("hid.dll")] private static extern bool HidD_GetFeature(SafeFileHandle device, byte[] buffer, int length);
    [DllImport("hid.dll")] private static extern bool HidD_GetInputReport(SafeFileHandle device, byte[] buffer, int length);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr preparsed, byte[] caps);
    [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(ReportType type, byte[] caps, ref ushort length, IntPtr preparsed);
    [DllImport("hid.dll")] private static extern int HidP_GetUsageValue(ReportType type, ushort usagePage, ushort linkCollection,
        ushort usage, out uint value, IntPtr preparsed, byte[] report, uint reportLength);

    /// <summary>Describes an interface. Returns null if it can't be opened.</summary>
    public static Descriptor? Read(string interfacePath)
    {
        // Access 0 = query only; works even for keyboards/mice that Windows holds exclusively.
        using var handle = Open(interfacePath, 0);
        if (handle is null) return null;
        return WithPreparsed(handle, pp => Describe(handle, pp));
    }

    /// <summary>
    /// Reads a standard HID battery usage and returns 0-100, or null if the interface has none
    /// or the device doesn't answer.
    /// </summary>
    public static int? ReadBatteryPercent(string interfacePath)
    {
        using var handle = Open(interfacePath, GENERIC_READ | GENERIC_WRITE) ?? Open(interfacePath, 0);
        if (handle is null) return null;
        return WithPreparsed(handle, pp =>
        {
            var d = Describe(handle, pp);
            if (d is null) return (int?)null;

            // Feature reports first: they hold the device's current state and can always be polled.
            foreach (var v in d.Values.Where(IsBatteryUsage).OrderByDescending(v => v.Type == ReportType.Feature))
            {
                int length = v.Type == ReportType.Feature ? d.FeatureLength : d.InputLength;
                if (length <= 0) continue;
                var report = new byte[length];
                report[0] = v.ReportId;
                bool ok = v.Type == ReportType.Feature
                    ? HidD_GetFeature(handle, report, length)
                    : HidD_GetInputReport(handle, report, length);
                if (!ok) continue;

                ushort usage = BatteryUsageIn(v);
                if (HidP_GetUsageValue(v.Type, v.UsagePage, v.LinkCollection, usage, out uint raw, pp, report, (uint)length) != HIDP_STATUS_SUCCESS)
                    continue;

                int? percent = ToPercent(v, raw);
                if (percent is not null) return percent;
            }
            return null;
        });
    }

    /// <summary>
    /// Standard battery usages from the HID Usage Tables:
    /// Generic Device Controls (0x06) Battery Strength (0x20);
    /// Battery System (0x85) Relative (0x64) / Absolute (0x65) State Of Charge, both in percent.
    /// </summary>
    public static bool IsBatteryUsage(ValueUsage v) =>
        (v.UsagePage == 0x06 && v.UsageMin <= 0x20 && v.UsageMax >= 0x20) ||
        (v.UsagePage == 0x85 && v.UsageMin <= 0x65 && v.UsageMax >= 0x64);

    private static ushort BatteryUsageIn(ValueUsage v) =>
        v.UsagePage == 0x06 ? (ushort)0x20 : (v.UsageMin <= 0x64 && v.UsageMax >= 0x64 ? (ushort)0x64 : (ushort)0x65);

    private static int? ToPercent(ValueUsage v, uint raw)
    {
        int percent;
        if (v.UsagePage == 0x85)
        {
            percent = (int)raw; // State Of Charge is defined in percent
        }
        else
        {
            long min = v.LogicalMin, max = v.LogicalMax;
            if (max <= min) return null;
            percent = (int)Math.Round(((long)raw - min) * 100.0 / (max - min));
        }
        return percent is >= 0 and <= 100 ? percent : null;
    }

    // ---------------------------------------------------------------------

    private static SafeFileHandle? Open(string path, uint access)
    {
        var h = CreateFileW(path, access, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (!h.IsInvalid) return h;
        h.Dispose();
        return null;
    }

    private static T? WithPreparsed<T>(SafeFileHandle handle, Func<IntPtr, T?> body)
    {
        if (!HidD_GetPreparsedData(handle, out IntPtr pp)) return default;
        try { return body(pp); }
        finally { HidD_FreePreparsedData(pp); }
    }

    private static Descriptor? Describe(SafeFileHandle handle, IntPtr pp)
    {
        var caps = new byte[64];
        if (HidP_GetCaps(pp, caps) != HIDP_STATUS_SUCCESS) return null;
        ushort U(int index) => BitConverter.ToUInt16(caps, index * 2);

        var values = new List<ValueUsage>();
        ReadValues(pp, ReportType.Input, U(24), values);
        ReadValues(pp, ReportType.Feature, U(30), values);

        string? product = null;
        var buf = new byte[512];
        if (HidD_GetProductString(handle, buf, (uint)buf.Length))
        {
            product = System.Text.Encoding.Unicode.GetString(buf);
            int nul = product.IndexOf('\0');
            if (nul >= 0) product = product[..nul];
        }

        return new Descriptor(UsagePage: U(1), Usage: U(0), product, values, InputLength: U(2), FeatureLength: U(4));
    }

    private static void ReadValues(IntPtr pp, ReportType type, ushort count, List<ValueUsage> into)
    {
        if (count == 0) return;
        var buf = new byte[count * ValueCapsSize];
        ushort len = count;
        if (HidP_GetValueCaps(type, buf, ref len, pp) != HIDP_STATUS_SUCCESS) return;
        for (int i = 0; i < len; i++)
        {
            int o = i * ValueCapsSize;
            ushort page = BitConverter.ToUInt16(buf, o + 0);
            byte reportId = buf[o + 2];
            ushort link = BitConverter.ToUInt16(buf, o + 6);
            bool isRange = buf[o + 12] != 0;
            int logicalMin = BitConverter.ToInt32(buf, o + 40);
            int logicalMax = BitConverter.ToInt32(buf, o + 44);
            ushort uMin = BitConverter.ToUInt16(buf, o + 56);
            ushort uMax = isRange ? BitConverter.ToUInt16(buf, o + 58) : uMin;
            into.Add(new ValueUsage(type, page, uMin, uMax, reportId, link, logicalMin, logicalMax));
        }
    }
}
