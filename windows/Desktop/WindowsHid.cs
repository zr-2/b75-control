using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Yunzii.Core;

namespace Yunzii.Desktop;

internal sealed class WindowsHid : IFeatureDevice
{
    private const uint DevicePresent = 0;
    private const uint Success = 0;
    private const uint BufferSmall = 0x1A;
    private const uint OpenExisting = 3;
    private const uint GenericReadWrite = 0xC0000000;
    private const uint ShareReadWrite = 3;
    private const int ReportBytes = 65;
    private const int CapsSuccess = 0x00110000;
    private readonly SafeFileHandle handle;

    private WindowsHid(string path, SafeFileHandle handle)
    {
        Path = path;
        this.handle = handle;
    }

    public string Path { get; }

    public static string[] FindWiredPaths()
    {
        HidD_GetHidGuid(out var guid);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var status = CM_Get_Device_Interface_List_SizeW(out var size, ref guid, null, DevicePresent);
            if (status != Success) throw new IOException($"HID enumeration failed (CONFIGRET 0x{status:X}).");
            var paths = new char[size];
            status = CM_Get_Device_Interface_ListW(ref guid, null, paths, size, DevicePresent);
            if (status == BufferSmall) continue;
            if (status != Success) throw new IOException($"HID enumeration failed (CONFIGRET 0x{status:X}).");
            return new string(paths).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Where(path => IsWiredCollection(path, "02")).ToArray();
        }
        throw new IOException("The Windows HID device list changed repeatedly. Try again.");
    }

    internal static bool IsWiredCollection(string path, string interfaceNumber)
    {
        const string prefix = @"\\?\hid#vid_3151&pid_4015&mi_";
        int end = prefix.Length + interfaceNumber.Length;
        return path.Length > end && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            path.AsSpan(prefix.Length, interfaceNumber.Length).SequenceEqual(interfaceNumber) &&
            path[end] is '#' or '&';
    }

    public static GearHub? Connect(string[] paths)
    {
        var candidates = new List<WindowsHid>();
        try
        {
            foreach (var path in paths)
            {
                var device = TryOpen(path);
                if (device is not null) candidates.Add(device);
            }
            if (candidates.Count == 0) return null;
            if (candidates.Count != 1) throw new IOException("Connect one wired B75 Pro at a time.");
            var selected = candidates[0];
            candidates.Clear();
            return new GearHub(selected);
        }
        finally
        {
            foreach (var candidate in candidates) candidate.Dispose();
        }
    }

    private static WindowsHid? TryOpen(string path)
    {
        var handle = CreateFileW(path, GenericReadWrite, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Error("Open keyboard HID collection");
            handle.Dispose();
            throw error;
        }
        try
        {
            var attrs = new HidAttributes { Size = Marshal.SizeOf<HidAttributes>() };
            if (!HidD_GetAttributes(handle, ref attrs)) throw Error("Read HID attributes");
            if (attrs.Vendor != 0x3151 || attrs.Product != 0x4015) return null;
            if (!HidD_GetPreparsedData(handle, out var data)) throw Error("Read HID report descriptor");
            try
            {
                if (HidP_GetCaps(data, out var caps) != CapsSuccess)
                    throw new IOException("Windows could not parse the keyboard report descriptor.");
                if (caps.UsagePage != 0xFFFF || caps.Usage != 2 || caps.FeatureBytes != ReportBytes) return null;
            }
            finally { HidD_FreePreparsedData(data); }

            var device = new WindowsHid(path, handle);
            handle = null!;
            return device;
        }
        finally { handle?.Dispose(); }
    }

    public void Write(byte[] payload)
    {
        var report = new byte[ReportBytes];
        payload.CopyTo(report, 1); // Windows requires the leading zero for report ID 0.
        if (!HidD_SetFeature(handle, report, ReportBytes)) throw Error("Write keyboard feature report");
    }

    public byte[] Read()
    {
        var report = new byte[ReportBytes];
        if (!HidD_GetFeature(handle, report, ReportBytes)) throw Error("Read keyboard feature report");
        if (report[0] != 0) throw new InvalidDataException("Unexpected HID report ID.");
        return report[1..];
    }

    public void Dispose() => handle.Dispose();

    private static IOException Error(string operation)
    {
        var error = new Win32Exception(Marshal.GetLastWin32Error());
        return new IOException($"{operation}. {error.Message}", error);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidAttributes
    {
        public int Size;
        public ushort Vendor;
        public ushort Product;
        public ushort Version;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct HidCaps
    {
        [FieldOffset(0)] public ushort Usage;
        [FieldOffset(2)] public ushort UsagePage;
        [FieldOffset(8)] public ushort FeatureBytes;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid guid);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid guid, string? device, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid guid, string? device, [Out] char[] buffer, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetAttributes(SafeFileHandle handle, ref HidAttributes attrs);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr data);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(IntPtr data);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr data, out HidCaps caps);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetFeature(SafeFileHandle handle, [In, Out] byte[] bytes, int length);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_SetFeature(SafeFileHandle handle, byte[] bytes, int length);
}
