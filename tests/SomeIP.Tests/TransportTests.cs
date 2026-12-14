using SomeIP.Core;
using System.Net;
using System.Net.Sockets;

public class TransportTests
{
    static readonly TimeSpan Deadline = TimeSpan.FromSeconds(3);

    [Theory]
    [InlineData("TCP")]
    [InlineData("TCP-Listen")]
    [InlineData("UDP")]
    public async Task DuplexAndEvents(string mode)
    {
        using var limit = new CancellationTokenSource(5000);
        var station = Station.Load("stations.json")[0];
        // Reserve ephemeral ports for this fixture only.
        int a, b;
        using (var first = new TcpListener(IPAddress.Loopback, 0))
        using (var second = new TcpListener(IPAddress.Loopback, 0))
        {
            first.Start(); second.Start();
            a = ((IPEndPoint)first.LocalEndpoint).Port;
            b = ((IPEndPoint)second.LocalEndpoint).Port;
        }
        station = station with { Transport = mode, PC = station.PC with { Port = a }, ECU = station.ECU with { Port = b } };
        var notification = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var link = await Connection.OpenAsync(station, line =>
        {
            if (line.Contains("PC   受信 1234/8001  HEX 00FE")) notification.TrySetResult();
            if (line.Contains("ECU  受信 1234/0003  HEX 01")) command.TrySetResult();
        }, limit.Token);
        var ops = station.ECU.Operations;
        var result = await Task.WhenAll(link.PC.CallAsync(ops[1].Service, [], Deadline),
            link.ECU!.CallAsync(station.PC.Service, [], Deadline));
        Assert.Equal("00FD", Convert.ToHexString(result[0].Payload));
        Assert.Equal("A001", Convert.ToHexString(result[1].Payload));
        await link.PC.SendOneWayAsync(ops[2].Service, Kind.NoReturn, [1], limit.Token);
        await link.ECU.SendOneWayAsync(ops[3].Service, Kind.Notification, [0, 254], limit.Token);
        await Task.WhenAll(notification.Task, command.Task).WaitAsync(limit.Token);
    }

    [Fact]
    public async Task StreamBoundaries()
    {
        var bytes = new Packet(1, 2, 3, 4, 1, Kind.Request, 0, new byte[5000]).Encode();
        using var source = new MemoryStream([.. bytes, .. bytes, 0]);
        Assert.Equal(bytes, await StreamWire.ReadFrameAsync(source, default));
        Assert.Equal(bytes, await StreamWire.ReadFrameAsync(source, default));
        await Assert.ThrowsAsync<EndOfStreamException>(() => StreamWire.ReadFrameAsync(source, default));
        using var corrupt = new MemoryStream([0, 0, 0, 0, 255, 255, 255, 255]);
        await Assert.ThrowsAsync<InvalidDataException>(() => StreamWire.ReadFrameAsync(corrupt, default));
    }

    [Fact]
    public async Task TwoMessagesInDatagram()
    {
        using var cts = new CancellationTokenSource(3000);
        using var remote = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var svc = new Service(1, 2, 1, [3]);
        await using var peer = new Peer(new(IPAddress.Loopback, 0), (IPEndPoint)remote.Client.LocalEndPoint!, 3, svc, _ => { });
        var task = peer.CallAsync(svc, [], Deadline);
        var msg = await remote.ReceiveAsync(cts.Token);
        var reply = svc.Reply(Packet.Decode(msg.Buffer));
        var note = reply with { Type = Kind.Notification, Method = 0x8001, Client = 0 };
        byte[] combined = [.. note.Encode(), .. reply.Encode()];
        await remote.SendAsync(combined, msg.RemoteEndPoint);
        Assert.Equal(3, (await task).Payload.Single());
    }
    [Fact]
    public async Task HandbookExample()
    {
        var path = Path.GetTempFileName();
        try
        {
            var html = File.ReadAllText("Guide.html");
            var json = html.Split("<pre>[{")[1].Split("</pre>")[0];
            File.WriteAllText(path, "[{" + json);
            var s = Station.Load(path).Single();
            Assert.True(s.Simulation);
            using var timeout = new CancellationTokenSource(5000);
            await using var conn = await Connection.OpenAsync(s, _ => { }, timeout.Token);
            var reply = await conn.PC.CallAsync(s.ECU.Service, [], Deadline);
            Assert.Equal("00FD", Convert.ToHexString(reply.Payload));
        }
        finally { File.Delete(path); }
    }
}
