using System.Net;
using System.Net.Sockets;
using SomeIP.Core;

public class CycleTests
{
    [Fact]
    public void FieldDoesNotAlterNeighborBits()
    {
        var counter = new CycleCounter(1, 2, 3, 4, 5);
        counter.Validate(2);
        byte[] data = [0x80, 0xe3];
        Assert.Equal(5, counter.Write(data, 4));
        Assert.Equal("80F3", Convert.ToHexString(data));
        Assert.Equal(0, counter.Write(data, 5));
        Assert.Equal("80F7", Convert.ToHexString(data));
        Assert.Throws<FormatException>(() => counter.Validate(1));
        Assert.Throws<FormatException>(() => (counter with { Bits = 7 }).Validate(2));
        Assert.Throws<FormatException>(() => (counter with { Max = 8 }).Validate(2));
    }

    [Fact]
    public async Task WireCounterContinuesWhileRequestWaitsAndStopsOnDispose()
    {
        using var deadline = new CancellationTokenSource(4000);
        using var ecu = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var station = Station.Load("stations.json")[0];
        var cycle = new Cycle("SampleCommand", 50, "AF00", new CycleCounter(0, 0, 4, 14));
        cycle.Validate(station);
        await using var peer = new Peer(new(IPAddress.Loopback, 0), (IPEndPoint)ecu.Client.LocalEndPoint!, 1,
            station.PC.Service, _ => { });
        using var cancel = new CancellationTokenSource();
        var pending = peer.CallAsync(station.ECU.Service, [], TimeSpan.FromSeconds(3), cancel.Token);
        Assert.Equal(Kind.Request, Packet.Decode((await ecu.ReceiveAsync(deadline.Token)).Buffer).Type);
        await using (var sender = new CyclicSender(station, cycle, peer, _ => { }))
        {
            foreach (var expected in new[] { "AE00", "AF00", "A000", "A100" })
            {
                var p = Packet.Decode((await ecu.ReceiveAsync(deadline.Token)).Buffer);
                Assert.Equal(Kind.NoReturn, p.Type);
                Assert.Equal(expected, Convert.ToHexString(p.Payload));
            }
        }
        Assert.False(pending.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        using var quiet = new CancellationTokenSource(160);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ecu.ReceiveAsync(quiet.Token).AsTask());
    }
    [Fact]
    public async Task UpdateWhileRunningPreservesCounter()
    {
        using var deadline = new CancellationTokenSource(4000);
        using var ecu = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var station = Station.Load("stations.json")[0];
        var cycle = new Cycle("SampleCommand", 60, "A000", new CycleCounter(0, 0, 4, 14));
        await using var peer = new Peer(new(IPAddress.Loopback, 0), (IPEndPoint)ecu.Client.LocalEndPoint!, 1,
            station.PC.Service, _ => { });
        await using var sender = new CyclicSender(station, cycle, peer, _ => { });
        async Task<byte[]> Read() => Packet.Decode((await ecu.ReceiveAsync(deadline.Token)).Buffer).Payload;
        Assert.Equal("AE00", Convert.ToHexString(await Read()));
        Assert.Throws<ArgumentException>(() => sender.Update([1]));
        byte[] replacement = [0xb0, 42];
        Assert.Equal(1, sender.Update(replacement));
        replacement[1] = 0;
        int counter = 15;
        while (true)
        {
            var msg = await Read();
            Assert.Equal(counter, msg[0] & 15);
            if ((msg[0] & 240) == 176) { Assert.Equal(42, msg[1]); break; }
            counter = (counter + 1) % 16;
        }
    }
}
