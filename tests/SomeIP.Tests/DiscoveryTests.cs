using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using SomeIP.Core;

public class DiscoveryTests
{
    const string Offer = "FFFF8100000000300000000101010200C000000000000010010000101234000101000006000000000000000C000904007F00000100117D03";
    [Fact]
    public void OfferWireFormat()
    {
        var offer = new SdMessage(SdKind.OfferService, 0x1234, 1, 1, 0, 6, new(IPAddress.Loopback, 32003));
        Assert.Equal(Offer, Convert.ToHexString(offer.Encode(1)));
        Assert.Equal(offer, Assert.Single(SdMessage.Decode(Convert.FromHexString(Offer))));
    }

    [Theory]
    [InlineData(23, 15)]
    [InlineData(25, 1)]
    [InlineData(43, 13)]
    [InlineData(45, 8)]
    [InlineData(14, 0)]
    public void RejectMalformed(int index, byte value)
    {
        var bytes = Convert.FromHexString(Offer);
        bytes[index] = value;
        Assert.Throws<FormatException>(() => SdMessage.Decode(bytes));
    }

    static Station Sample()
    {
        var station = Station.Load("stations.json").Single(s => s.Name == "ST-03");
        Assert.True(station.Simulation);
        return station with { Discovery = station.Discovery! with { TtlSeconds = 2, IntervalMs = 150 } };
    }

    sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long GetTimestamp() => Seconds * TimestampFrequency;
    }

    [Fact]
    public void ObservedOffersExpireRenewAndWithdrawIndependently()
    {
        var clock = new Clock();
        var list = new OfferList(clock);
        var s = Sample();
        var first = SdMessage.Decode(Convert.FromHexString(Offer)).Single();
        var second = first with { Instance = 2 };
        list.Observe([first, second, first with { Type = SdKind.FindService }]);
        Assert.Equal(2, list.Current().Length);
        Assert.Single(list.Current().Where(x => x.Matches(s)));
        clock.Seconds = 4;
        list.Observe([second]);
        clock.Seconds = 6;
        Assert.Equal(second, Assert.Single(list.Current()).Message);
        list.Observe([second with { Ttl=0, Endpoint=null }]);
        Assert.Empty(list.Current());
    }

    [Fact]
    public async Task RenewAndStop()
    {
        var s = Sample();
        var lines = new ConcurrentQueue<string>();
        await using var link = await Connection.OpenAsync(s, lines.Enqueue, default);
        await using (var sd = new Subscription(s, link, lines.Enqueue))
        {
            using var timeout = new CancellationTokenSource(5000);
            while (lines.Count(x => x.Contains("RX SubscribeEventgroupAck")) < 2 || sd.Count < 2)
                await Task.Delay(25, timeout.Token);
            Assert.Contains(lines, x => x.Contains("RX OfferService"));
        }
        Assert.Contains(lines, x => x.Contains("TX StopSubscribeEventgroup  TTL=0"));
        await Task.Delay(100);
        int original = lines.Count;
        await Task.Delay(350);
        Assert.Equal(original, lines.Count);
    }

    [Theory]
    [InlineData("wrong", "時間切れ")]
    [InlineData("deny", "Nack")]
    [InlineData("withdraw", "サービス提供停止")]
    public async Task IndependentProvider(string scenario, string error)
    {
        var s = Sample() with { TimeoutMs = 500 };
        using var timeout = new CancellationTokenSource(4000);
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, s.Discovery!.SimulationPort));
        await using var link = await Connection.OpenAsync(s, _ => { }, default);
        await using var sd = new Subscription(s, new Connection(link.PC, null), _ => { });
        var request = await server.ReceiveAsync(timeout.Token);
        var offer = Convert.FromHexString(Offer);
        if (scenario == "wrong") offer[^1] = 4;
        await server.SendAsync(offer, request.RemoteEndPoint);
        if (scenario != "wrong")
        {
            var sub = SdMessage.Decode((await server.ReceiveAsync(timeout.Token)).Buffer).Single();
            Assert.Equal(SdKind.SubscribeEventgroup, sub.Type);
            Assert.Equal(s.PC.Socket, sub.Endpoint);
            var ack = sub with { Type = SdKind.SubscribeEventgroupAck, Endpoint = null, Ttl = scenario == "deny" ? 0 : 2 };
            await server.SendAsync(ack.Encode(2), request.RemoteEndPoint);
            if (scenario == "withdraw")
                await server.SendAsync((SdMessage.Decode(offer).Single() with { Ttl = 0 }).Encode(3), request.RemoteEndPoint);
        }
        while (!sd.Finished) await Task.Delay(10, timeout.Token);
        Assert.Contains(error, sd.Status);
        if(scenario=="withdraw") Assert.Empty(sd.CurrentOffers);
        else Assert.Equal(scenario=="deny",Assert.Single(sd.CurrentOffers).Matches(s));
        Assert.Equal(0, sd.Count);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoGroupsShareLeaseAndReleaseBoth(bool deny)
    {
        var s = Sample();
        var extra = new Operation("Voltage", "1234", "8002", 1, "", Kind.Notification, "04E2");
        s = s with
        {
            ECU = s.ECU with { Additional = [.. s.ECU.Additional!, extra] },
            Discovery = s.Discovery! with { AdditionalGroups = [new("0002", ["8002"])] }
        };
        using var limit = new CancellationTokenSource(6000);
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, s.Discovery.SimulationPort));
        await using var link = await Connection.OpenAsync(s, _ => { }, default);
        var remote = new IPEndPoint(IPAddress.Loopback, s.Discovery.Port);
        ushort session = 0;
        async Task<SdMessage> Next() => SdMessage.Decode((await server.ReceiveAsync(limit.Token)).Buffer).Single();
        async Task Respond(SdMessage m) => await server.SendAsync(m.Encode(++session), remote, limit.Token);
        await using (var sub = new Subscription(s, new Connection(link.PC, null), _ => { }))
        {
            for (int renewal = 0; renewal < (deny ? 1 : 2); renewal++)
            {
                var find = await Next();
                Assert.Equal(SdKind.FindService, find.Type);
                await Respond(find with { Type = SdKind.OfferService, Endpoint = s.ECU.Socket });
                var a = await Next();
                var b = await Next();
                Assert.Equal(1u, a.Detail);
                Assert.Equal(2u, b.Detail);
                await Respond(b with { Type = SdKind.SubscribeEventgroupAck, Endpoint = null });
                if (renewal == 0) Assert.False(sub.Active);
                await Respond(a with { Type = SdKind.SubscribeEventgroupAck, Endpoint = null, Ttl = deny ? 0 : 2 });
                if (deny)
                {
                    while (!sub.Finished) await Task.Delay(10, limit.Token);
                    Assert.Contains("Nack", sub.Status);
                    Assert.False(sub.Active);
                }
                else while (!sub.Active) await Task.Delay(10, limit.Token);
            }
        }
        var stopA = await Next();
        var stopB = await Next();
        Assert.Equal(0, stopA.Ttl);
        Assert.Equal(0, stopB.Ttl);
        Assert.Equal(1u, stopA.Detail);
        Assert.Equal(2u, stopB.Detail);
    }
}
