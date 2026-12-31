using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yunzii.Core;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
    public static bool TryParse(string value, out Rgb color)
    {
        value = value.Trim().TrimStart('#');
        if (value.Length == 6 && uint.TryParse(value, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            color = new((byte)(parsed >> 16), (byte)(parsed >> 8), (byte)parsed);
            return true;
        }

        color = default;
        return false;
    }
}

public readonly record struct KeyAction(byte Type, byte Parameter, byte Usage, byte Extra)
{
    public byte[] Bytes => [Type, Parameter, Usage, Extra];
    public static KeyAction FromBytes(ReadOnlySpan<byte> bytes) => new(bytes[0], bytes[1], bytes[2], bytes[3]);
}

public sealed record Lighting(byte Effect, byte Speed, byte Brightness, byte Direction,
    bool Rainbow, Rgb Color, bool Enabled)
{
    public const byte PerKey = 13;
    public static Lighting Default { get; } = new(1, 2, 4, 0, false, new(119, 234, 190), true);

    public void Validate()
    {
        var mode = EffectInfo.All.FirstOrDefault(mode => mode.Id == Effect);
        if (mode is null || Direction >= Math.Max(1, mode.Directions.Length) || Speed > 4 || Brightness > 4)
            throw new InvalidDataException("Lighting parameters are outside the B75 Pro range.");
    }
}

public sealed record EffectInfo(byte Id, string Name, string[] Directions)
{
    public override string ToString() => Name;

    public static EffectInfo[] All { get; } =
    [
        new(1, "Static", []), new(2, "Breathing", []), new(3, "Spectrum", []),
        new(4, "Wave", ["Right", "Left", "Down", "Up"]), new(5, "Ripple", []),
        new(6, "Stars", []), new(7, "Flow", ["Zigzag", "Spiral"]), new(8, "Key Shadow", []),
        new(9, "Layers", []), new(10, "Sine", []), new(11, "Spring", ["Outward", "Inward"]),
        new(12, "Neon", ["Right", "Left"]), new(14, "Radiant", []),
        new(15, "Loop", ["Counterclockwise", "Clockwise"]), new(16, "Color Grid", []),
        new(17, "Snowfall", []), new(18, "Meteor", []), new(19, "Silent Snow", []),
        new(Lighting.PerKey, "Per-Key", [])
    ];
}

public sealed record Settings(byte Debounce, ushort SleepBt,
    [property: JsonPropertyName("sleep_24")] ushort Sleep24, ushort DeepBt,
    [property: JsonPropertyName("deep_24")] ushort Deep24,
    bool WinLock, bool MacMode, bool AutoOs, bool SwapWasd)
{
    [JsonIgnore] public ushort[] Timers => [SleepBt, Sleep24, DeepBt, Deep24];
    [JsonIgnore] public byte Options => (byte)((WinLock ? 1 : 0) | (MacMode ? 2 : 0) | (SwapWasd ? 8 : 0));

    public void Validate()
    {
        if (Debounce is < 1 or > 10)
            throw new InvalidDataException("Debounce must be from 1 to 10.");
    }
}

public sealed record KeyboardIdentity(uint ModelId, ushort FirmwareRevision);
public sealed record KeyboardState(KeyboardIdentity Identity, byte Profile, Lighting Lighting,
    Settings Settings, KeyAction[] Base, KeyAction[] Function);

public sealed record KeyboardProfile(byte Version, uint ModelId, string Name, Lighting Lighting,
    Settings Settings, KeyAction[] Base, KeyAction[] Function, Rgb[]? PerKey, byte[][] Macros)
{
    public void Validate(uint model)
    {
        if (Version != 1 || ModelId != model || string.IsNullOrWhiteSpace(Name))
            throw new InvalidDataException("This profile belongs to a different keyboard or file version.");
        if (Base?.Length != GearHub.KeyCount || Function?.Length != GearHub.KeyCount
            || (PerKey is not null && PerKey.Length != GearHub.KeyCount)
            || Macros?.Length != GearHub.MacroCount || Macros.Any(m => m?.Length != GearHub.MacroBytes)
            || Lighting is null || Settings is null)
            throw new InvalidDataException("The profile contains incomplete lighting, keymap, or macro data.");
        Lighting.Validate();
        Settings.Validate();
    }
}

public static class ProfileFiles
{
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Yunzii B75 Pro", "Profiles");

    public static JsonSerializerOptions Format { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        IgnoreReadOnlyProperties = true,
        WriteIndented = true,
        Converters = { new ByteArrayConverter(), new RgbConverter(), new KeyActionConverter() }
    };

    public static KeyboardProfile Load(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 1_000_000) throw new InvalidDataException("Profile file is too large.");
        var profile = JsonSerializer.Deserialize<KeyboardProfile>(file, Format)
            ?? throw new InvalidDataException("The profile file is empty.");
        profile.Validate(profile.ModelId);
        return profile;
    }

    public static void Save(string path, KeyboardProfile profile)
    {
        profile.Validate(profile.ModelId);
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".yunzii-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew))
            {
                JsonSerializer.Serialize(file, profile, Format);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public static string SaveLocal(KeyboardProfile profile)
    {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, $"{FileStem(profile.Name)}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.json");
        Save(path, profile);
        return path;
    }

    public static string FileStem(string name) => "B75-" + new string(name.Take(60)
        .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());

    private sealed class ByteArrayConverter : JsonConverter<byte[]>
    {
        public override byte[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Expected numeric bytes.");
            var bytes = new List<byte>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                bytes.Add(reader.GetByte());
            if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException("Incomplete byte array.");
            return bytes.ToArray();
        }

        public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var item in value) writer.WriteNumberValue(item);
            writer.WriteEndArray();
        }
    }

    private sealed class RgbConverter : JsonConverter<Rgb>
    {
        public override Rgb Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var bytes = JsonSerializer.Deserialize<byte[]>(ref reader, options);
            if (bytes?.Length != 3) throw new JsonException("Expected three RGB bytes.");
            return new(bytes[0], bytes[1], bytes[2]);
        }

        public override void Write(Utf8JsonWriter writer, Rgb value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, new byte[] { value.R, value.G, value.B }, options);
    }

    private sealed class KeyActionConverter : JsonConverter<KeyAction>
    {
        public override KeyAction Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var bytes = JsonSerializer.Deserialize<byte[]>(ref reader, options);
            if (bytes?.Length != 4) throw new JsonException("Expected a four-byte key assignment.");
            return KeyAction.FromBytes(bytes);
        }

        public override void Write(Utf8JsonWriter writer, KeyAction value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Bytes, options);
    }
}
