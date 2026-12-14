using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SomeIP.Core;

public record Operation(string Name, string ServiceId, string MethodId, byte Version,
    string ResponseHex = "", Kind Type = Kind.Request, string RequestHex = "", Field[]? RequestFields = null, Field[]? ResponseFields = null)
{
    [JsonIgnore]
    public Service Service => new(Convert.ToUInt16(ServiceId, 16), Convert.ToUInt16(MethodId, 16),
        Version, Hex(ResponseHex));
    public static byte[] Hex(string value) => Convert.FromHexString(string.Concat(value.Where(c => !char.IsWhiteSpace(c))));
    [JsonIgnore] public string? Hint { get; internal init; }
    public override string ToString() => $"{Name}   {ServiceId}/{MethodId}   {Type}";
}

public record Endpoint(string Address, int Port, ushort Client, string ServiceId, string MethodId,
    byte Version, string ResponseHex, Operation[]? Additional = null, string Name = "Default", Field[]? RequestFields = null, Field[]? ResponseFields = null, string RequestHex = "")
{
    [JsonIgnore] internal string? Hint { get; init; }
    [JsonIgnore] internal Kind PrimaryKind { get; init; } = Kind.Request;
    [JsonIgnore] public IPEndPoint Socket => new(IPAddress.Parse(Address), Port);
    [JsonIgnore] public Operation[] Operations => [new(Name, ServiceId, MethodId, Version, ResponseHex, PrimaryKind, RequestHex, RequestFields, ResponseFields){ Hint=Hint }, .. Additional ?? []];
    [JsonIgnore] public Service Service => Operations[0].Service;
}

public record Station(string Name, bool Simulation, Endpoint PC, Endpoint ECU,
    string Transport = "UDP", int TimeoutMs = 2000, bool Provide = false, Discovery? Discovery = null, Cycle[]? Cyclic = null, P04[]? E2eP04 = null, bool ExternalLoopback = false, string? Interface = null, GroupAddress? EventMulticast = null, ServiceOffer? Offer = null)
{
    [JsonIgnore]
    public Operation[] Outbound => ECU.Operations.Where(x => x.Type != Kind.Notification)
        .Concat(PC.Operations.Where(x => x.Type == Kind.Notification)).ToArray();

    public int Limit(Operation op, Kind type) => (Transport == "UDP" ? 1392 : Packet.MaxPayload)
        - ((E2eP04 ?? []).Any(r => r.Key == (op.Service.Id, op.Service.Method, type, op.Version)) ? 12 : 0);

    [JsonIgnore] public bool ClientOnly { get; internal init; }
    public static Station[] Load(string path) => Path.GetExtension(path).Equals(".xlsx",StringComparison.OrdinalIgnoreCase)
        ? StationWorkbook.Load(path) : Parse(File.ReadAllText(path));

    internal static JsonSerializerOptions ReadOptions()
    {
        var options = new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        options.Converters.Add(new JsonStringEnumConverter<Kind>(allowIntegerValues: false));
        return options;
    }

    public static Station[] Parse(string json)
    {
        return Validate(StrictJson.Read<Station[]>(json, ReadOptions()));
    }

    internal static Station[] Validate(Station[] list)
    {
        if (list is not { Length: > 0 } || list.Any(x => string.IsNullOrWhiteSpace(x?.Name))
            || list.Select(x => x.Name).Distinct().Count() != list.Length)
            throw new FormatException("検査台名を一意に設定してください。");
        var realTargets = new List<Station>();
        var local = new HashSet<(string, IPEndPoint)>();
        foreach (var s in list)
        {
            if (s.Transport is not ("UDP" or "TCP" or "TCP-Listen") || s.TimeoutMs is < 10 or > 120000)
                throw new FormatException($"{s.Name} Transport または TimeoutMs が範囲外です。");
            if (s.E2eP04 != null)
            {
                _ = new Protection(s.E2eP04);
                foreach (var r in s.E2eP04)
                    if (!s.PC.Operations.Concat(s.ECU.Operations).Any(o => r.Key == (o.Service.Id, o.Service.Method,
                        r.Type == Kind.Response && o.Type == Kind.Request ? Kind.Response : o.Type, o.Version)))
                        throw new FormatException("P04 の対象が未定義です。");
            }
            foreach (var e in new[] { s.PC, s.ECU })
            {
                var ip = e.Socket.Address;
                if (ip.GetAddressBytes().Length != 4 || ip.GetAddressBytes()[0] is 0 or >= 224
                    || e.Port == 0 || IPAddress.IsLoopback(ip) != (s.Simulation || s.ExternalLoopback))
                    throw new FormatException($"{s.Name} の IP・ポートを確認してください。");
                var keys = new HashSet<(ushort, ushort, byte)>();
                foreach (var op in e.Operations)
                {
                    var svc = op.Service;
                    int max = s.Limit(op, op.Type), replyMax = s.Limit(op, Kind.Response);
                    if (op.RequestFields != null) PayloadCodec.Validate(op.RequestFields, max);
                    if (op.ResponseFields != null) PayloadCodec.Validate(op.ResponseFields, replyMax);
                    if (string.IsNullOrWhiteSpace(op.Name) || string.IsNullOrWhiteSpace(op.MethodId)
                        || string.IsNullOrWhiteSpace(op.ServiceId) || svc.Id == 0xffff
                        || !keys.Add((svc.Id, svc.Method, svc.Version))
                        || op.Type is not (Kind.Request or Kind.NoReturn or Kind.Notification)
                        || (svc.Method >= 0x8000) != (op.Type == Kind.Notification)
                        || svc.Value.Length > replyMax || Operation.Hex(op.RequestHex).Length > max)
                        throw new FormatException($"{s.Name} の {op.Name} の ID・種別・長さ・重複を確認してください。");
                }
            }
            string protocol = s.Transport == "UDP" ? "UDP" : "TCP";
            if (!local.Add((protocol, s.PC.Socket)) || (s.Simulation && !local.Add((protocol, s.ECU.Socket))))
                throw new FormatException("ローカルポートが重複しています。");
            s.Discovery?.Validate(s, local);
            s.Offer?.Validate(s);
            if (s.Outbound.GroupBy(x => x.Name).Any(g => g.Count() > 1) || (s.Cyclic ?? []).GroupBy(x => x.Operation).Any(g => g.Count() > 1))
                throw new FormatException($"{s.Name} の送信操作名または周期設定が重複しています。");
            foreach (var cycle in s.Cyclic ?? []) cycle.Validate(s);

            if (s.Simulation && (s.ExternalLoopback || s.Interface != null || s.EventMulticast != null))
                throw new FormatException("模擬通信に外部ネットワーク指定はできません。");
            if (s.EventMulticast != null)
            {
                s.EventMulticast.Validate();
                if (s.Transport != "UDP" || s.EventMulticast.Port == s.PC.Port || s.EventMulticast.Port == s.Discovery?.Port)
                    throw new FormatException("イベント用マルチキャストには専用 UDP ポートが必要です。");
            }
            if (!s.Simulation)
            {
                foreach (var other in realTargets.Where(x => x.ECU.Socket.Address.Equals(s.ECU.Socket.Address)))
                    if (s.Interface == null || other.Interface == null || other.PC.Socket.Address.Equals(s.PC.Socket.Address) ||
                       NetworkBinding.Index(other.PC.Socket.Address, other.Interface) == NetworkBinding.Index(s.PC.Socket.Address, s.Interface))
                        throw new FormatException("同一 IP の実機には台ごとに異なる VLAN NIC と PC IPv4 が必要です。");
                realTargets.Add(s);
            }
        }
        // Group sockets bind INADDR_ANY. Disallow ambiguous unicast delivery rather than using SO_REUSEADDR.
        var reserved = new HashSet<int>();
        foreach (var s in list.Where(s => !s.Simulation))
        {
            int? sd = s.Offer?.Port ?? (s.Discovery?.ReceiveMulticast == true ? s.Discovery.Port : null);
            foreach (int port in new int?[] { sd, s.EventMulticast?.Port }.OfType<int>())
            {
                if (!reserved.Add(port) || list.Any(other =>
                    other.Transport == "UDP" && (other.PC.Port == port ||
                    other.Simulation && (other.ECU.Port == port || other.Discovery?.SimulationPort == port) ||
                    !ReferenceEquals(other, s) && other.Discovery?.Port == port)))
                    throw new FormatException($"UDP {port} はマルチキャスト用です。複数台で同じポートが必要なら VM を分けてください。");
            }
        }
        return list;
    }
}
