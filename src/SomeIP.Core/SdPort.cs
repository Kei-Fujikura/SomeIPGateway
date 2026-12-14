using System.Net;
using System.Threading.Channels;

namespace SomeIP.Core;

public record ServiceOffer(string InstanceId, string Multicast, int Port = 30490, uint Minor = 0, int IntervalMs = 1000, int TtlSeconds = 4)
{
    internal void Validate(Station s)
    {
        new GroupAddress(Multicast, Port).Validate();
        if (s.Simulation || s.Transport != "UDP" || !s.Provide || Convert.ToUInt16(InstanceId, 16) is 0 or 65535 ||
            IntervalMs is < 100 or > 60000 || TtlSeconds is < 1 or > 3600 || IntervalMs >= TtlSeconds * 1000 ||
            Port == s.PC.Port || Port == s.EventMulticast?.Port ||
            (s.Discovery != null && (s.Discovery.Port != Port || s.Discovery.Multicast != Multicast)))
            throw new FormatException("Offer には Provide と UDP 専用 SD ポートが必要です。");
    }
}

// A single SD port owns multicast membership, offers and unicast responses.
// Subscription changes do not tear down the PC's service advertisement.
public sealed class SdPort : IAsyncDisposable
{
    readonly GroupSocket socket;
    readonly IPEndPoint destination, remote;
    readonly CancellationTokenSource stop = new();
    readonly SemaphoreSlim writer = new(1);
    readonly Dictionary<IPEndPoint, uint> sequence = [];
    readonly Task reader, advertising;
    readonly Action<string> log;
    readonly SdMessage? offer;
    readonly Channel<List<SdMessage>> inbox = Channel.CreateBounded<List<SdMessage>>(
        new BoundedChannelOptions(128) { FullMode = BoundedChannelFullMode.DropOldest });
    public long OffersSent => Interlocked.Read(ref count);
    long count;
    public string? Error => error;
    volatile string? error;
    internal SdPort(Station station, Action<string> logger)
    {
        log = logger;
        var ad = station.Offer;
        int port = ad?.Port ?? station.Discovery!.Port;
        destination = new(IPAddress.Parse(ad?.Multicast ?? station.Discovery!.Multicast!), port);
        remote = new(station.ECU.Socket.Address, port);
        if (ad != null) offer = new(SdKind.OfferService, station.PC.Service.Id, Convert.ToUInt16(ad.InstanceId, 16),
            station.PC.Version, ad.Minor, ad.TtlSeconds, station.PC.Socket);
        socket = new GroupSocket(station, destination, remote, true);
        reader = ReadAsync(stop.Token);
        advertising = ad == null ? Task.CompletedTask : AnnounceAsync(ad.IntervalMs, stop.Token);
    }
    internal void Clear() { for (int i = 0; i < 128 && inbox.Reader.TryRead(out _); i++) { } }
    internal async Task<List<SdMessage>> Receive(CancellationToken ct)
    {
        try { return await inbox.Reader.ReadAsync(ct); }
        catch (ChannelClosedException) { throw new IOException(error ?? "SD closed"); }
    }
    internal async Task Send(IPEndPoint to, SdMessage message, CancellationToken ct)
    {
        await writer.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var next = sequence.GetValueOrDefault(to);
            var data = message.Encode((ushort)(next % 65535 + 1), next < 65535);
            sequence[to] = next + 1;
            await socket.Send(data, to, ct).ConfigureAwait(false);
            if (message.Type == SdKind.OfferService && message.Ttl > 0) Interlocked.Increment(ref count);
            log($"SD  TX {message.Label} {to} {Convert.ToHexString(data)}");
        }
        finally { writer.Release(); }
    }
    void Fail(Exception ex)
    {
        error = ex.Message;
        log("SD error " + error);
        inbox.Writer.TryComplete();
        stop.Cancel();
    }
    async Task ReadAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var data = await socket.Read(ct).ConfigureAwait(false);
                List<SdMessage> messages;
                try { messages = SdMessage.Decode(data); }
                catch (FormatException) { continue; }
                foreach (var m in messages)
                {
                    log($"SD  RX {m.Label} TTL={m.Ttl}");
                    if (offer != null && m.Type == SdKind.FindService && m.Ttl != 0 && m.Service == offer.Service &&
                       (m.Instance == 65535 || m.Instance == offer.Instance) && (m.Major == 255 || m.Major == offer.Major) &&
                       (m.Detail == uint.MaxValue || m.Detail == offer.Detail))
                        await Send((data[16] & 0x40) != 0 ? remote : destination, offer, ct).ConfigureAwait(false);
                }
                inbox.Writer.TryWrite(messages);
            }
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Fail(ex); }
    }
    async Task AnnounceAsync(int ms, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(ms));
            do { await Send(destination, offer!, ct).ConfigureAwait(false); }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Fail(ex); }
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        await Task.WhenAll(reader, advertising).ConfigureAwait(false);
        if (offer != null)
        {
            using var deadline = new CancellationTokenSource(500);
            try { await Send(destination, offer with { Ttl = 0 }, deadline.Token).ConfigureAwait(false); }
            catch (Exception ex) { log("StopOfferService " + ex.Message); }
        }
        socket.Dispose();
        stop.Dispose();
    }
}
