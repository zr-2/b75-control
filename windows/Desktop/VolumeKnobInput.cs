using System.Runtime.InteropServices;
using System.Text;

namespace Yunzii.Desktop;

internal sealed class VolumeKnobInput : IDisposable
{
    public const int Input = 0x00FF;
    public const int DeviceChange = 0x00FE;
    private const int BufferBytes = 4096;
    private const uint InputData = 0x10000003;
    private const uint DeviceName = 0x20000007;
    private const uint PreparsedData = 0x20000005;
    private const uint Remove = 0x0001;
    private const uint InputSink = 0x0100;
    private const uint DeviceNotify = 0x2000;
    private const ushort ConsumerPage = 0x0C;
    private const uint HidType = 2;
    private const int HidSuccess = 0x00110000;
    private static readonly uint HeaderBytes = (uint)(8 + 2 * IntPtr.Size);
    private readonly Dictionary<IntPtr, Device?> devices = [];
    private readonly ushort[] usages = new ushort[64];
    private readonly Action<int> turn;
    private IntPtr buffer;

    public VolumeKnobInput(IntPtr window, Action<int> turn)
    {
        this.turn = turn;
        if (Register(InputSink | DeviceNotify, window)) buffer = Marshal.AllocHGlobal(BufferBytes);
    }

    public void Read(IntPtr input)
    {
        if (buffer == IntPtr.Zero) return;
        uint size = BufferBytes;
        uint bytes = GetRawInputData(input, InputData, buffer, ref size, HeaderBytes);
        int payload = (int)HeaderBytes + 2 * sizeof(uint);
        if (bytes <= payload || bytes > BufferBytes || Marshal.ReadInt32(buffer) != HidType) return;
        var handle = Marshal.ReadIntPtr(buffer, 8);
        if (!devices.TryGetValue(handle, out var device))
            devices.Add(handle, device = FindDevice(handle));
        if (device is null) return;

        int reportBytes = Marshal.ReadInt32(buffer, (int)HeaderBytes);
        int reports = Marshal.ReadInt32(buffer, (int)HeaderBytes + sizeof(uint));
        if (reportBytes <= 0 || reports <= 0 || reports > (bytes - payload) / reportBytes) return;
        int detents = 0;
        for (int i = 0; i < reports; i++)
        {
            uint count = (uint)usages.Length;
            var report = IntPtr.Add(buffer, payload + i * reportBytes);
            if (HidP_GetUsages(0, ConsumerPage, 0, usages, ref count, device.Descriptor, report, (uint)reportBytes) != HidSuccess)
                continue;
            var active = usages.AsSpan(0, (int)count);
            bool up = active.Contains((ushort)0xE9);
            bool down = active.Contains((ushort)0xEA);
            if (up && !device.Up) detents++;
            if (down && !device.Down) detents--;
            device.Up = up;
            device.Down = down;
        }
        if (detents != 0) turn(detents);
    }

    public void Forget(IntPtr handle)
    {
        if (devices.Remove(handle, out var device) && device is not null)
            Marshal.FreeHGlobal(device.Descriptor);
    }

    public void Dispose()
    {
        if (buffer == IntPtr.Zero) return;
        Register(Remove, IntPtr.Zero);
        foreach (var device in devices.Values)
            if (device is not null) Marshal.FreeHGlobal(device.Descriptor);
        devices.Clear();
        Marshal.FreeHGlobal(buffer);
        buffer = IntPtr.Zero;
    }

    private static Device? FindDevice(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        uint size = 0;
        if (GetRawInputDeviceInfo(handle, DeviceName, IntPtr.Zero, ref size) != 0 || size == 0) return null;
        var name = new StringBuilder((int)size);
        if (GetRawInputDeviceName(handle, DeviceName, name, ref size) == uint.MaxValue ||
            !WindowsHid.IsWiredCollection(name.ToString(), "01")) return null;

        size = 0;
        if (GetRawInputDeviceInfo(handle, PreparsedData, IntPtr.Zero, ref size) != 0 || size == 0) return null;
        var descriptor = Marshal.AllocHGlobal((int)size);
        if (GetRawInputDeviceInfo(handle, PreparsedData, descriptor, ref size) == size) return new Device(descriptor);
        Marshal.FreeHGlobal(descriptor);
        return null;
    }

    private static bool Register(uint flags, IntPtr window) => RegisterRawInputDevices(
        [new Registration { Page = ConsumerPage, Usage = 1, Flags = flags, Window = window }],
        1, (uint)Marshal.SizeOf<Registration>());

    private sealed class Device(IntPtr descriptor)
    {
        public IntPtr Descriptor { get; } = descriptor;
        public bool Up { get; set; }
        public bool Down { get; set; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Registration
    {
        public ushort Page;
        public ushort Usage;
        public uint Flags;
        public IntPtr Window;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(Registration[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", ExactSpelling = true)]
    private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint GetRawInputDeviceName(IntPtr device, uint command, StringBuilder data, ref uint size);

    [DllImport("hid.dll")]
    private static extern int HidP_GetUsages(int reportType, ushort page, ushort collection, [Out] ushort[] usages,
        ref uint count, IntPtr descriptor, IntPtr report, uint reportBytes);
}
