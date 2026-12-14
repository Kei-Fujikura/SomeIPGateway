using System.Net;
using static System.Buffers.Binary.BinaryPrimitives;

namespace SomeIP.Core;

public enum SdKind : byte { FindService = 0, OfferService = 1, SubscribeEventgroup = 6, SubscribeEventgroupAck = 7 }

public record SdMessage(SdKind Type, ushort Service, ushort Instance, byte Major, uint Detail,
    int Ttl, IPEndPoint? Endpoint = null, bool Multicast = false)
{
    public string Label => Ttl != 0 ? Type.ToString() : Type switch
    {
        SdKind.OfferService => "StopOfferService",
        SdKind.SubscribeEventgroup => "StopSubscribeEventgroup",
        SdKind.SubscribeEventgroupAck => "SubscribeEventgroupNack",
        _ => Type.ToString()
    };

    public byte[] Encode(ushort session, bool reboot = true)
    {
        if (session == 0 || Ttl is < 0 or > 0xffffff || Endpoint?.Address.GetAddressBytes().Length == 16)
            throw new ArgumentOutOfRangeException();
        byte[] body = new byte[Endpoint == null ? 28 : 40];
        body[0] = (byte)(reboot ? 0xc0 : 0x40);
        WriteUInt32BigEndian(body.AsSpan(4), 16);
        var entry = body.AsSpan(8, 16);
        entry[0] = (byte)Type;
        WriteUInt16BigEndian(entry[4..], Service);
        WriteUInt16BigEndian(entry[6..], Instance);
        WriteUInt32BigEndian(entry[8..], ((uint)Major << 24) | (uint)Ttl);
        WriteUInt32BigEndian(entry[12..], Detail);
        if (Endpoint != null)
        {
            entry[3] = 0x10;
            WriteUInt32BigEndian(body.AsSpan(24), 12);
            var option = body.AsSpan(28);
            WriteUInt16BigEndian(option, 9);
            option[2] = Multicast ? (byte)0x14 : (byte)4;
            Endpoint.Address.GetAddressBytes().CopyTo(option[4..]);
            option[9] = 17;
            WriteUInt16BigEndian(option[10..], (ushort)Endpoint.Port);
        }
        return new Packet(0xffff, 0x8100, 0, session, 1, Kind.Notification, 0, body).Encode();
    }

    public static List<SdMessage> Decode(byte[] bytes)
    {
        var p = Packet.Decode(bytes);
        if (p is not { Service: 0xffff, Method: 0x8100, Version: 1, Client: 0, Type: Kind.Notification } ||
            p.Session == 0 || p.Payload.Length < 12) throw new FormatException("SD header");
        var body = p.Payload.AsSpan();
        uint n = ReadUInt32BigEndian(body[4..]);
        if (n % 16 != 0 || n > body.Length - 12) throw new FormatException("SD entries");
        var options = body[(8 + (int)n)..];
        if (ReadUInt32BigEndian(options) != options.Length - 4) throw new FormatException("SD options");
        var endpoints = new List<IPEndPoint?>();
        var multicast = new HashSet<int>();
        options = options[4..];
        while (!options.IsEmpty)
        {
            if (options.Length < 3) throw new FormatException("SD option header");
            int length = 3 + ReadUInt16BigEndian(options);
            if (length > options.Length || length < 4 || (options[2] is 4 or 0x14 && length != 12))
                throw new FormatException("SD option length");
            if (options[2] == 0x14) multicast.Add(endpoints.Count);
            endpoints.Add(options[2] is 4 or 0x14 && options[9] == 17 ?
                new IPEndPoint(new IPAddress(options[4..8]), ReadUInt16BigEndian(options[10..])) : null);
            options = options[length..];
        }
        var result = new List<SdMessage>();
        for (int i = 0; i < n; i += 16)
        {
            var e = body.Slice(8 + i, 16);
            if (e[0] is not (0 or 1 or 6 or 7)) continue;
            IPEndPoint? endpoint = null;
            bool isGroup = false;
            for (int run = 0; run < 2; run++)
            {
                int start = e[1 + run], count = run == 0 ? e[3] >> 4 : e[3] & 15;
                if (count > 0 && start + count > endpoints.Count) throw new FormatException("SD option index");
                for (int j = start; j < start + count; j++)
                {
                    if (e[0] == 7 && !multicast.Contains(j)) continue;
                    if (e[0] != 7 && multicast.Contains(j)) continue;
                    if (endpoint == null && endpoints[j] != null) { endpoint = endpoints[j]; isGroup = multicast.Contains(j); }
                }
            }
            if (e[0] == 7 && e[3] != 0 && !isGroup) continue;
            result.Add(new((SdKind)e[0], ReadUInt16BigEndian(e[4..]), ReadUInt16BigEndian(e[6..]),
                e[8], ReadUInt32BigEndian(e[12..]), (int)(ReadUInt32BigEndian(e[8..]) & 0xffffff), endpoint, isGroup));
        }
        return result;
    }
}
