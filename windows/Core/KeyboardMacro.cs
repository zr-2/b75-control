using System.Buffers.Binary;

namespace Yunzii.Core;

public sealed record MacroStep(byte Usage, bool Down, ushort Delay, sbyte X = 0, sbyte Y = 0)
{
    public bool IsMouseMove => Usage == 0xF9;
}

public sealed class KeyboardMacro
{
    public ushort Repeats { get; set; } = 1;
    public List<MacroStep> Steps { get; } = [];

    public byte[] Encode()
    {
        var bytes = new byte[GearHub.MacroBytes];
        if (Steps.Count == 0) return bytes;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, Math.Max((ushort)1, Repeats));
        int offset = 2;
        foreach (var step in Steps)
        {
            if (step.IsMouseMove ? step.Delay > byte.MaxValue : step.Usage is < 4 or > 0xF4)
                throw new InvalidDataException("The macro contains an unsupported event.");
            var shortDelay = !step.IsMouseMove && step.Delay is >= 1 and <= 127;
            int size = shortDelay ? 2 : 4;
            if (offset + size > bytes.Length - 4)
                throw new InvalidDataException("The macro exceeds the keyboard’s 256-byte slot.");
            bytes[offset] = step.Usage;
            if (step.IsMouseMove)
            {
                bytes[offset + 1] = (byte)step.Delay;
                bytes[offset + 2] = unchecked((byte)step.X);
                bytes[offset + 3] = unchecked((byte)step.Y);
            }
            else
            {
                bytes[offset + 1] = (byte)((step.Down ? 0x80 : 0) | (shortDelay ? step.Delay : 0));
                if (!shortDelay) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset + 2), step.Delay);
            }
            offset += size;
        }

        return bytes;
    }

    public static KeyboardMacro Decode(byte[] bytes)
    {
        if (bytes.Length != GearHub.MacroBytes) throw new InvalidDataException("Incomplete macro slot.");
        var macro = new KeyboardMacro { Repeats = Math.Max((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(bytes)) };
        int offset = 2;
        while (offset < bytes.Length && bytes[offset] != 0)
        {
            if (offset + 1 >= bytes.Length) throw new InvalidDataException("Incomplete macro event.");
            byte usage = bytes[offset];
            byte flags = bytes[offset + 1];
            int size = usage == 0xF9 || (flags & 0x7F) == 0 ? 4 : 2;
            if (offset + size > bytes.Length) throw new InvalidDataException("Incomplete macro event.");
            if (usage == 0xF9)
                macro.Steps.Add(new(usage, false, flags, unchecked((sbyte)bytes[offset + 2]), unchecked((sbyte)bytes[offset + 3])));
            else if (usage is >= 4 and <= 0xF4)
                macro.Steps.Add(new(usage, (flags & 0x80) != 0, size == 2
                    ? (ushort)(flags & 0x7F)
                    : BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 2))));
            else
                throw new InvalidDataException("Unknown onboard macro event.");
            offset += size;
        }
        if (offset >= bytes.Length) throw new InvalidDataException("Macro terminator is missing.");
        return macro;
    }
}
