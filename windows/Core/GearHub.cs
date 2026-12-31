using System.Buffers.Binary;

namespace Yunzii.Core;

public interface IFeatureDevice : IDisposable
{
    string Path { get; }
    void Write(byte[] payload);
    byte[] Read();
}

public sealed class GearHub : IDisposable
{
    public const int KeyCount = 128;
    public const int MacroCount = 50;
    public const int MacroBytes = 256;
    public const int ProfileCount = 3;
    private const byte Options = 0x06;
    private const byte Led = 0x07;
    private const byte LedOff = 0x10;
    private const int PageSize = 56;
    private static readonly Rgb[] Presets =
        [new(255, 0, 0), new(255, 128, 0), new(255, 255, 0), new(0, 255, 0),
         new(0, 255, 255), new(0, 0, 255), new(255, 0, 255)];

    private readonly IFeatureDevice device;
    private readonly bool pace;
    private long nextFlashUpload;
    private bool bulkKeys;
    public KeyboardIdentity Identity { get; }
    public string Path => device.Path;

    public GearHub(IFeatureDevice device) : this(device, pace: true) { }

    internal GearHub(IFeatureDevice device, bool pace)
    {
        this.device = device;
        this.pace = pace;
        try
        {
            uint model = BinaryPrimitives.ReadUInt32LittleEndian(Get(0x8F).AsSpan(1));
            if (model is not (1882 or 1887 or 1888))
                throw new InvalidDataException($"GearHub model {model} is outside the wired B75 Pro registry.");
            ushort firmware = BinaryPrimitives.ReadUInt16LittleEndian(Get(0x80).AsSpan(1));
            if (firmware is 0 or ushort.MaxValue) throw new InvalidDataException("Invalid keyboard firmware revision.");
            Identity = new(model, firmware);
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    public KeyboardState ReadState()
    {
        var profile = ReadProfile();
        return new(Identity, profile, ReadLighting(), ReadSettings(), ReadKeymap(profile, false), ReadKeymap(profile, true));
    }

    public byte ReadProfile()
    {
        var profile = Get(0x85)[1];
        if (profile >= ProfileCount) throw new InvalidDataException("Unknown onboard profile.");
        return profile;
    }

    public KeyboardState SetProfile(byte profile)
    {
        if (profile >= ProfileCount) throw new ArgumentOutOfRangeException(nameof(profile));
        if (ReadProfile() != profile)
        {
            Write(Packet(0x05, [profile]));
            Verify(ReadProfile() == profile, "Onboard profile");
        }

        return ReadState();
    }

    public Lighting ReadLighting()
    {
        var reply = Get(0x87);
        int flags = reply[4] & 0xF;
        var color = flags < Presets.Length && reply[1] != Lighting.PerKey
            ? Presets[flags] : new Rgb(reply[5], reply[6], reply[7]);
        if (color == new Rgb(250, 250, 250)) color = new(255, 255, 255);
        return new(reply[1], (byte)Math.Clamp(5 - reply[2], 0, 4), Math.Min(reply[3], (byte)4),
            (byte)(reply[4] >> 4), flags == 8, color, (Get(0x86)[2] & LedOff) == 0);
    }

    public Lighting SetLighting(Lighting lighting)
    {
        lighting.Validate();
        var current = ReadLighting();
        if ((lighting with { Enabled = current.Enabled }) != current)
        {
            Write(LightingPacket(lighting));
            SetBacklight(lighting.Enabled);
        }
        else if (lighting.Enabled != current.Enabled) SetBacklight(lighting.Enabled);
        var actual = ReadLighting();
        Verify(actual.Effect == lighting.Effect && actual.Enabled == lighting.Enabled, "Lighting mode");
        return actual;
    }

    public bool SetBacklight(bool enabled)
    {
        UpdateOptions(LedOff, enabled ? (byte)0 : LedOff);
        return enabled;
    }

    public Lighting UploadPattern(Rgb[] pattern, Lighting lighting)
    {
        if (pattern.Length != KeyCount) throw new InvalidDataException("Expected a color for all 128 matrix slots.");
        var mode = lighting with { Effect = Lighting.PerKey, Direction = 0, Rainbow = false };
        mode.Validate();
        var bytes = new byte[pattern.Length * 3];
        for (int slot = 0; slot < pattern.Length; slot++)
        {
            var color = pattern[slot];
            int offset = slot * 3;
            bytes[offset] = color.R;
            bytes[offset + 1] = color.G;
            bytes[offset + 2] = color.B;
        }
        Upload(bytes.Chunk(PageSize).Select((page, index) =>
            PagedPacket(0x0C, [0, 0x80, 1, (byte)index], page)));
        return SetLighting(mode);
    }

    public Settings ReadSettings()
    {
        byte flags = Get(0x86)[2];
        byte[] timers = Get(0x92);
        ushort ReadTimer(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(timers.AsSpan(offset));
        return new(Get(0x91)[2], ReadTimer(1), ReadTimer(3), ReadTimer(5), ReadTimer(7),
            (flags & 1) != 0, (flags & 2) != 0, Get(0x97)[1] == 1, (flags & 8) != 0);
    }

    public Settings SetSettings(Settings settings)
    {
        settings.Validate();
        var current = ReadSettings();
        if (current.AutoOs && !settings.AutoOs) Write(Packet(0x17, [0]));
        if (current.Debounce != settings.Debounce) Write(Packet(0x11, [0, settings.Debounce]));
        if (!current.Timers.SequenceEqual(settings.Timers))
        {
            var packet = Packet(0x12, []);
            var timers = settings.Timers;
            for (int i = 0; i < timers.Length; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(8 + i * 2), timers[i]);
            Write(packet);
        }
        byte mask = settings.AutoOs ? (byte)0x09 : (byte)0x0B;
        if (((current.Options ^ settings.Options) & mask) != 0) UpdateOptions(mask, settings.Options);
        if (!current.AutoOs && settings.AutoOs) Write(Packet(0x17, [1]));
        var actual = ReadSettings();
        Verify(actual == (settings with { MacMode = settings.AutoOs ? actual.MacMode : settings.MacMode }), "Device settings");
        return actual;
    }

    public KeyAction[] ReadKeymap(byte profile, bool function)
    {
        if (profile >= ProfileCount) throw new ArgumentOutOfRangeException(nameof(profile));
        var raw = ReadPages(function ? (byte)0x90 : (byte)0x89, profile, KeyCount * 4);
        return Enumerable.Range(0, KeyCount).Select(index => KeyAction.FromBytes(raw.AsSpan(index * 4, 4))).ToArray();
    }

    public KeyAction[] SetKey(byte profile, bool function, byte slot, KeyAction action) =>
        SetKeys(profile, function, [slot], action);

    public KeyAction[] SetKeys(byte profile, bool function, IReadOnlyCollection<byte> slots, KeyAction action)
    {
        if (slots.Count == 0 || slots.Any(slot => slot >= 126) || ReadProfile() != profile)
            throw new InvalidDataException("Select mapped keys in the active onboard profile.");
        var layer = ReadKeymap(profile, function);
        var changes = slots.Distinct().Where(slot => layer[slot] != action).ToArray();
        if (changes.Length == 0) return layer;
        foreach (var slot in changes) layer[slot] = action;
        if (changes.Length == 1 && !bulkKeys)
        {
            Write(PagedPacket(function ? (byte)0x15 : (byte)0x13, [profile, changes[0]], action.Bytes));
            if (ReadKeymap(profile, function).SequenceEqual(layer)) return layer;
            bulkKeys = true;
        }
        WriteLayer(profile, function, layer);
        return layer;
    }

    public byte[] ReadMacro(byte slot)
    {
        if (slot >= MacroCount) throw new ArgumentOutOfRangeException(nameof(slot));
        return ReadPages(0x8B, slot, MacroBytes);
    }

    public void SetMacro(byte slot, byte[] bytes)
    {
        if (bytes.Length != MacroBytes) throw new InvalidDataException("Incomplete macro slot.");
        if (ReadMacro(slot).SequenceEqual(bytes)) return;
        int pages = Math.Max(1, Array.FindLastIndex(bytes, value => value != 0) / PageSize + 1);
        Upload(bytes.Chunk(PageSize).Take(pages).Select((page, index) =>
            PagedPacket(0x16, [slot, (byte)index, PageSize, (byte)(index == pages - 1 ? 1 : 0)], page)));
        Verify(ReadMacro(slot).SequenceEqual(bytes), "Macro slot");
    }

    public KeyboardProfile Backup(string name, Rgb[]? pattern)
    {
        var state = ReadState();
        var macros = Enumerable.Range(0, MacroCount).Select(slot => ReadMacro((byte)slot)).ToArray();
        return new(1, Identity.ModelId, name, state.Lighting, state.Settings, state.Base, state.Function, pattern, macros);
    }

    public KeyboardState Restore(KeyboardProfile backup, byte targetProfile)
    {
        backup.Validate(Identity.ModelId);
        if (ReadProfile() != targetProfile) throw new InvalidDataException("The active profile changed. Refresh and try again.");
        var layers = new[] { (Function: false, Keys: backup.Base), (Function: true, Keys: backup.Function) };
        foreach (var layer in layers)
            Verify(ReadKeymap(targetProfile, layer.Function).AsSpan(126).SequenceEqual(layer.Keys.AsSpan(126)), "Reserved keymap slots");
        foreach (var layer in layers)
            if (!ReadKeymap(targetProfile, layer.Function).SequenceEqual(layer.Keys))
                WriteLayer(targetProfile, layer.Function, layer.Keys);
        for (byte slot = 0; slot < MacroCount; slot++) SetMacro(slot, backup.Macros[slot]);
        SetSettings(backup.Settings);
        if (backup.PerKey is not null) UploadPattern(backup.PerKey, backup.Lighting);
        SetLighting(backup.Lighting);
        return ReadState();
    }

    internal static byte[] Packet(byte command, ReadOnlySpan<byte> arguments, int checksumAt = 7)
    {
        byte[] result = new byte[64];
        result[0] = command;
        arguments.CopyTo(result.AsSpan(1));
        int sum = 0;
        foreach (byte value in result.AsSpan(0, checksumAt)) sum += value;
        result[checksumAt] = (byte)(255 - (sum & 255));
        return result;
    }

    internal static byte[] LightingPacket(Lighting lighting)
    {
        byte flags = lighting.Rainbow ? (byte)8 : (byte)7;
        Rgb color = lighting.Color == new Rgb(255, 255, 255) ? new(250, 250, 250) : lighting.Color;
        if (lighting.Effect == Lighting.PerKey)
        {
            flags = 0;
            color = new(0, 200, 200);
        }
        return Packet(Led, [lighting.Effect, (byte)(5 - lighting.Speed), lighting.Brightness,
            (byte)(lighting.Direction << 4 | flags), color.R, color.G, color.B], checksumAt: 8);
    }

    private static byte[] PagedPacket(byte command, ReadOnlySpan<byte> header, ReadOnlySpan<byte> data)
    {
        var packet = Packet(command, header);
        data.CopyTo(packet.AsSpan(8));
        return packet;
    }

    private byte[] Get(byte command)
    {
        var packet = Packet(command, []);
        // A zero-valued GET can legitimately retain the request's checksum and padding.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var reply = Exchange(packet);
            if (reply[0] == command) return reply;
        }
        throw new InvalidDataException($"The keyboard returned a stale reply for command 0x{command:X2}.");
    }

    private byte[] Exchange(byte[] packet)
    {
        device.Write(packet);
        Wait(30);
        return device.Read();
    }

    private void Write(byte[] packet)
    {
        device.Write(packet);
        Wait(1250);
    }

    private void Upload(IEnumerable<byte[]> pages)
    {
        Wait((int)Math.Clamp(nextFlashUpload - Environment.TickCount64, 0, 10000));
        nextFlashUpload = Environment.TickCount64 + 10000;
        foreach (var page in pages)
        {
            device.Write(page);
            Wait(100);
        }
        Wait(2000);
    }

    private void Wait(int milliseconds)
    {
        if (pace && milliseconds > 0) Thread.Sleep(milliseconds);
    }

    private void UpdateOptions(byte mask, byte value)
    {
        byte[] current = Get(0x86);
        byte options = (byte)((current[2] & ~mask) | (value & mask));
        if (options == current[2]) return;
        Write(Packet(Options, [0, options, current[3], current[4]]));
        Verify((Get(0x86)[2] & mask) == (value & mask), "Keyboard options");
    }

    private byte[] ReadPages(byte command, byte slot, int length)
    {
        var result = new byte[length];
        for (var page = 0; page < length / 64; page++)
        {
            var request = Packet(command, [slot, (byte)page]);
            var reply = Exchange(request);
            if (reply.SequenceEqual(request) || reply.All(value => value == 255))
                throw new InvalidDataException($"The keyboard did not return page {page} for 0x{command:X2}.");
            reply.CopyTo(result, page * 64);
        }
        return result;
    }

    private void WriteLayer(byte profile, bool function, KeyAction[] layer)
    {
        var bytes = layer.Take(126).SelectMany(action => action.Bytes);
        Upload(bytes.Chunk(PageSize).Select((page, index) =>
            PagedPacket(function ? (byte)0x10 : (byte)0x09, [profile, 0xF8, 1, (byte)index], page)));
        Verify(ReadKeymap(profile, function).SequenceEqual(layer), "Keymap");
    }

    private static void Verify(bool success, string name)
    {
        if (!success) throw new InvalidDataException($"{name} did not match the value read back from the keyboard.");
    }

    public void Dispose() => device.Dispose();
}
