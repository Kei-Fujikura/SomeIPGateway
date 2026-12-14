using System.Net.Sockets;

namespace SomeIP.Core;

public sealed record Connection(IPeer PC, IPeer? ECU) : IAsyncDisposable
{
    public SdPort? Sd { get; private set; }
    public CyclicSender[] Senders { get; private set; } = [];
    public static async Task<Connection> OpenAsync(Station s, Action<string> log, CancellationToken ct)
    {
        if (s.Interface != null) _ = NetworkBinding.Index(s.PC.Socket.Address, s.Interface);
        SdPort? sd = null;
        IWire? pc = null, ecu = null;
        try
        {
            if (s.Transport == "UDP")
            {
                pc = new Datagram(s.PC.Socket, s.ECU.Socket, s);
                if (s.Simulation) ecu = new Datagram(s.ECU.Socket, s.PC.Socket);
            }
            else
            {
                bool listen = s.Transport == "TCP-Listen";
                var host = listen ? s.PC : s.ECU;
                var caller = listen ? s.ECU : s.PC;
                using var listener = new TcpListener(host.Socket);
                if (s.Simulation || listen) listener.Start(1);
                if (s.Simulation || !listen)
                {
                    // Avoid TIME_WAIT collisions between repeated simulated TCP sessions.
                    var source = caller.Socket;
                    if (s.Simulation) source.Port = 0;
                    var active = await StreamWire.ConnectAsync(source, host.Socket, ct, s.Interface);
                    if (listen) ecu = active; else pc = active;
                }
                if (s.Simulation || listen)
                {
                    var accepted = await StreamWire.AcceptAsync(listener, caller.Socket.Address, ct);
                    if (listen) pc = accepted; else ecu = accepted;
                }
            }
            static Service[] Replies(Endpoint e) => e.Operations.Where(x => x.Type == Kind.Request).Select(x => x.Service).ToArray();
            if (s.Offer != null || (!s.Simulation && s.Discovery?.ReceiveMulticast == true)) sd = new(s, log);
            var link = new Connection(new Peer(pc!, s.PC.Client, !s.ClientOnly && (s.Simulation || s.Provide) ? Replies(s.PC) : [], m => log("PC   " + m), s.E2eP04),
                ecu == null ? null : new Peer(ecu, s.ECU.Client, Replies(s.ECU), m => log("ECU  " + m), s.E2eP04));
            link.Sd = sd;
            link.Senders = (s.Cyclic ?? []).Select(c => new CyclicSender(s, c, link.PC, log)).ToArray();
            return link;
        }
        catch { if (sd != null) await sd.DisposeAsync(); pc?.Dispose(); ecu?.Dispose(); throw; }
    }

    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(Senders.Select(x => x.DisposeAsync().AsTask()));
        if (Sd != null) await Sd.DisposeAsync();
        await Task.WhenAll(PC.DisposeAsync().AsTask(), ECU?.DisposeAsync().AsTask() ?? Task.CompletedTask);
    }
}
