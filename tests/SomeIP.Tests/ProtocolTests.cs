using System.Net;
using System.Net.Sockets;
using SomeIP.Core;

public class ProtocolTests
{
    readonly Packet p = new(0x1234, 1, 0x101, 2, 1, Kind.Request, 0, [0xab, 0xcd]);

    [Fact]
    public void WireFormat()
    {
        const string hex = "123400010000000A0101000201010000ABCD";
        Assert.Equal(hex, Convert.ToHexString(p.Encode()));
        Assert.Equal(p.Encode(), Packet.Decode(Convert.FromHexString(hex)).Encode());
        Assert.Throws<FormatException>(() => Packet.Decode(p.Encode()[..^1]));
    }

    [Fact]
    public void Correlation()
    {
        var ok = p with { Type = Kind.Response };
        Assert.True(ok.Matches(p));
        Assert.False(ok.Matches(p with { Session = 3 }));
        Assert.False(ok.Matches(p with { Client = 3 }));
        Assert.False(ok.Matches(p with { Service = 3 }));
        Assert.False(ok.Matches(p with { Version = 3 }));
        Assert.False(ok.Matches(p with { Method = 3 }));
    }

    static IPEndPoint Free()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return (IPEndPoint)socket.Client.LocalEndPoint!;
    }

    [Fact]
    public async Task SimultaneousCallsOnTwoStations()
    {
        var stations = Station.Load("stations.json");
        await Task.WhenAll(stations.Select(async s =>
        {
            var a = Free();
            var b = Free();
            while (b.Equals(a)) b = Free();
            await using var pc = new Peer(a, b, 1, s.PC.Service, _ => { });
            await using var ecu = new Peer(b, a, 2, s.ECU.Service, _ => { });
            var timeout = TimeSpan.FromSeconds(3);
            var calls = await Task.WhenAll(pc.CallAsync(s.ECU.Service, [], timeout),
                ecu.CallAsync(s.PC.Service, [], timeout));
            Assert.Equal(s.ECU.Service.Value, calls[0].Payload);
            Assert.Equal(s.PC.Service.Value, calls[1].Payload);
            var error = await pc.CallAsync(s.ECU.Service with { Method = 4 }, [], timeout);
            Assert.Equal(Kind.Error, error.Type);
            Assert.Equal(3, error.Code);
        }));
    }

    [Fact]
    public async Task TimeoutAndLateResponse()
    {
        using var remote = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var service = new Service(1, 1, 1, [1]);
        await using var pc = new Peer(Free(), (IPEndPoint)remote.Client.LocalEndPoint!, 1, service, _ => { });
        await Assert.ThrowsAsync<TimeoutException>(() => pc.CallAsync(service, [], TimeSpan.FromMilliseconds(150)));
        using var limit = new CancellationTokenSource(3000);
        var late = await remote.ReceiveAsync(limit.Token);
        var next = pc.CallAsync(service, [], TimeSpan.FromSeconds(2));
        var valid = await remote.ReceiveAsync(limit.Token);
        await remote.SendAsync(service.Reply(Packet.Decode(late.Buffer)).Encode(), late.RemoteEndPoint);
        var request = Packet.Decode(valid.Buffer);
        await remote.SendAsync(service.Reply(request).Encode(), valid.RemoteEndPoint);
        Assert.Equal(request.Session, (await next).Session);
    }
    [Fact]
    public async Task SameDestinationAndReversedReplies()
    {
        using var ecu = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var target = (IPEndPoint)ecu.Client.LocalEndPoint!;
        var svc = new Service(0x1234, 1, 1, []);
        await using var one = new Peer(new(IPAddress.Loopback, 0), target, 1, svc, _ => { });
        await using var two = new Peer(new(IPAddress.Loopback, 0), target, 2, svc, _ => { });
        using var limit = new CancellationTokenSource(3000);
        var calls = new[] { one, two }.Select(peer =>
            peer.CallAsync(svc, [], TimeSpan.FromSeconds(2))).ToArray();
        var a = await ecu.ReceiveAsync(limit.Token);
        var b = await ecu.ReceiveAsync(limit.Token);
        Assert.NotEqual(a.RemoteEndPoint, b.RemoteEndPoint);
        foreach (var datagram in new[] { b, a })
        {
            var request = Packet.Decode(datagram.Buffer);
            var reply = svc.Reply(request) with { Payload = [(byte)request.Client] };
            await ecu.SendAsync(reply.Encode(), datagram.RemoteEndPoint);
        }
        var responses = await Task.WhenAll(calls);
        Assert.Equal(1, responses[0].Payload.Single());
        Assert.Equal(2, responses[1].Payload.Single());
    }

    [Fact]
    public void RejectDuplicateRealTargets()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, File.ReadAllText("stations.json")
                .Replace("127.0.0.1", "192.0.2.1").Replace("true", "false"));
            Assert.Contains("VLAN", Assert.Throws<FormatException>(() => Station.Load(path)).Message);
        }
        finally { File.Delete(path); }
    }
}

