using System.Text;

namespace SkeinLink.Core.Protocol;

public sealed class CborException : Exception
{
    public CborException(string message) : base(message) { }
}

public abstract record CborValue
{
    public sealed record Map(IReadOnlyList<KeyValuePair<string, CborValue>> Entries) : CborValue;
    public sealed record Array(IReadOnlyList<CborValue> Elements) : CborValue;
    public sealed record Text(string Value) : CborValue;
    public sealed record Bytes(byte[] Value) : CborValue;
    public sealed record Uint(ulong Value) : CborValue;
    public sealed record Negative(ulong Argument) : CborValue;
    public sealed record Bool(bool Value) : CborValue;
    public sealed record Null : CborValue
    {
        public static readonly Null Instance = new();
    }

    public static CborValue Signed(long value)
    {
        if (value >= 0)
        {
            return new Uint((ulong)value);
        }

        return new Negative((ulong)(-(value + 1)));
    }

    public ulong? AsUint() => this is Uint u ? u.Value : null;

    public long? AsInt64() => this switch
    {
        Uint u when u.Value <= long.MaxValue => (long)u.Value,
        Negative n when n.Argument <= long.MaxValue => -1L - (long)n.Argument,
        _ => null
    };

    public string? AsText() => this is Text t ? t.Value : null;
    public byte[]? AsBytes() => this is Bytes b ? b.Value : null;
    public bool? AsBool() => this is Bool b ? b.Value : null;
    public IReadOnlyList<CborValue>? AsArray() => this is Array a ? a.Elements : null;
    public IReadOnlyList<KeyValuePair<string, CborValue>>? AsMap() => this is Map m ? m.Entries : null;

    public CborValue? Field(string key)
    {
        if (this is not Map m) return null;
        for (int i = 0; i < m.Entries.Count; i++)
        {
            if (m.Entries[i].Key == key) return m.Entries[i].Value;
        }
        return null;
    }

    public static Map MakeMap(params (string Key, CborValue Value)[] entries)
    {
        var list = new KeyValuePair<string, CborValue>[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            list[i] = new KeyValuePair<string, CborValue>(entries[i].Key, entries[i].Value);
        }
        return new Map(list);
    }

    public static Map MakeMap(IEnumerable<(string Key, CborValue Value)> entries)
    {
        var list = new List<KeyValuePair<string, CborValue>>();
        foreach (var (key, value) in entries)
        {
            list.Add(new KeyValuePair<string, CborValue>(key, value));
        }
        return new Map(list);
    }
}

public static class Cbor
{
    private const int MaxDepth = 64;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static byte[] Encode(CborValue value)
    {
        using var stream = new MemoryStream();
        Write(value, stream);
        return stream.ToArray();
    }

    private static void Write(CborValue value, MemoryStream output)
    {
        switch (value)
        {
            case CborValue.Map map:
                output.WriteByte(0xBF);
                foreach (var entry in map.Entries)
                {
                    WriteTextString(entry.Key, output);
                    Write(entry.Value, output);
                }
                output.WriteByte(0xFF);
                break;

            case CborValue.Array array:
                output.WriteByte(0x9F);
                foreach (var element in array.Elements)
                {
                    Write(element, output);
                }
                output.WriteByte(0xFF);
                break;

            case CborValue.Text text:
                WriteTextString(text.Value, output);
                break;

            case CborValue.Bytes bytes:
                WriteUnsigned(2, (ulong)bytes.Value.Length, output);
                output.Write(bytes.Value, 0, bytes.Value.Length);
                break;

            case CborValue.Uint u:
                WriteUnsigned(0, u.Value, output);
                break;

            case CborValue.Negative n:
                WriteUnsigned(1, n.Argument, output);
                break;

            case CborValue.Bool b:
                output.WriteByte(b.Value ? (byte)0xF5 : (byte)0xF4);
                break;

            case CborValue.Null:
                output.WriteByte(0xF6);
                break;

            default:
                throw new CborException($"Unsupported CBOR value type: {value.GetType().Name}");
        }
    }

    private static void WriteTextString(string text, MemoryStream output)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        WriteUnsigned(3, (ulong)utf8.Length, output);
        output.Write(utf8, 0, utf8.Length);
    }

    private static void WriteUnsigned(byte majorType, ulong value, MemoryStream output)
    {
        byte prefix = (byte)(majorType << 5);
        if (value <= 23)
        {
            output.WriteByte((byte)(prefix | (byte)value));
        }
        else if (value <= 0xFF)
        {
            output.WriteByte((byte)(prefix | 24));
            output.WriteByte((byte)value);
        }
        else if (value <= 0xFFFF)
        {
            output.WriteByte((byte)(prefix | 25));
            output.WriteByte((byte)((value >> 8) & 0xFF));
            output.WriteByte((byte)(value & 0xFF));
        }
        else if (value <= 0xFFFF_FFFF)
        {
            output.WriteByte((byte)(prefix | 26));
            output.WriteByte((byte)((value >> 24) & 0xFF));
            output.WriteByte((byte)((value >> 16) & 0xFF));
            output.WriteByte((byte)((value >> 8) & 0xFF));
            output.WriteByte((byte)(value & 0xFF));
        }
        else
        {
            output.WriteByte((byte)(prefix | 27));
            for (int shift = 56; shift >= 0; shift -= 8)
            {
                output.WriteByte((byte)((value >> shift) & 0xFF));
            }
        }
    }

    public static CborValue Decode(ReadOnlySpan<byte> data)
    {
        var cursor = new Cursor(data);
        var value = DecodeValue(ref cursor, depth: 0);
        if (!cursor.IsAtEnd)
        {
            throw new CborException("Trailing bytes after top-level CBOR value.");
        }
        return value;
    }

    private ref struct Cursor
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _index;

        public Cursor(ReadOnlySpan<byte> data)
        {
            _data = data;
            _index = 0;
        }

        public bool IsAtEnd => _index == _data.Length;

        public byte PeekByte()
        {
            if (_index >= _data.Length) throw new CborException("Unexpected end of CBOR data.");
            return _data[_index];
        }

        public byte ReadByte()
        {
            if (_index >= _data.Length) throw new CborException("Unexpected end of CBOR data.");
            return _data[_index++];
        }

        public ReadOnlySpan<byte> ReadBytes(int count)
        {
            if (count < 0 || _data.Length - _index < count)
            {
                throw new CborException("Unexpected end of CBOR data.");
            }
            var slice = _data.Slice(_index, count);
            _index += count;
            return slice;
        }
    }

    private static CborValue DecodeValue(ref Cursor cursor, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new CborException("CBOR nesting depth exceeded.");
        }

        byte initial = cursor.ReadByte();
        byte majorType = (byte)(initial >> 5);
        byte additionalInfo = (byte)(initial & 0x1F);

        switch (majorType)
        {
            case 0:
                return new CborValue.Uint(ReadUnsignedTail(additionalInfo, ref cursor));

            case 1:
                return new CborValue.Negative(ReadUnsignedTail(additionalInfo, ref cursor));

            case 2:
            {
                ulong len = ReadUnsignedTail(additionalInfo, ref cursor);
                if (len > int.MaxValue) throw new CborException("Byte string length exceeds platform limits.");
                return new CborValue.Bytes(cursor.ReadBytes((int)len).ToArray());
            }

            case 3:
            {
                ulong len = ReadUnsignedTail(additionalInfo, ref cursor);
                if (len > int.MaxValue) throw new CborException("Text string length exceeds platform limits.");
                var bytes = cursor.ReadBytes((int)len);
                try
                {
                    return new CborValue.Text(StrictUtf8.GetString(bytes));
                }
                catch (DecoderFallbackException)
                {
                    throw new CborException("Text string is not valid UTF-8.");
                }
            }

            case 4:
            {
                if (additionalInfo != 31) throw new CborException($"Unsupported definite-length CBOR array (major type {majorType}).");
                var elements = new List<CborValue>();
                while (cursor.PeekByte() != 0xFF)
                {
                    elements.Add(DecodeValue(ref cursor, depth + 1));
                }
                cursor.ReadByte();
                return new CborValue.Array(elements);
            }

            case 5:
            {
                if (additionalInfo != 31) throw new CborException($"Unsupported definite-length CBOR map (major type {majorType}).");
                var entries = new List<KeyValuePair<string, CborValue>>();
                var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                while (cursor.PeekByte() != 0xFF)
                {
                    var keyValue = DecodeValue(ref cursor, depth + 1);
                    if (keyValue is not CborValue.Text key)
                    {
                        throw new CborException("CBOR map key is not a text string.");
                    }
                    if (!seenKeys.Add(key.Value))
                    {
                        throw new CborException($"Duplicate CBOR map key: {key.Value}");
                    }
                    var value = DecodeValue(ref cursor, depth + 1);
                    entries.Add(new KeyValuePair<string, CborValue>(key.Value, value));
                }
                cursor.ReadByte();
                return new CborValue.Map(entries);
            }

            case 7:
                return additionalInfo switch
                {
                    20 => new CborValue.Bool(false),
                    21 => new CborValue.Bool(true),
                    22 => CborValue.Null.Instance,
                    _ => throw new CborException($"Unsupported CBOR simple value {additionalInfo}.")
                };

            default:
                throw new CborException($"Unsupported CBOR major type {majorType}.");
        }
    }

    private static ulong ReadUnsignedTail(byte additionalInfo, ref Cursor cursor)
    {
        if (additionalInfo <= 23) return additionalInfo;
        return additionalInfo switch
        {
            24 => cursor.ReadByte(),
            25 => ReadBigEndian(cursor.ReadBytes(2)),
            26 => ReadBigEndian(cursor.ReadBytes(4)),
            27 => ReadBigEndian(cursor.ReadBytes(8)),
            _ => throw new CborException($"Unsupported additional info {additionalInfo} for unsigned integer.")
        };
    }

    private static ulong ReadBigEndian(ReadOnlySpan<byte> bytes)
    {
        ulong value = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            value = (value << 8) | bytes[i];
        }
        return value;
    }
}
