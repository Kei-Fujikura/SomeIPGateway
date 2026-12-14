namespace SomeIP.Core;

public record CycleCounter(int ByteOffset, int BitOffset = 0, int Bits = 4, int Initial = 0, int? Max = null)
{
    int Mask => (1 << Bits) - 1;
    public void Validate(int size)
    {
        if (ByteOffset < 0 || ByteOffset >= size || BitOffset is < 0 or > 7 || Bits is < 1 or > 8 ||
           BitOffset + Bits > 8 || Initial < 0 || Initial > (Max ?? Mask) || (Max ?? Mask) > Mask)
            throw new FormatException("Counter のビット範囲または初期値が不正です。");
    }
    public int Write(byte[] data, int value)
    {
        data[ByteOffset] = (byte)((data[ByteOffset] & ~(Mask << BitOffset)) | (value << BitOffset));
        return value == (Max ?? Mask) ? 0 : value + 1;
    }
}

public record Cycle(string Operation, int IntervalMs, string? PayloadHex = null, CycleCounter? Counter = null)
{
    public byte[] Payload(SomeIP.Core.Operation op) => SomeIP.Core.Operation.Hex(PayloadHex ?? op.RequestHex);
    public void Validate(Station s)
    {
        var op = s.Outbound.SingleOrDefault(x => x.Name == Operation);
        if (op == null || IntervalMs is < 10 or > 3600000)
            throw new FormatException($"{s.Name} の周期操作 {Operation} または IntervalMs を確認してください。");
        var data = Payload(op);
        if (data.Length > s.Limit(op, op.Type))
            throw new FormatException("周期データが長すぎます。");
        Counter?.Validate(data.Length);
    }
}

public record CycleState(string Operation, int IntervalMs, long Sent = 0, string? LastPayloadHex = null,
    string? LastReplyHex = null, byte? ReturnCode = null, string? Error = null, long AppliedRevision = 0, Decoded? LastReply = null);

public sealed class CyclicSender : IAsyncDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly Task worker;
    volatile CycleState current;
    public CycleState State => current;
    sealed record Template(byte[] Payload, long Revision);
    readonly object updateLock = new();
    volatile Template template;

    public int PayloadLength => template.Payload.Length;

    public long Update(byte[] payload)
    {
        lock (updateLock)
        {
            if (payload.Length != PayloadLength) throw new ArgumentException("周期データ長が一致しません。");
            if (worker.IsCompleted || stop.IsCancellationRequested || current.Error != null)
                throw new InvalidOperationException("周期送信は停止しています。");
            template = new((byte[])payload.Clone(), template.Revision + 1);
            return template.Revision;
        }
    }

    public CyclicSender(Station s, Cycle cycle, IPeer peer, Action<string> log)
    {
        var op = s.Outbound.Single(x => x.Name == cycle.Operation);
        current = new(op.Name, cycle.IntervalMs);
        template = new(cycle.Payload(op), 0);
        worker = RunAsync();
        async Task RunAsync()
        {
            try
            {

                int value = cycle.Counter?.Initial ?? 0;
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(cycle.IntervalMs));
                while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false))
                {
                    var snapshot = template;
                    var data = (byte[])snapshot.Payload.Clone();
                    value = cycle.Counter?.Write(data, value) ?? 0;
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    limit.CancelAfter(s.TimeoutMs);
                    Packet? reply = null;
                    if (op.Type == Kind.Request)
                        reply = await peer.CallAsync(op.Service, data, TimeSpan.FromMilliseconds(s.TimeoutMs), limit.Token).ConfigureAwait(false);
                    else
                        await peer.SendOneWayAsync(op.Service, op.Type, data, limit.Token).ConfigureAwait(false);
                    current = current with
                    {
                        Sent = current.Sent + 1,
                        LastPayloadHex = Convert.ToHexString(data),
                        LastReplyHex = reply == null ? null : Convert.ToHexString(reply.Payload),
                        AppliedRevision = snapshot.Revision,
                        LastReply = reply is { Type: Kind.Response, Code: 0 } ? PayloadCodec.Decode(op.ResponseFields, reply.Payload) : null,
                        ReturnCode = reply?.Code
                    };
                    if (reply != null && (reply.Type == Kind.Error || reply.Code != 0))
                        throw new IOException($"SOME/IP RC 0x{reply.Code:X2}");
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                current = current with { Error = ex is OperationCanceledException ? "Timeout" : ex.Message };
                log($"周期送信停止 {op.Name} {current.Error}");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        await worker.ConfigureAwait(false);
        stop.Dispose();
    }
}
