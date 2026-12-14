using static System.Buffers.Binary.BinaryPrimitives;

namespace SomeIP.Core;

public enum Kind : byte { Request = 0, NoReturn = 1, Notification = 2, Response = 0x80, Error = 0x81 }

public record Packet(ushort Service, ushort Method, ushort Client, ushort Session,
    byte Version, Kind Type, byte Code, byte[] Payload)
{
    public const int MaxPayload = 65535;
    public byte[] Encode()
    {
        if (Payload.Length > 65535) throw new ArgumentException("ペイロード上限は 65535 bytes です。");
        var bytes = new byte[16 + Payload.Length];
        WriteUInt16BigEndian(bytes, Service);
        WriteUInt16BigEndian(bytes.AsSpan(2), Method);
        WriteUInt32BigEndian(bytes.AsSpan(4), (uint)Payload.Length + 8);
        WriteUInt16BigEndian(bytes.AsSpan(8), Client);
        WriteUInt16BigEndian(bytes.AsSpan(10), Session);
        bytes[12] = 1;
        bytes[13] = Version;
        bytes[14] = (byte)Type;
        bytes[15] = Code;
        Payload.CopyTo(bytes, 16);
        return bytes;
    }

    public static Packet Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length is < 16 or > MaxPayload + 16 || ReadUInt32BigEndian(data[4..]) != data.Length - 8
            || data[12] != 1 || data[14] is not (0 or 1 or 2 or 0x80 or 0x81)
            || (data[14] <= 2 && data[15] != 0))
            throw new FormatException("未対応形式または不正な SOME/IP データです。");
        return new(ReadUInt16BigEndian(data), ReadUInt16BigEndian(data[2..]),
            ReadUInt16BigEndian(data[8..]), ReadUInt16BigEndian(data[10..]),
            data[13], (Kind)data[14], data[15], data[16..].ToArray());
    }

    public bool Matches(Packet request) => Type is Kind.Response or Kind.Error
        && (Service, Method, Client, Session, Version) ==
           (request.Service, request.Method, request.Client, request.Session, request.Version);
}

