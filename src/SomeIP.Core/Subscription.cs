using System.Net;
using System.Net.Sockets;

namespace SomeIP.Core;

public record EventGroupConfig(string GroupId, string[] EventIds);

public record Discovery(string InstanceId, string EventGroup, string EventId,
    int Port = 30490, int SimulationPort = 30491, int TtlSeconds = 6, int IntervalMs = 1000,
    uint Minor = 0, string? Multicast = null, EventGroupConfig[]? AdditionalGroups = null, string[]? AdditionalEventIds = null, bool ReceiveMulticast = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal (ushort Id, byte Major)? WorkbookService { get; init; }
    internal ushort ServiceId(Station s) => WorkbookService?.Id ?? s.ECU.Service.Id;
    internal byte Major(Station s) => WorkbookService?.Major ?? s.ECU.Version;
    public ushort Instance => Convert.ToUInt16(InstanceId, 16);
    public ushort Group => Convert.ToUInt16(EventGroup, 16);
    public Operation Event(Station s) => s.ECU.Operations.SingleOrDefault(o => o.Type == Kind.Notification &&
        o.Service.Id == ServiceId(s) && o.Version == Major(s) &&
        o.Service.Method == Convert.ToUInt16(EventId, 16)) ?? throw new FormatException("SD の対象イベントが未定義です。");
    public Dictionary<ushort, Operation[]> Groups(Station s)
    {
        var groups = new Dictionary<ushort, Operation[]>();
        var events = s.ECU.Operations.Where(o => o.Type == Kind.Notification && o.Service.Id == ServiceId(s) &&
            o.Version == Major(s)).ToDictionary(o => o.Service.Method);
        EventGroupConfig[] definitions = [new(EventGroup, [EventId, .. AdditionalEventIds ?? []]), .. AdditionalGroups ?? []];
        foreach (var def in definitions)
        {
            var id = Convert.ToUInt16(def.GroupId, 16);
            if (id == 0 || groups.ContainsKey(id) || def.EventIds.Length == 0)
                throw new FormatException("SD グループ ID の重複またはイベント未指定です。");
            var ops = def.EventIds.Select(hex => events.TryGetValue(Convert.ToUInt16(hex, 16), out var op)
                ? op : throw new FormatException($"SD イベント {hex} が未定義です。")).ToArray();
            if (ops.Distinct().Count() != ops.Length) throw new FormatException("同じグループ内に重複するイベントがあります。");
            groups.Add(id, ops);
        }
        return groups;
    }
    internal void Validate(Station s, HashSet<(string, IPEndPoint)> local)
    {
        if (s.Transport != "UDP" || Port is < 1 or > 65535 || SimulationPort is < 1 or > 65535 ||
            Instance is 0 or 65535 || Group == 0 || TtlSeconds is < 2 or > 3600 || IntervalMs is < 100 or > 60000 ||
            !local.Add(("UDP", new(s.PC.Socket.Address, Port))) ||
            s.Simulation && !local.Add(("UDP", new(s.ECU.Socket.Address, SimulationPort))))
            throw new FormatException($"{s.Name} の SD 設定またはポート重複を確認してください。");
        if (!s.Simulation && (!IPAddress.TryParse(Multicast, out var ip) || ip.GetAddressBytes().Length != 4 ||
            ip.GetAddressBytes()[0] is < 224 or > 239))
            throw new FormatException("実機 SD には Multicast が必要です。");
        _ = Groups(s);
    }
}

public sealed class Subscription : IAsyncDisposable
{
    readonly Station s;
    readonly Discovery d;
    readonly Connection link;
    readonly Action<string> log;
    readonly CancellationTokenSource stop = new();
    readonly Task worker;
    readonly IPEndPoint client, server, findTo;
    readonly SdMessage find;
    readonly Dictionary<ushort, Operation[]> groups;
    readonly HashSet<ushort> eventIds;
    readonly SdMessage[] subscriptions;
    readonly OfferList offers = new();
    public ObservedOffer[] CurrentOffers => offers.Current();
    public string[] GroupIds => groups.Keys.Select(x => x.ToString("X4")).ToArray();
    public bool Active => !Finished && !disposing && Environment.TickCount64 < Volatile.Read(ref validUntil)
        && Environment.TickCount64 < Volatile.Read(ref offeredUntil);
    volatile string state = "探索中";
    int count;
    long validUntil;
    long offeredUntil;
    public string Status => state;
    Packet? lastNotification;
    readonly System.Collections.Concurrent.ConcurrentDictionary<ushort,Packet> latest = new();
    public bool TryGetLatest(ushort eventId, out Packet? packet) => latest.TryGetValue(eventId,out packet);
    public Packet? LastNotification => Volatile.Read(ref lastNotification);
    public int Count => Volatile.Read(ref count);
    volatile bool ended;
    public bool Finished => ended;
    public Subscription(Station station, Connection connection, Action<string> logger, ushort? onlyGroup = null)
    {
        s = station;
        link = connection;
        d = s.Discovery ?? throw new ArgumentException("Discovery");
        log = logger;
        client = new(s.PC.Socket.Address, d.Port);
        server = new(s.ECU.Socket.Address, s.Simulation ? d.SimulationPort : d.Port);
        findTo = s.Simulation ? server : new(IPAddress.Parse(d.Multicast!), d.Port);
        find = new(SdKind.FindService, d.ServiceId(s), d.Instance, d.Major(s), d.Minor, d.TtlSeconds);
        groups = d.Groups(s);
        if (onlyGroup is ushort id)
        {
            if (!groups.TryGetValue(id, out var members)) throw new ArgumentException("unknown_group");
            groups = new() { [id] = members };
        }
        eventIds = groups.Values.SelectMany(x => x).Select(o => o.Service.Method).ToHashSet();
        subscriptions = groups.Keys.Select(group => find with { Type = SdKind.SubscribeEventgroup, Detail = group, Endpoint = s.PC.Socket }).ToArray();
        worker = Task.Run(RunAsync);
    }

    sealed class Sequence
    {
        ushort id;
        bool reboot = true;
        public byte[] Next(SdMessage msg)
        {
            if (id == 65535) { id = 0; reboot = false; }
            return msg.Encode(++id, reboot);
        }
    }

    async Task Send(UdpClient? socket, IPEndPoint to, Sequence sequence, SdMessage msg, CancellationToken ct)
    {
        if (socket == null) { await link.Sd!.Send(to, msg, ct); return; }
        var bytes = sequence.Next(msg);
        await socket.SendAsync(bytes, to, ct);
        log($"SD  TX {msg.Label}  TTL={msg.Ttl}  {Convert.ToHexString(bytes)}");
    }

    async Task<List<SdMessage>> Receive(UdpClient? socket, IPEndPoint expected, CancellationToken ct)
    {
        List<SdMessage> Filter(List<SdMessage> incoming)
        {
            if (expected.Equals(server)) offers.Observe(incoming);
            return incoming.Where(m => m.Service == find.Service &&
                m.Instance == d.Instance && m.Major == find.Major).ToList();
        }
        if (socket == null) return Filter(await link.Sd!.Receive(ct));
        var data = await socket.ReceiveAsync(ct);
        if (!data.RemoteEndPoint.Equals(expected)) return [];
        try
        {
            var messages = Filter(SdMessage.Decode(data.Buffer));
            foreach (var m in messages) log($"SD  RX {m.Label}  TTL={m.Ttl}  {Convert.ToHexString(data.Buffer)}");
            return messages;
        }
        catch (FormatException ex) { log("SD  破棄 " + ex.Message); return []; }
    }

    void OnEvent(Packet p)
    {
        if (p.Type == Kind.Notification && p.Service == find.Service && p.Version == find.Major &&
           eventIds.Contains(p.Method) && Active)
        {
            latest[p.Method] = p;
            Volatile.Write(ref lastNotification, p);
            Interlocked.Increment(ref count);
            log($"SD  通知 {Count} 件  {Convert.ToHexString(p.Payload)}");
        }
    }

    async Task RunAsync()
    {
        var ct = stop.Token;
        try
        {
            using var mock = s.Simulation && link.ECU != null ? new UdpClient(server) : null;
            link.Sd?.Clear();
            using var socket = link.Sd == null ? new UdpClient(client) : null;
            if (!s.Simulation && socket != null)
            {
                if (s.Interface != null) NetworkBinding.Pin(socket.Client, NetworkBinding.Index(client.Address, s.Interface));
                socket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface,
                    client.Address.GetAddressBytes());
            }
            var model = mock == null ? Task.CompletedTask : Simulate(mock, ct);
            var unicast = new Sequence();
            var multicast = s.Simulation ? unicast : new Sequence();
            bool requested = false;
            link.PC.Received += OnEvent;
            try
            {
                while (true)
                {
                    await Send(socket, findTo, multicast, find, ct);
                    using var initial = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    initial.CancelAfter(s.TimeoutMs);
                    bool offered = false;
                    while (!offered)
                    {
                        foreach (var m in await Receive(socket, server, initial.Token))
                        {
                            CheckOffer(m);
                            if (m.Type == SdKind.OfferService && m.Detail == d.Minor && m.Ttl > 0 &&
                                s.ECU.Socket.Equals(m.Endpoint))
                            {
                                offered = true;
                                Volatile.Write(ref offeredUntil, Environment.TickCount64 + m.Ttl * 1000L);
                            }
                        }
                    }
                    state = requested ? "更新応答待ち" : "購読応答待ち";
                    var awaiting = groups.Keys.ToHashSet();
                    requested = true;
                    foreach (var message in subscriptions)
                        await Send(socket, server, unicast, message, ct);
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    wait.CancelAfter(s.TimeoutMs);
                    long expiry = long.MaxValue;
                    while (awaiting.Count > 0)
                    {
                        foreach (var m in await Receive(socket, server, wait.Token))
                        {
                            CheckOffer(m);
                            if (m.Type != SdKind.SubscribeEventgroupAck || !IsGroup(m.Detail)) continue;
                            if (m.Ttl == 0) throw new IOException($"購読拒否（Nack） Group={m.Detail:X4}");
                            if (m.Multicast && !Equals(m.Endpoint, s.EventMulticast?.Endpoint))
                                throw new IOException("SD Ack のマルチキャスト宛先が EventMulticast と一致しません。");
                            if (awaiting.Remove((ushort)m.Detail))
                                expiry = Math.Min(expiry, Environment.TickCount64 + Math.Min(m.Ttl, d.TtlSeconds) * 1000L);
                        }
                    }
                    Volatile.Write(ref validUntil, expiry);
                    var remaining = Math.Min(validUntil, offeredUntil) - Environment.TickCount64;
                    if (remaining <= 0) throw new IOException("広告期限切れ");
                    state = "購読中";
                    log($"SD  購読中  Group={string.Join(",", GroupIds)}  残り={remaining}ms");
                    using var renewal = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    renewal.CancelAfter((int)Math.Max(1, remaining / 2));
                    try
                    {
                        while (true)
                            foreach (var m in await Receive(socket, server, renewal.Token))
                            {
                                CheckOffer(m);
                                if (m.Type == SdKind.SubscribeEventgroupAck && IsGroup(m.Detail) && m.Ttl == 0)
                                    throw new IOException($"購読拒否（Nack） Group={m.Detail:X4}");
                            }
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested && renewal.IsCancellationRequested) { }
                    state = "広告再確認中";
                }
            }
            finally
            {
                link.PC.Received -= OnEvent;
                if (requested)
                {
                    using var end = new CancellationTokenSource(300);
                    foreach (var subscribe in subscriptions)
                        try { await Send(socket, server, unicast, subscribe with { Ttl = 0 }, end.Token); }
                        catch (Exception e) { log("SD  解除送信失敗 " + e.Message); }
                }
                stop.Cancel();
                try { await model; } catch (OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException) { state = disposing ? "停止" : "SD 応答時間切れ"; }
        catch (Exception ex) { state = "SD 停止 " + ex.Message; }
        finally { ended = true; log("SD  " + state); }
    }

    bool IsGroup(uint detail) => detail <= ushort.MaxValue && groups.ContainsKey((ushort)detail);

    void CheckOffer(SdMessage m)
    {
        if (m.Type == SdKind.OfferService && m.Detail == d.Minor && m.Ttl == 0)
            throw new IOException("サービス提供停止");
    }

    async Task Simulate(UdpClient socket, CancellationToken ct)
    {
        var seq = new Sequence();
        var expires = new Dictionary<ushort, long>();
        var incoming = Receive(socket, client, ct);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(d.IntervalMs));
        var tick = timer.WaitForNextTickAsync(ct).AsTask();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (await Task.WhenAny(incoming, tick) == incoming)
                {
                    foreach (var m in await incoming)
                    {
                        if (m == find)
                            await Send(socket, client, seq, find with { Type = SdKind.OfferService, Endpoint = s.ECU.Socket }, ct);
                        if (m.Type == SdKind.SubscribeEventgroup && IsGroup(m.Detail) && s.PC.Socket.Equals(m.Endpoint))
                        {
                            expires[(ushort)m.Detail] = Environment.TickCount64 + m.Ttl * 1000L;
                            if (m.Ttl > 0) await Send(socket, client, seq, m with { Type = SdKind.SubscribeEventgroupAck, Endpoint = null }, ct);
                        }
                    }
                    incoming = Receive(socket, client, ct);
                }
                else
                {
                    if (!await tick) break;
                    var active = expires.Where(x => Environment.TickCount64 < x.Value).SelectMany(x => groups[x.Key])
                        .DistinctBy(op => op.Service.Method);
                    foreach (var op in active)
                        await link.ECU!.SendOneWayAsync(op.Service, Kind.Notification, Operation.Hex(op.RequestHex), ct);
                    tick = timer.WaitForNextTickAsync(ct).AsTask();
                }
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { log("模擬 SD 停止 " + e.Message); stop.Cancel(); }
    }

    volatile bool disposing;
    public async ValueTask DisposeAsync()
    {
        disposing = true;
        await stop.CancelAsync();
        await worker;
        stop.Dispose();
    }
}




