using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SomeIP.Core;

public sealed record Field(string Name, string Type, string Endian = "BE", decimal Scale = 1, decimal Offset = 0,
    int Length = 0, string? Unit = null, int LengthBytes = 0, Field[]? Fields = null, Field? Element = null)
{
    [JsonIgnore]
    public int Size => Type switch
    {
        "UInt8" or "Int8" or "Bool" => 1,
        "UInt16" or "Int16" => 2,
        "UInt32" or "Int32" or "Float32" => 4,
        "UInt64" or "Int64" or "Float64" => 8,
        "Bytes" or "Utf8" when Length is > 0 and <= 65535 => Length,
        _ => throw new FormatException($"型または長さが不正です。{Name}")
    };
}

public sealed record Decoded(Dictionary<string, object>? Values, string? Error = null);

public static partial class PayloadCodec
{
    static readonly UTF8Encoding Utf8 = new(false, true);
    static void Write(Field f, JsonElement value, Span<byte> dest)
    {
        switch (f.Type)
        {
            case "Bool": dest[0] = value.GetBoolean() ? (byte)1 : (byte)0; return;
            case "Bytes":
            case "Utf8":
                var text = value.GetString() ?? throw new FormatException();
                if (f.Type == "Utf8" && text.Contains('\0')) throw new FormatException();
                var bytes = f.Type == "Utf8" ? Utf8.GetBytes(text) : Operation.Hex(text);
                if (bytes.Length > dest.Length || (f.Type == "Bytes" && bytes.Length != dest.Length)) throw new FormatException();
                bytes.CopyTo(dest); return;
            case "Float32":
            case "Float64":
                double n = (value.GetDouble() - (double)f.Offset) / (double)f.Scale;
                if (!double.IsFinite(n) || (f.Type == "Float32" && !float.IsFinite((float)n))) throw new FormatException();
                if (f.Type == "Float32") BinaryPrimitives.WriteSingleBigEndian(dest, (float)n);
                else BinaryPrimitives.WriteDoubleBigEndian(dest, n);
                break;
            default:
                decimal physical = value.GetDecimal();
                var delta = physical - f.Offset;
                if (delta % f.Scale != 0) throw new FormatException();
                decimal raw = delta / f.Scale;
                checked
                {
                    switch (f.Type)
                    {
                        case "UInt8": dest[0] = (byte)raw; break;
                        case "Int8": dest[0] = unchecked((byte)checked((sbyte)raw)); break;
                        case "UInt16": BinaryPrimitives.WriteUInt16BigEndian(dest, (ushort)raw); break;
                        case "Int16": BinaryPrimitives.WriteInt16BigEndian(dest, (short)raw); break;
                        case "UInt32": BinaryPrimitives.WriteUInt32BigEndian(dest, (uint)raw); break;
                        case "Int32": BinaryPrimitives.WriteInt32BigEndian(dest, (int)raw); break;
                        case "UInt64": BinaryPrimitives.WriteUInt64BigEndian(dest, (ulong)raw); break;
                        case "Int64": BinaryPrimitives.WriteInt64BigEndian(dest, (long)raw); break;
                    }
                }
                break;
        }
        if (f.Endian == "LE") dest.Reverse();
    }

    static object Read(Field f, ReadOnlySpan<byte> data)
    {
        switch (f.Type)
        {
            case "Bytes": return Convert.ToHexString(data);
            case "Utf8":
                var text = Utf8.GetString(data.TrimEnd((byte)0));
                if (text.Contains('\0')) throw new FormatException();
                return text;
            case "Bool": return data[0] switch { 0 => false, 1 => true, _ => throw new FormatException() };
            case "Float32":
            case "Float64":
                double raw = f.Type == "Float32" ? BinaryPrimitives.ReadSingleBigEndian(data) : BinaryPrimitives.ReadDoubleBigEndian(data);
                var result = raw * (double)f.Scale + (double)f.Offset;
                if (!double.IsFinite(result)) throw new FormatException();
                return result;
        }
        decimal integer = f.Type switch
        {
            "UInt8" => data[0],
            "Int8" => unchecked((sbyte)data[0]),
            "UInt16" => BinaryPrimitives.ReadUInt16BigEndian(data),
            "Int16" => BinaryPrimitives.ReadInt16BigEndian(data),
            "UInt32" => BinaryPrimitives.ReadUInt32BigEndian(data),
            "Int32" => BinaryPrimitives.ReadInt32BigEndian(data),
            "UInt64" => BinaryPrimitives.ReadUInt64BigEndian(data),
            "Int64" => BinaryPrimitives.ReadInt64BigEndian(data),
            _ => throw new FormatException()
        };
        return integer * f.Scale + f.Offset;
    }
}
