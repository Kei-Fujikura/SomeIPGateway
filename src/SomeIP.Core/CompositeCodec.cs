using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace SomeIP.Core;

public static partial class PayloadCodec
{
    public static int Validate(Field[] fields, int max = Packet.MaxPayload)
    {
        int size = 0;
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (var f in fields)
        {
            if (f == null || string.IsNullOrWhiteSpace(f.Name) || !names.Add(f.Name) ||
                (f.Type == "Struct" && (f.Fields == null || f.Fields.Length == 0 || f.Length != 0)) ||
                (f.Type == "Array" && (f.Length < 1 || f.Length > 65535)) || f.LengthBytes is not (0 or 1 or 2 or 4) || f.Endian is not ("BE" or "LE") || f.Scale == 0 ||
                (f.Type == "Struct") != (f.Fields != null) || (f.Type == "Array") != (f.Element != null) ||
                (f.Type is "Array" or "Struct" or "Bytes" or "Utf8" or "Bool" && (f.Endian != "BE" || f.Scale != 1 || f.Offset != 0)))
                throw new FormatException("型・項目名・倍率・バイト順の定義を確認してください。");
            long body = f.Type switch
            {
                "Struct" when f.Length == 0 && f.Fields!.Length > 0 => Validate(f.Fields, max),
                "Array" when f.Length is > 0 and <= 65535 => (long)f.Length * Validate([f.Element!], max),
                "Bytes" or "Utf8" => f.Size,
                _ when f.Length == 0 && f.LengthBytes == 0 => f.Size,
                _ => throw new FormatException($"長さが不正です。{f.Name}")
            };
            if (body + f.LengthBytes + size > max || (f.LengthBytes == 1 && body > 255))
                throw new FormatException($"最大長が上限を超えています。{f.Name}");
            size += (int)body + f.LengthBytes;
        }
        return size;
    }

    public static byte[] Encode(Field[] fields, JsonElement obj)
    {
        var buffer = new byte[Validate(fields)];
        int used = WriteObject(fields, obj, buffer);
        return buffer[..used];
    }

    static int WriteObject(Field[] fields, JsonElement obj, Span<byte> buffer)
    {
        if (obj.ValueKind != JsonValueKind.Object) throw new FormatException("values はオブジェクトです。");
        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in obj.EnumerateObject())
            if (!map.TryAdd(p.Name, p.Value)) throw new FormatException("項目が重複しています。");
        int pos = 0;
        foreach (var f in fields)
        {
            if (!map.Remove(f.Name, out var value)) throw new FormatException($"必須項目 {f.Name} がありません。");
            try { pos += WriteItem(f, value, buffer[pos..]); }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or OverflowException or ArgumentException)
            { throw new FormatException($"{f.Name} の型・値域・精度または長さが不正です。", ex); }
        }
        if (map.Count > 0) throw new FormatException("未定義の項目があります。");
        return pos;
    }

    static int WriteItem(Field f, JsonElement value, Span<byte> buffer)
    {
        var body = buffer[f.LengthBytes..];
        int n = 0;
        if (f.Type == "Struct") n = WriteObject(f.Fields!, value, body);
        else if (f.Type == "Array")
        {
            var count = value.GetArrayLength();
            if (count > f.Length || (f.LengthBytes == 0 && count != f.Length)) throw new FormatException();
            foreach (var child in value.EnumerateArray()) n += WriteItem(f.Element!, child, body[n..]);
        }
        else if (f.LengthBytes != 0)
        {
            var text = value.GetString() ?? throw new FormatException();
            var bytes = f.Type == "Bytes" ? Operation.Hex(text) : Utf8.GetBytes(text);
            if (bytes.Length > f.Length) throw new FormatException();
            bytes.CopyTo(body);
            n = bytes.Length;
        }
        else { n = f.Size; Write(f, value, body[..n]); }
        switch (f.LengthBytes)
        {
            case 1: buffer[0] = checked((byte)n); break;
            case 2: BinaryPrimitives.WriteUInt16BigEndian(buffer, (ushort)n); break;
            case 4: BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)n); break;
        }
        return n + f.LengthBytes;
    }

    public static Decoded Decode(Field[]? fields, byte[] bytes)
    {
        if (fields == null) return new(null);
        ReadOnlySpan<byte> remaining = bytes;
        try
        {
            var obj = ReadObject(fields, ref remaining);
            return remaining.IsEmpty ? new(obj) : new(null, "length_mismatch");
        }
        catch (InvalidDataException) { return new(null, "length_mismatch"); }
        catch (FormatException ex) { return new(null, "invalid_field: " + ex.Message); }
    }

    static Dictionary<string, object> ReadObject(Field[] fields, ref ReadOnlySpan<byte> remaining)
    {
        var result = new Dictionary<string, object>();
        foreach (var f in fields)
        {
            try { result.Add(f.Name, ReadItem(f, ref remaining)); }
            catch (Exception ex) when (ex is FormatException or OverflowException or DecoderFallbackException)
            { throw new FormatException(f.Name, ex); }
        }
        return result;
    }

    static object ReadItem(Field f, ref ReadOnlySpan<byte> remaining)
    {
        if (remaining.Length < f.LengthBytes) throw new InvalidDataException();
        uint length = f.LengthBytes switch
        {
            1 => remaining[0],
            2 => BinaryPrimitives.ReadUInt16BigEndian(remaining),
            4 => BinaryPrimitives.ReadUInt32BigEndian(remaining),
            _ => (uint)remaining.Length
        };
        remaining = remaining[f.LengthBytes..];
        if (length > remaining.Length) throw new InvalidDataException();
        var body = remaining[..(int)length];
        object result;
        if (f.Type == "Struct") result = ReadObject(f.Fields!, ref body);
        else if (f.Type == "Array")
        {
            List<object> values = [];
            while (f.LengthBytes > 0 ? !body.IsEmpty : values.Count < f.Length)
            {
                if (values.Count >= f.Length) throw new InvalidDataException();
                values.Add(ReadItem(f.Element!, ref body));
            }
            result = values;
        }
        else if (f.LengthBytes != 0)
        {
            if (body.Length > f.Length) throw new InvalidDataException();
            result = f.Type == "Bytes" ? Convert.ToHexString(body) : Utf8.GetString(body);
            body = body[body.Length..];
        }
        else
        {
            if (body.Length < f.Size) throw new InvalidDataException();
            var data = body[..f.Size].ToArray();
            if (f.Endian == "LE") Array.Reverse(data);
            result = Read(f, data);
            body = body[f.Size..];
        }
        if (f.LengthBytes > 0 && !body.IsEmpty) throw new InvalidDataException();
        remaining = remaining[((int)length - body.Length)..];
        return result;
    }
}
