using System.Net;
using System.Buffers.Binary;

namespace SomeIP.Core;

public record Service(ushort Id, ushort Method, byte Version, byte[] Value)
{
    public Packet Reply(Packet p)
    {
        byte code = p.Service != Id ? (byte)2 : p.Method != Method ? (byte)3 :
            p.Version != Version ? (byte)8 : (byte)0;
        return p with
        {
            Type = code == 0 ? Kind.Response : Kind.Error,
            Code = code,
            Payload = code == 0 ? Value : []
        };
    }
}

public interface IPeer : IAsyncDisposable
{
    Task<Packet> CallAsync(Service target, byte[] data, TimeSpan timeout, CancellationToken ct = default);
    Task SendOneWayAsync(Service target, Kind type, byte[] data, CancellationToken ct);
    event Action<Packet>? Received;
    bool Healthy { get; }
    long Rejected => 0;
}

public sealed class Peer : IPeer
{
    readonly IWire wire;
    readonly Protection protection;
    public long Rejected => protection.Rejected;
    readonly CancellationTokenSource stop = new();
    readonly SemaphoreSlim gate = new(1);
    readonly SemaphoreSlim writer = new(1);
    readonly Action<string> log;
    readonly Service[] providers;
    public event Action<Packet>? Received;
    public bool Healthy => failure == null && !stop.IsCancellationRequested;
    readonly ushort client;
    readonly Task reader;
    sealed record Pending(Packet Request, TaskCompletionSource<Packet> Completion);
    volatile Pending? pending;
    volatile Exception? failure;
    int session = Random.Shared.Next(1, 65536);

    public Peer(IPEndPoint local, IPEndPoint remote, ushort client, Service provider, Action<string> log)
        : this(new Datagram(local, remote), client, [provider], log) { }

    public Peer(IWire wire, ushort client, Service[] providers, Action<string> log, P04[]? rules = null)
    {
        protection = new(rules ?? []);
        this.wire = wire;
        this.log = log;
        this.providers = providers;
        this.client = client;
        reader = Task.Run(ReadAsync);
    }

    public async Task SendOneWayAsync(Service target, Kind type, byte[] data, CancellationToken ct)
    {
        if (type is not (Kind.NoReturn or Kind.Notification)) throw new ArgumentException(nameof(type));
        // One-way traffic must not wait behind a pending request.
        ct.ThrowIfCancellationRequested();
        if (!Healthy) throw new IOException("再接続してください。");
        await SendAsync(new Packet(target.Id, target.Method, type == Kind.Notification ? (ushort)0 : client,
            NextSession(), target.Version, type, 0, data), ct).ConfigureAwait(false);
    }

    ushort NextSession()
    {
        lock (gate)
        {
            if (++session > 65535) session = 1;
            return (ushort)session;
        }
    }
    async Task SendAsync(Packet p, CancellationToken ct)
    {
        byte[] bytes;
        await writer.WaitAsync(ct).ConfigureAwait(false);
        try { bytes = protection.Protect(p).Encode(); await wire.WriteAsync(bytes, ct).ConfigureAwait(false); }
        finally { writer.Release(); }
        log($"TX  {p.Type,-9} {Convert.ToHexString(bytes)}");
    }

    public async Task<Packet> CallAsync(Service target, byte[] data, TimeSpan timeout, CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
        linked.CancelAfter(timeout);
        var token = linked.Token;
        bool acquired = false;
        try
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            acquired = true;

            var p = new Packet(target.Id, target.Method, client, NextSession(), target.Version, Kind.Request, 0, data);
            var current = new Pending(p, new(TaskCreationOptions.RunContinuationsAsynchronously));
            pending = current;
            if (failure is { } ex) throw new IOException("受信停止。再接続してください。", ex);
            await SendAsync(p, token).ConfigureAwait(false);
            return await current.Completion.Task.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !stop.IsCancellationRequested)
        {
            throw new TimeoutException("応答タイムアウト");
        }
        finally
        {
            if (acquired) { pending = null; gate.Release(); }
        }
    }

    async Task ReadAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var data = await wire.ReceiveAsync(stop.Token).ConfigureAwait(false);
                int offset = 0;
                while (offset < data.Length)
                {
                    Packet p;
                    int size;
                    try
                    {
                        if (data.Length - offset < 16) throw new FormatException("ヘッダーが短すぎます。");
                        uint len = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset + 4));
                        if (len > data.Length - offset - 8 || (wire is Datagram && len > 1400))
                            throw new FormatException("Length が不正です。");
                        size = (int)len + 8;
                        p = Packet.Decode(data.AsSpan(offset, size));
                    }
                    catch (FormatException e) { log(e.Message); break; }
                    log($"RX  {p.Type,-12} {Convert.ToHexString(data, offset, size)}");
                    offset += size;
                    var verified = protection.Verify(p);
                    if (verified == null) { log("P04 破棄"); continue; }
                    p = verified;
                    Received?.Invoke(p);
                    if (p.Type == Kind.Request)
                    {
                        if (providers.Length == 0) { log("サービス提供無効"); continue; }
                        var provider = providers.FirstOrDefault(x => x.Id == p.Service && x.Method == p.Method && x.Version == p.Version)
                            ?? providers.FirstOrDefault(x => x.Id == p.Service && x.Method == p.Method)
                            ?? providers.FirstOrDefault(x => x.Id == p.Service) ?? providers[0];
                        await SendAsync(provider.Reply(p), stop.Token).ConfigureAwait(false);
                    }
                    else if (p.Type is Kind.Notification or Kind.NoReturn)
                        log($"受信 {p.Service:X4}/{p.Method:X4}  HEX {Convert.ToHexString(p.Payload)}");
                    else if (pending is { } current && p.Matches(current.Request))
                        current.Completion.TrySetResult(p);
                    else log("照合できない応答を破棄");
                }
            }
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            failure = e;
            pending?.Completion.TrySetException(e);
            log("受信停止 " + e.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        wire.Dispose();
        await reader.ConfigureAwait(false);
        stop.Dispose();
    }
}




