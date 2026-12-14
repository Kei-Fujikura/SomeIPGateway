using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SomeIP.Core;

public record GroupAddress(string Address, int Port)
{
    public IPEndPoint Endpoint => new(IPAddress.Parse(Address), Port);
    internal void Validate()
    {
        var addr = Endpoint.Address.GetAddressBytes();
        if (addr.Length != 4 || addr[0] is < 224 or > 239 || Port == 0) throw new FormatException("IPv4 multicast group/port");
    }
}

internal static class NetworkBinding
{
    public static int Index(IPAddress address, string? name)
    {
        var nic = NetworkInterface.GetAllNetworkInterfaces().SingleOrDefault(n =>
            (name == null || n.Name == name || n.Id.Equals(name, StringComparison.OrdinalIgnoreCase)) &&
            n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(address)));
        return nic?.GetIPProperties().GetIPv4Properties()?.Index ??
            throw new IOException("指定した PC.Address と NIC の組み合わせが見つかりません。");
    }
    public static void Pin(Socket socket, int index)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("NIC pinning requires Windows");
        socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder(index));
    }
}

// A wildcard bind is required for multicast. Accept only packets on the selected
// interface with the configured source, destination and port.
internal sealed class GroupSocket : IDisposable
{
    readonly Socket socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    readonly IPAddress local;
    readonly IPEndPoint source, group;
    readonly int index;
    readonly bool unicast;
    readonly byte[] receiveBuffer = new byte[65536];
    public GroupSocket(Station s, IPEndPoint destination, IPEndPoint expected, bool acceptUnicast)
    {
        local = s.PC.Socket.Address;
        group = destination;
        source = expected;
        unicast = acceptUnicast;
        try
        {
            index = NetworkBinding.Index(local, s.Interface);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, group.Port));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(group.Address, local));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
            if (OperatingSystem.IsWindows()) NetworkBinding.Pin(socket, index);
        }
        catch { Dispose(); throw; }
    }
    public async Task<byte[]> Read(CancellationToken ct)
    {
        var buffer = receiveBuffer;
        while (true)
        {
            var packet = await socket.ReceiveMessageFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), ct);
            var info = packet.PacketInformation;
            if (!source.Equals(packet.RemoteEndPoint) || info.Interface != index ||
                !(info.Address.Equals(group.Address) || unicast && info.Address.Equals(local))) continue;
            return buffer[..packet.ReceivedBytes];
        }
    }
    public async Task Send(byte[] bytes, IPEndPoint dest, CancellationToken ct) =>
        await socket.SendToAsync(bytes, SocketFlags.None, dest, ct);
    public void Dispose() => socket.Dispose();
}
