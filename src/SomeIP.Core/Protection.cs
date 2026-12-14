using static System.Buffers.Binary.BinaryPrimitives;

namespace SomeIP.Core;

// Profile 04, header at the start of the protected payload, full 32-bit Data ID.
public sealed record P04(string ServiceId, string MethodId, Kind Type, string DataId, byte Version = 1,
    ushort Initial = 0, ushort MaxDelta = 16)
{
    internal (ushort, ushort, Kind, byte) Key => (Convert.ToUInt16(ServiceId, 16), Convert.ToUInt16(MethodId, 16), Type, Version);
    internal uint Id => Convert.ToUInt32(DataId, 16);
}

public sealed class Protection
{
    readonly Dictionary<(ushort, ushort, Kind, byte), P04> rules;
    readonly Dictionary<uint, ushort> tx = [], rx = [];
    long rejected;
    public long Rejected => Interlocked.Read(ref rejected);
    public Protection(P04[] config)
    {
        if (config.Any(r => r == null || string.IsNullOrWhiteSpace(r.ServiceId) || string.IsNullOrWhiteSpace(r.MethodId)))
            throw new FormatException("P04 ServiceId / MethodId");
        rules = config.ToDictionary(r => r.Key);
        if (config.Any(r => r.MaxDelta == 0 || string.IsNullOrWhiteSpace(r.DataId)) ||
           config.Select(r => r.Id).Distinct().Count() != config.Length)
            throw new FormatException("P04 の DataId または MaxDelta が不正です。");
    }

    public static uint Crc32P4(ReadOnlySpan<byte> bytes, uint previous = 0)
    {
        uint crc = ~previous;
        foreach (byte x in bytes)
        {
            crc ^= x;
            for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xc8df352fu : 0);
        }
        return ~crc;
    }

    static uint Checksum(ReadOnlySpan<byte> data) => Crc32P4(data[12..], Crc32P4(data[..8]));
    public Packet Protect(Packet p)
    {
        if (!rules.TryGetValue((p.Service, p.Method, p.Type, p.Version), out var rule)) return p;
        if (p.Payload.Length > Packet.MaxPayload - 12) throw new ArgumentException("P04 length");
        byte[] data = new byte[p.Payload.Length + 12];
        var counter = tx.GetValueOrDefault(rule.Id, rule.Initial);
        WriteUInt16BigEndian(data, (ushort)data.Length);
        WriteUInt16BigEndian(data.AsSpan(2), counter);
        WriteUInt32BigEndian(data.AsSpan(4), rule.Id);
        p.Payload.CopyTo(data, 12);
        WriteUInt32BigEndian(data.AsSpan(8), Checksum(data));
        tx[rule.Id] = unchecked((ushort)(counter + 1));
        return p with { Payload = data };
    }

    public Packet? Verify(Packet p)
    {
        if (!rules.TryGetValue((p.Service, p.Method, p.Type, p.Version), out var rule)) return p;
        var data = p.Payload.AsSpan();
        if (data.Length >= 12 && ReadUInt16BigEndian(data) == data.Length &&
           ReadUInt32BigEndian(data[4..]) == rule.Id && ReadUInt32BigEndian(data[8..]) == Checksum(data))
        {
            ushort count = ReadUInt16BigEndian(data[2..]);
            bool first = !rx.TryGetValue(rule.Id, out var last);
            var delta = unchecked((ushort)(count - last));
            if (first || (delta > 0 && delta <= rule.MaxDelta))
            {
                rx[rule.Id] = count;
                return p with { Payload = data[12..].ToArray() };
            }
        }
        Interlocked.Increment(ref rejected);
        return null;
    }
}
