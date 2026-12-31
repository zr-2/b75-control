using System.Buffers.Binary;
using System.Text.Json;
using Yunzii.Core;

Check(GearHub.Packet(0x8F, []).Take(8).SequenceEqual(new byte[] { 0x8F, 0, 0, 0, 0, 0, 0, 0x70 }),
    "Identify request checksum");
var green = Lighting.Default with { Speed = 0, Color = new(48, 150, 86) };
Check(GearHub.LightingPacket(green).Take(9).SequenceEqual(new byte[] { 7, 1, 5, 4, 7, 48, 150, 86, 203 }),
    "Verified RGB packet");

using var transport = new TestDevice();
using var keyboard = new GearHub(transport, pace: false);
var initial = keyboard.ReadState();
Check(initial.Identity == new KeyboardIdentity(1882, 0x0103), "Recognized model and firmware");
Check(initial.Lighting.Color == new Rgb(21, 73, 229) && initial.Lighting.Enabled, "Original lighting");
Check(keyboard.SetLighting(green with { Enabled = false }) == (green with { Enabled = false }), "Lighting with backlight off");
Check(transport.Options == 0x50, "Backlight update preserves flags");
Check(keyboard.SetLighting(initial.Lighting) == initial.Lighting, "RGB restore");

var requested = initial.Settings with { Debounce = 2, Deep24 = 1350, AutoOs = false, MacMode = true, WinLock = true };
Check(keyboard.SetSettings(requested) == requested && transport.Options == 0x43, "Settings and preserved flags");
var key = new KeyAction(0, 0, 115, 0);
Check(keyboard.SetKey(0, false, 85, key)[85] == key, "Base key readback with bulk fallback");
Check(keyboard.SetKey(0, true, 85, key)[85] == key, "Fn layer write");
var writesBeforeBatch = transport.LayerCommits;
var batch = keyboard.SetKeys(0, false, [8, 9, 9, 10], key);
Check(batch[8] == key && batch[9] == key && batch[10] == key && batch[11] == default && batch[85] == key,
    "Batch updates only the selected matrix slots");
Check(transport.LayerCommits == writesBeforeBatch + 1, "Batch makes one keymap upload");
keyboard.SetKeys(0, false, [8, 9, 10], key);
Check(transport.LayerCommits == writesBeforeBatch + 1, "Identical batch skips flash writes");
try
{
    keyboard.SetKeys(0, false, [66, 127], key);
    throw new Exception("Expected rejection of reserved slot.");
}
catch (InvalidDataException) { }
Check(keyboard.ReadKeymap(0, false)[66] == default && transport.LayerCommits == writesBeforeBatch + 1,
    "Reserved slot fails before writing any member of the batch");

var macro = new KeyboardMacro { Repeats = 2 };
macro.Steps.AddRange([new(4, true, 0), new(4, false, 127), new(0xF9, false, 90, -5, 2), new(5, true, 400)]);
var raw = macro.Encode();
Check(KeyboardMacro.Decode(raw).Steps.SequenceEqual(macro.Steps), "Macro short and extended delays");
keyboard.SetMacro(49, raw);
Check(keyboard.ReadMacro(49).SequenceEqual(raw), "Macro slot upload");
var pattern = new Rgb[GearHub.KeyCount];
pattern[4] = new(98, 226, 147);
pattern[18] = new(17, 34, 51);
pattern[^1] = new(68, 85, 102);
Check(keyboard.UploadPattern(pattern, initial.Lighting).Effect == Lighting.PerKey, "Per-key upload selects the per-key mode");
Check(transport.PatternBytes.SequenceEqual(pattern.SelectMany(color => new[] { color.R, color.G, color.B })),
    "Per-key upload preserves RGB channel order across packet boundaries");
var originalPatternLighting = keyboard.ReadLighting();
var writesBeforePower = transport.OptionsWrites;
var effectsBeforePower = transport.LightingWrites;
Check(!keyboard.SetBacklight(false) && keyboard.ReadLighting() == (originalPatternLighting with { Enabled = false }),
    "Backlight switches off without changing the per-key effect or parameters");
Check(!keyboard.SetBacklight(false) && transport.OptionsWrites == writesBeforePower + 1,
    "Setting the current backlight power skips a redundant write");
Check(keyboard.SetBacklight(true) && keyboard.ReadLighting() == originalPatternLighting &&
      transport.Options == 0x43 && transport.LightingWrites == effectsBeforePower,
    "Backlight switches on without an effect write or changes to other flags");

var backup = keyboard.Backup("Compatible profile", pattern);
var json = JsonSerializer.Serialize(backup, ProfileFiles.Format);
using var document = JsonDocument.Parse(json);
Check(document.RootElement.GetProperty("settings").GetProperty("deep_24").GetUInt16() == 1350, "Original JSON field names");
Check(!document.RootElement.GetProperty("settings").TryGetProperty("timers", out _), "Derived wire fields stay out of JSON");
Check(document.RootElement.GetProperty("macros")[49].ValueKind == JsonValueKind.Array &&
      document.RootElement.GetProperty("base")[85][2].GetByte() == 115 &&
      document.RootElement.GetProperty("per_key")[4][0].GetByte() == 98, "Original numeric byte arrays");
var decoded = JsonSerializer.Deserialize<KeyboardProfile>(json, ProfileFiles.Format)!;
decoded.Validate(1882);
Check(decoded.Macros[49].SequenceEqual(raw) && decoded.Base[85] == key, "Profile round-trip");
try
{
    keyboard.Restore(decoded with { ModelId = 1887 }, 0);
    throw new Exception("Expected cross-model restore rejection.");
}
catch (InvalidDataException) { }
var restored = keyboard.Restore(decoded, 0);
Check(restored.Base[85] == key && restored.Function[85] == key && restored.Settings == requested, "Full profile restore");
Console.WriteLine("Passed HID packet, lighting, settings, keymap, macro, and JSON compatibility checks.");

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception($"Check failed: {name}");
    Console.WriteLine($"PASS {name}");
}

sealed class TestDevice : IFeatureDevice
{
    private readonly byte[][] macros = Enumerable.Range(0, 50).Select(_ => new byte[256]).ToArray();
    private readonly byte[][] layers = [new byte[512], new byte[512]];
    private readonly ushort[] sleep = [120, 120, 1680, 1680];
    private byte[] light = [1, 5, 4, 7, 21, 73, 229];
    private byte profile;
    private byte debounce = 1;
    private byte autoOs = 1;
    private byte[] request = [];
    public string Path => "test";
    public byte Options { get; private set; } = 0x40;
    public int LayerCommits { get; private set; }
    public int OptionsWrites { get; private set; }
    public int LightingWrites { get; private set; }
    public byte[] PatternBytes { get; } = new byte[GearHub.KeyCount * 3];

    public void Write(byte[] payload)
    {
        int offset = payload[0] == 7 ? 8 : 7;
        int expected = 255 - (payload.Take(offset).Sum(value => value) & 255);
        if (payload[offset] != expected) throw new Exception("Invalid wire checksum.");
        request = payload;
        switch (payload[0])
        {
            case 0x05: profile = payload[1]; break;
            case 0x06: Options = payload[2]; OptionsWrites++; break;
            case 0x07: light = payload[1..8]; LightingWrites++; break;
            case 0x09 or 0x10:
                payload.AsSpan(8, 56).CopyTo(layers[payload[0] == 9 ? 0 : 1].AsSpan(payload[4] * 56));
                if (payload[4] == 8) LayerCommits++;
                break;
            case 0x11: debounce = payload[2]; break;
            case 0x0C:
                int start = payload[4] * 56;
                payload.AsSpan(8, Math.Min(56, PatternBytes.Length - start)).CopyTo(PatternBytes.AsSpan(start));
                break;
            case 0x12:
                for (int i = 0; i < sleep.Length; i++) sleep[i] = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(8 + 2 * i));
                break;
            case 0x16:
                byte[] macro = macros[payload[1]];
                int page = payload[2] * 56;
                if (page == 0) Array.Clear(macro);
                payload.AsSpan(8, Math.Min(56, macro.Length - page)).CopyTo(macro.AsSpan(page));
                break;
            case 0x17: autoOs = payload[1]; break;
        }
    }

    public byte[] Read()
    {
        var reply = new byte[64];
        reply[0] = request[0];
        switch (request[0])
        {
            case 0x8F: BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(1), 1882); break;
            case 0x80: BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1), 0x0103); break;
            case 0x85: reply[1] = profile; break;
            case 0x86: reply[2] = Options; break;
            case 0x87: light.CopyTo(reply, 1); break;
            case 0x89: return layers[0].AsSpan(request[2] * 64, 64).ToArray();
            case 0x90: return layers[1].AsSpan(request[2] * 64, 64).ToArray();
            case 0x8B: return macros[request[1]].AsSpan(request[2] * 64, 64).ToArray();
            case 0x91: reply[2] = debounce; break;
            case 0x92:
                for (int i = 0; i < sleep.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1 + 2 * i), sleep[i]);
                break;
            case 0x97: reply[1] = autoOs; break;
        }
        return reply;
    }

    public void Dispose() { }
}
