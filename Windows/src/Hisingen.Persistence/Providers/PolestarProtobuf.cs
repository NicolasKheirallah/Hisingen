using System.Buffers.Binary;
using System.Text;

namespace Hisingen.Persistence.Providers;

/// <summary>
/// The few protobuf shapes Polestar's command services use, matching the macOS encoder
/// (PolestarWire.swift). Messages are written field by field; replies are decoded strictly.
/// </summary>
internal sealed class ProtoWriter
{
    private readonly MemoryStream stream = new();

    public ProtoWriter Int(int field, long value)
    {
        Varint((ulong)(field << 3));
        Varint(unchecked((ulong)value));
        return this;
    }

    public ProtoWriter Float(int field, float value)
    {
        Varint((ulong)(field << 3 | 5));
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
        stream.Write(bytes);
        return this;
    }

    public ProtoWriter String(int field, string value) => Bytes(field, Encoding.UTF8.GetBytes(value));

    public ProtoWriter Message(int field, ProtoWriter message) => Bytes(field, message.ToArray());

    public ProtoWriter Bytes(int field, byte[] value)
    {
        Varint((ulong)(field << 3 | 2));
        Varint((ulong)value.Length);
        stream.Write(value);
        return this;
    }

    /// <summary>Appends fields already encoded by another writer.</summary>
    public ProtoWriter Append(ProtoWriter other)
    {
        stream.Write(other.ToArray());
        return this;
    }

    public byte[] ToArray() => stream.ToArray();

    private void Varint(ulong value)
    {
        do
        {
            var next = (byte)(value & 0x7F);
            value >>= 7;
            stream.WriteByte(value != 0 ? (byte)(next | 0x80) : next);
        }
        while (value != 0);
    }
}

/// <summary>One decoded message level. A truncated or malformed field fails the whole message,
/// so a partial reply is never read as a command result.</summary>
internal sealed class ProtoMessage
{
    private readonly List<(int Field, int Wire, ulong Number, byte[]? Data)> fields = [];

    private ProtoMessage()
    {
    }

    public static ProtoMessage? TryParse(ReadOnlySpan<byte> data)
    {
        var message = new ProtoMessage();
        var index = 0;
        while (index < data.Length)
        {
            if (!ReadVarint(data, ref index, out var tag) || tag >> 3 is 0 or > 536_870_911)
            {
                return null;
            }

            var field = (int)(tag >> 3);
            switch (tag & 7)
            {
                case 0:
                    if (!ReadVarint(data, ref index, out var number))
                    {
                        return null;
                    }

                    message.fields.Add((field, 0, number, null));
                    break;
                case 1:
                    if (data.Length - index < 8)
                    {
                        return null;
                    }

                    message.fields.Add((field, 1, 0, data.Slice(index, 8).ToArray()));
                    index += 8;
                    break;
                case 2:
                    if (!ReadVarint(data, ref index, out var length) || length > (ulong)(data.Length - index))
                    {
                        return null;
                    }

                    message.fields.Add((field, 2, 0, data.Slice(index, (int)length).ToArray()));
                    index += (int)length;
                    break;
                case 5:
                    if (data.Length - index < 4)
                    {
                        return null;
                    }

                    message.fields.Add((field, 5, 0, data.Slice(index, 4).ToArray()));
                    index += 4;
                    break;
                default:
                    return null;
            }
        }

        return message;
    }

    public ulong? Number(int field)
    {
        foreach (var entry in fields)
        {
            if (entry.Field == field && entry.Data is null)
            {
                return entry.Number;
            }
        }

        return null;
    }

    public byte[]? Data(int field)
    {
        foreach (var entry in fields)
        {
            if (entry.Field == field && entry.Wire == 2)
            {
                return entry.Data;
            }
        }

        return null;
    }

    public IEnumerable<byte[]> RepeatedData(int field) =>
        fields.Where(entry => entry.Field == field && entry.Wire == 2).Select(entry => entry.Data).OfType<byte[]>();

    /// <summary>Every wire field in the message, in the order the payload carried them.
    /// A decoder uses this to keep the fields it does not understand visible.</summary>
    public IReadOnlyList<(int Field, int Wire, ulong Number, byte[]? Data)> Entries =>
        fields.Select(entry => (entry.Field, entry.Wire, entry.Number, entry.Data)).ToArray();

    /// <summary>A repeated varint field, whether the sender packed it or not.</summary>
    public IEnumerable<ulong> RepeatedNumbers(int field)
    {
        foreach (var entry in fields.Where(entry => entry.Field == field))
        {
            if (entry.Wire == 0)
            {
                yield return entry.Number;
            }
            else if (entry.Wire == 2 && entry.Data is { } packed)
            {
                var index = 0;
                while (index < packed.Length && ReadVarint(packed, ref index, out var value))
                {
                    yield return value;
                }
            }
        }
    }

    public double? DecimalNumber(int field)
    {
        foreach (var entry in fields)
        {
            if (entry.Field != field)
            {
                continue;
            }

            double? value = entry.Wire switch
            {
                1 => BinaryPrimitives.ReadDoubleLittleEndian(entry.Data),
                5 => BinaryPrimitives.ReadSingleLittleEndian(entry.Data),
                _ => null
            };
            if (value is { } number && double.IsFinite(number))
            {
                return number;
            }
        }

        return null;
    }

    private static bool ReadVarint(ReadOnlySpan<byte> data, ref int index, out ulong value)
    {
        value = 0;
        for (var shift = 0; index < data.Length && shift < 64; shift += 7)
        {
            var next = data[index++];
            if (shift == 63 && next > 1)
            {
                return false;
            }

            value |= (ulong)(next & 0x7F) << shift;
            if ((next & 0x80) == 0)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Keeps a wire field the current decoder does not understand visible as text. Scalars print
/// their value; a length-delimited field prints a nested wire summary when it parses, otherwise
/// its hex bytes. Nothing here guesses a meaning.
/// </summary>
internal static class ProtoRawFields
{
    public static IReadOnlyList<string> Unknown(
        ProtoMessage message, IReadOnlySet<int> known, string prefix = "Field")
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(known);
        return message.Entries
            .Where(entry => !known.Contains(entry.Field))
            .Select(entry => $"{prefix} {entry.Field}: {Describe(entry.Wire, entry.Number, entry.Data)}")
            .ToArray();
    }

    private static string Describe(int wire, ulong number, byte[]? data) => wire switch
    {
        0 => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        1 when data is { Length: 8 } => BinaryPrimitives.ReadDoubleLittleEndian(data)
            .ToString("0.######", System.Globalization.CultureInfo.InvariantCulture),
        5 when data is { Length: 4 } => BinaryPrimitives.ReadSingleLittleEndian(data)
            .ToString("0.######", System.Globalization.CultureInfo.InvariantCulture),
        2 when data is { Length: > 0 } bytes => Nested(bytes),
        _ => data is { Length: > 0 } bytes ? Convert.ToHexString(bytes) : string.Empty
    };

    private static string Nested(byte[] bytes)
    {
        if (ProtoMessage.TryParse(bytes) is not { } nested)
        {
            return Convert.ToHexString(bytes);
        }

        var summary = nested.Entries
            .Take(8)
            .Select(entry => $"{entry.Field}: {Describe(entry.Wire, entry.Number, entry.Data)}")
            .ToArray();
        return summary.Length > 0 ? "{" + string.Join(", ", summary) + "}" : Convert.ToHexString(bytes);
    }
}
