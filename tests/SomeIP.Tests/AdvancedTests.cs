using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using SomeIP.Core;
using Xunit;

public class AdvancedTests
{
    static readonly Field[] Layout = [
        new("label","Utf8",Length:24,LengthBytes:1),
        new("readings","Array",Length:4,LengthBytes:2,Element:
            new("point","Struct",LengthBytes:1,Fields:[new("id","UInt8"),new("value","Int16","LE",0.1m)])),
        new("tail","Bytes",Length:16,LengthBytes:1)];

    [Fact]
    public void NestedFrame()
    {
        const string text = """{"label":"車","readings":[{"id":1,"value":25.3},{"id":2,"value":-1.2}],"tail":"AABB"}""";
        var bytes = PayloadCodec.Encode(Layout, JsonSerializer.Deserialize<JsonElement>(text));
        Assert.Equal("03E8BB8A00080301FD000302F4FF02AABB", Convert.ToHexString(bytes));
        var decoded = PayloadCodec.Decode(Layout, bytes);
        Assert.Null(decoded.Error);
        Assert.Equal(bytes, PayloadCodec.Encode(Layout, JsonSerializer.SerializeToElement(decoded.Values)));
        for (int n = 0; n < bytes.Length; n++) Assert.NotNull(PayloadCodec.Decode(Layout, bytes[..n]).Error);
        bytes[5] = 7;
        Assert.NotNull(PayloadCodec.Decode(Layout, bytes).Error);
        Assert.Throws<FormatException>(() => PayloadCodec.Encode([Layout[0] with { Length = 1 }],
            JsonSerializer.Deserialize<JsonElement>("""{"label":"車"}""")));
    }

    [Fact]
    public void FixedAndVariableArrays()
    {
        Field[] schema = [new("x","Array",Length:2,Element:new("v","UInt8")),
            new("y","Array",Length:3,LengthBytes:4,Element:new("z","UInt16"))];
        Assert.Equal("FF0000000000", Convert.ToHexString(PayloadCodec.Encode(schema,
            JsonSerializer.Deserialize<JsonElement>("""{"x":[255,0],"y":[]}"""))));
        Assert.NotNull(PayloadCodec.Decode(schema, [255, 0, 255, 255, 255, 255]).Error);
        Assert.NotNull(PayloadCodec.Decode(schema, [255, 0, 0, 0, 0, 8, 0, 1, 0, 2, 0, 3, 0, 4]).Error);
    }

    [Fact]
    public void CrcDataIdAndCounter()
    {
        Assert.Equal(0x1697d06au, Protection.Crc32P4("123456789"u8));
        var rule = new P04("1234", "0001", Kind.Request, "01234567");
        var sender = new Protection([rule]);
        var receiver = new Protection([rule]);
        var original = new Packet(0x1234, 1, 1, 1, 1, Kind.Request, 0, [0, 253]);
        var frame = sender.Protect(original);
        Assert.Equal("000E00000123456739F8905200FD", Convert.ToHexString(frame.Payload));
        foreach (var index in new[] { 0, 4, 8, 12 })
        {
            var bad = frame.Payload.ToArray();
            bad[index] ^= 1;
            Assert.Null(receiver.Verify(frame with { Payload = bad }));
        }
        Assert.Equal(original.Payload, receiver.Verify(frame)!.Payload);
        Assert.Null(receiver.Verify(frame));
        Assert.Equal(5, receiver.Rejected);
        var wrap = new Protection([rule with { Initial = 65535 }]);
        Assert.NotNull(wrap.Verify(wrap.Protect(original)));
        Assert.NotNull(wrap.Verify(wrap.Protect(original)));
    }

    [Fact]
    public void MulticastOption()
    {
        var ack = new SdMessage(SdKind.SubscribeEventgroupAck, 0x1234, 1, 1, 1, 6,
            new(IPAddress.Parse("239.254.8.12"), 33519), true);
        var data = ack.Encode(1);
        Assert.Equal(0x14, data[46]);
        Assert.Equal(ack, SdMessage.Decode(data).Single());
    }

    [Fact]
    public async Task LoopbackMulticastNotification()
    {
        using var time = new CancellationTokenSource(3000);
        using var source = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        source.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, IPAddress.Loopback.GetAddressBytes());
        source.MulticastLoopback = true;
        var group = new GroupAddress("239.254.8.12", 33519);
        var s = Station.Load("stations.json")[0] with { Simulation = false, ExternalLoopback = true, EventMulticast = group };
        using var wire = new Datagram(new(IPAddress.Loopback, 0), (IPEndPoint)source.Client.LocalEndPoint!, s);
        var receive = wire.ReceiveAsync(time.Token);
        var p = new Packet(0x1234, 0x8001, 0, 1, 1, Kind.Notification, 0, [0, 254]);
        await source.SendAsync((p with { Type = Kind.Request }).Encode(), group.Endpoint);
        await source.SendAsync(p.Encode(), group.Endpoint);
        Assert.Equal(p.Encode(), await receive);
    }

    [Fact]
    public async Task LoopbackOffer()
    {
        var flags = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var s = Station.Load("stations.json")[0] with
        {
            Simulation = false,
            ExternalLoopback = true,
            Provide = true,
            Offer = new("0001", "239.254.8.14", 33520, IntervalMs: 150)
        };
        await using (var link = await Connection.OpenAsync(s, flags.Enqueue, default))
        {
            using var time = new CancellationTokenSource(3000);
            while (link.Sd!.OffersSent < 2 && link.Sd.Error == null) await Task.Delay(20, time.Token);
            Assert.Null(link.Sd.Error);
        }
        Assert.Contains(flags, x => x.Contains("StopOfferService"));
        Assert.Contains(flags, x => x.Contains("RX OfferService"));
    }
}
