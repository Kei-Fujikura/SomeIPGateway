using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace SomeIP.Core;

public interface IWire : IDisposable
{
    Task<byte[]> ReceiveAsync(CancellationToken ct);
    Task WriteAsync(byte[] bytes, CancellationToken ct);
}

public sealed class Datagram : IWire
{
    readonly UdpClient socket = new(AddressFamily.InterNetwork);
    readonly GroupSocket? group;
    Task<byte[]>? single, multicast;
    public Datagram(IPEndPoint local, IPEndPoint remote, Station? station = null)
    {
        try
        {
            socket.ExclusiveAddressUse = true;
            socket.Client.Bind(local);
            if (station?.Interface != null) NetworkBinding.Pin(socket.Client, NetworkBinding.Index(local.Address, station.Interface));
            socket.Connect(remote);
            if (station?.EventMulticast != null) group = new(station, station.EventMulticast.Endpoint, remote, false);
        }
        catch { Dispose(); throw; }
    }

    async Task<byte[]> Unicast(CancellationToken ct) => (await socket.ReceiveAsync(ct).ConfigureAwait(false)).Buffer;
    public async Task<byte[]> ReceiveAsync(CancellationToken ct)
    {
        if (group == null) return await Unicast(ct);
        while (true)
        {
            single ??= Unicast(ct);
            multicast ??= group.Read(ct);
            var ready = await Task.WhenAny(multicast, single);
            if (ready == single) { single = null; return await ready; }
            multicast = null;
            var data = await ready;
            try
            {
                var p = Packet.Decode(data);
                if (p.Type == Kind.Notification && p.Method >= 0x8000 && p.Service != 0xffff) return data;
            }
            catch (FormatException) { }
        }
    }
    public async Task WriteAsync(byte[] bytes, CancellationToken ct)
    {
        if (bytes.Length > 1408) throw new ArgumentException("UDP のデータ部は 1392 バイトまでです。");
        await socket.SendAsync(bytes, ct).ConfigureAwait(false);
    }
    public void Dispose() { group?.Dispose(); socket.Dispose(); }
}

public sealed class StreamWire : IWire
{
    readonly TcpClient socket;
    readonly NetworkStream stream;
    readonly SemaphoreSlim writer = new(1);
    StreamWire(TcpClient connected)
    {
        socket = connected;
        socket.NoDelay = true;
        stream = socket.GetStream();
    }

    public static async Task<StreamWire> ConnectAsync(IPEndPoint local, IPEndPoint remote, CancellationToken ct, string? nic = null)
    {
        var tcp = new TcpClient(local);
        try
        {
            if (nic != null) NetworkBinding.Pin(tcp.Client, NetworkBinding.Index(local.Address, nic));
            await tcp.ConnectAsync(remote, ct).ConfigureAwait(false);
            return new(tcp);
        }
        catch { tcp.Dispose(); throw; }
    }

    public static async Task<StreamWire> AcceptAsync(TcpListener listener, IPAddress allowed, CancellationToken ct)
    {
        while (true)
        {
            var incoming = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            if (((IPEndPoint)incoming.Client.RemoteEndPoint!).Address.Equals(allowed))
                return new(incoming);
            incoming.Dispose();
        }
    }

    public static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        byte[] prefix = new byte[8];
        await stream.ReadExactlyAsync(prefix, ct).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadUInt32BigEndian(prefix.AsSpan(4));
        if (length is < 8 or > Packet.MaxPayload + 8)
            throw new InvalidDataException("TCP フレーム長が範囲外です。");
        var data = new byte[length + 8];
        prefix.CopyTo(data, 0);
        await stream.ReadExactlyAsync(data.AsMemory(8), ct).ConfigureAwait(false);
        return data;
    }

    public Task<byte[]> ReceiveAsync(CancellationToken ct) => ReadFrameAsync(stream, ct);
    public async Task WriteAsync(byte[] bytes, CancellationToken ct)
    {
        await writer.WaitAsync(ct).ConfigureAwait(false);
        try { await stream.WriteAsync(bytes, ct).ConfigureAwait(false); }
        catch { Dispose(); throw; } // Never continue on a partially written frame.
        finally { writer.Release(); }
    }
    public void Dispose() => socket.Dispose();
}
