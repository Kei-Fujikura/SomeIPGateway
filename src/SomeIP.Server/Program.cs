using System.Text.Json;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;
using SomeIP.Core;

if (args.Length>0 && args[0]=="--validate")
{
    if (args.Length<2)
    {
        Console.Error.WriteLine("--validate に続けて .xlsx または .json のパスを指定してください。");
        Environment.ExitCode=2;
        return;
    }
    foreach (var path in args.Skip(1))
    {
        try
        {
            var stations=Station.Load(path);
            Console.WriteLine($"OK  {path}");
            foreach(var s in stations)
            {
                var mode=s.Simulation ? "模擬" : s.ExternalLoopback ? "外部ループバック" : "実機";
                var events=s.ECU.Operations.Where(o=>o.Type==Kind.Notification).ToArray();
                Console.WriteLine($"  {s.Name}  {mode}  {s.Transport}  送信 {s.Outbound.Length}  周期 {s.Cyclic?.Length??0}  通知 {events.Length}");
                if (s.Discovery is {} d)
                {
                    var op=d.Event(s);
                    Console.WriteLine($"  購読先  Service {op.ServiceId}  版 {op.Version}  Instance {d.InstanceId}");
                }
            }
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine($"NG  {path}  {ex.Message}");
            Environment.ExitCode=1;
        }
    }
    return;
}
try { await ServerHost.Build(args).RunAsync(); }
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    Environment.ExitCode = 1;
}

public static class ServerHost
{
    public static WebApplication Build(string[] args, string? testKey = null, System.Security.Cryptography.X509Certificates.X509Certificate2? testCertificate = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        var path = builder.Configuration["stations"] ?? Path.Combine(AppContext.BaseDirectory, "stations.json");
        var stations = Station.Load(path);
        bool allowSimulation = builder.Configuration.GetValue("allowSimulation", false);
        if (stations.Any(s => s.Simulation != allowSimulation))
            throw new InvalidOperationException(allowSimulation
                ? "内蔵テストでは Simulation=true の設定だけを指定してください。"
                : "ゲートウェイは Simulation=false 専用です。--stations で接続先を指定してください。内蔵テスト専用起動は --allowSimulation true です。");
        var key = testKey ?? Environment.GetEnvironmentVariable("SOMEIP_API_KEY");
        if (stations.Any(s => !s.Simulation) && string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("ゲートウェイには環境変数 SOMEIP_API_KEY が必要です。");
        int port = builder.Configuration.GetValue("port", 5187);
        var address = IPAddress.Parse(builder.Configuration["bind"] ?? "127.0.0.1");
        if (address.AddressFamily != AddressFamily.InterNetwork || address.GetAddressBytes()[0] is 0 or >= 224)
            throw new InvalidOperationException("待受 NIC の IPv4 を指定してください。");
        var remote = !IPAddress.IsLoopback(address);
        var tls = remote || builder.Configuration.GetValue("tls", false);
        var certificate = Environment.GetEnvironmentVariable("SOMEIP_PFX");
        if (tls && (string.IsNullOrWhiteSpace(key) || (testCertificate == null && string.IsNullOrWhiteSpace(certificate))))
            throw new InvalidOperationException("HTTPS には SOMEIP_API_KEY と SOMEIP_PFX が必要です。");
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(address, port, listen =>
            {
                if (tls && testCertificate != null) listen.UseHttps(testCertificate);
                else if (tls) listen.UseHttps(certificate!, Environment.GetEnvironmentVariable("SOMEIP_PFX_PASSWORD"));
            });
            k.Limits.MaxRequestBodySize = 262144;
        });
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            o.SerializerOptions.Converters.Add(new InvocationConverter());
        });
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        var app = builder.Build();
        var lanes = stations.ToDictionary(s => s.Name, s => new Lane(s));
        app.Use(async (ctx, next) =>
        {
            if ((!remote && ctx.Request.Host.Host != "localhost" && ctx.Request.Host.Host != address.ToString()) || ctx.Request.Headers.ContainsKey("Origin"))
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            if (!string.IsNullOrWhiteSpace(key) && ctx.Request.Headers["X-Api-Key"].ToString() != key)
            {
                ctx.Response.StatusCode = 401;
                return;
            }
            await next(ctx);
        });

        var api = app.MapGroup("/api/v1/stations");
        api.MapGet("", () => stations.Select(s => new
        {
            s.Name,
            s.Transport,
            s.Simulation,
            discovery = s.Discovery != null,
            s.ExternalLoopback,
            s.Interface,
            s.EventMulticast,
            s.Offer,
            protectedMessages = s.E2eP04?.Select(r => new { r.ServiceId, r.MethodId, type = r.Type.ToString(), r.Version }),
            cycles = s.Cyclic?.Length ?? 0,
            operations = s.Outbound.Select(o => new { o.Name, type = o.Type.ToString(), o.ServiceId, o.MethodId, o.Version, o.RequestHex, o.RequestFields, o.ResponseFields }),
            events = s.ECU.Operations.Where(o => o.Type == Kind.Notification).Select(o => new { o.Name, o.ServiceId, eventId = o.MethodId, o.Version, fields = o.RequestFields }),
            groups = s.Discovery?.Groups(s).Select(g => new { group = g.Key.ToString("X4"), eventIds = g.Value.Select(o => o.MethodId) })
        }));
        api.MapGet("/{id}", (string id, CancellationToken ct) => Run(id, l => Task.FromResult(l.Status()), ct));
        api.MapPost("/{id}/start", (string id, CancellationToken ct) => Run(id, l => l.Start(ct), ct));
        api.MapPost("/{id}/stop", (string id, CancellationToken ct) => Run(id, l => l.Stop(), ct));
        api.MapPost("/{id}/invoke", (string id, Invocation body, CancellationToken ct) => Run(id, l => l.Invoke(body, ct), ct));
        api.MapPost("/{id}/cycles/update", (string id, Invocation body, CancellationToken ct) => Run(id, l => Task.FromResult(l.UpdateCycle(body)), ct));
        api.MapGet("/{id}/events", (string id, string? serviceId, string? eventId, byte? version, CancellationToken ct) =>
            Run(id, l => Task.FromResult(l.Events(serviceId, eventId, version)), ct));
        api.MapPost("/{id}/subscribe", (string id, string? group, CancellationToken ct) => Run(id, l => l.Subscribe(group), ct));
        api.MapPost("/{id}/unsubscribe", (string id, CancellationToken ct) => Run(id, l => l.Unsubscribe(), ct));

        async Task<IResult> Run(string id, Func<Lane, Task<IResult>> action, CancellationToken ct)
        {
            if (!lanes.TryGetValue(id, out var lane)) return Results.NotFound(new { error = "unknown_station" });
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, app.Lifetime.ApplicationStopping);
            try
            {
                if (!await lane.Gate.WaitAsync(0, limit.Token)) return Results.Conflict(new { error = "station_busy" });
                try { return await action(lane); }
                finally { lane.Gate.Release(); }
            }
            catch (Exception e) when (e is OperationCanceledException or TimeoutException)
            {
                return Results.Json(new { error = "timeout_or_cancelled" }, statusCode: 504);
            }
            catch (Exception e) when (e is SocketException or IOException)
            {
                return Results.Json(new { error = "transport_error", detail = e.Message }, statusCode: 502);
            }
        }

        Console.WriteLine($"SomeIPGateway {(allowSimulation ? "SELF-TEST" : "GATEWAY")}  {(tls ? "https" : "http")}://{address}:{port}/api/v1/stations  ({stations.Length} stations)");
        app.Lifetime.ApplicationStopped.Register(() =>
        {
            StopAll().GetAwaiter().GetResult();
        });
        return app;

        async Task StopAll()
        {
            await Task.WhenAll(lanes.Values.Select(async lane =>
            {
                await lane.Gate.WaitAsync();
                try { await lane.Stop(); }
                finally { lane.Gate.Release(); }
            }));
        }

    }
}

sealed class InvocationConverter : JsonConverter<Invocation>
{
    private static readonly JsonSerializerOptions Input = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public override Invocation Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return StrictJson.Read<Invocation>(doc.RootElement, Input);
    }

    public override void Write(Utf8JsonWriter writer, Invocation value, JsonSerializerOptions options)
        => JsonSerializer.Serialize(writer, value, Input);
}

record Invocation(string Operation, string? PayloadHex = null, JsonElement Values = default)
{
    public byte[] Payload(Operation op, bool requireExplicit = false)
    {
        if (Values.ValueKind != JsonValueKind.Undefined)
        {
            if (PayloadHex != null) throw new FormatException("values と payloadHex は同時に指定できません。");
            if (op.RequestFields == null) throw new FormatException("RequestFields が未定義です。");
            return PayloadCodec.Encode(op.RequestFields, Values);
        }
        if (requireExplicit && PayloadHex == null) throw new FormatException("values または payloadHex が必要です。");
        try { return SomeIP.Core.Operation.Hex(PayloadHex ?? op.RequestHex); }
        catch (FormatException) { throw new FormatException("invalid_hex"); }
    }
}

sealed class Lane(Station s)
{
    public SemaphoreSlim Gate { get; } = new(1);
    Connection? link;
    Subscription? sub;
    volatile EventValue? latest;
    record EventValue(string ServiceId, string EventId, string PayloadHex, DateTimeOffset ReceivedUtc,
        byte Version, string? Name, long Count, Dictionary<string, object>? Values, string? DecodeError);
    readonly Dictionary<(ushort, ushort, byte), Operation> known = s.ECU.Operations
        .Where(o => o.Type == Kind.Notification).ToDictionary(o => (o.Service.Id, o.Service.Method, o.Version));
    readonly Dictionary<(ushort, ushort, byte), EventValue> events = new();
    string[] selected = [];
    public IResult Events(string? serviceId, string? eventId, byte? version)
    {
        lock (events) return Results.Ok(events.Values
            .Where(e => (serviceId == null || e.ServiceId.Equals(serviceId, StringComparison.OrdinalIgnoreCase)) &&
                (eventId == null || e.EventId.Equals(eventId, StringComparison.OrdinalIgnoreCase)) &&
                (version == null || e.Version == version))
            .OrderBy(e => e.ServiceId).ThenBy(e => e.EventId).ThenBy(e => e.Version).ToArray());
    }
    void ClearEvents()
    {
        lock (events) { events.Clear(); latest = null; }
    }
    static void Ignore(string message) { }
    public IResult Status() => Results.Ok(new
    {
        s.Name,
        s.Simulation,
        s.Transport,
        state = link == null ? "stopped" : link.PC.Healthy ? "started" : "disconnected",
        sdPort = link?.Sd == null ? null : new { link.Sd.OffersSent, link.Sd.Error },
        e2eRejected = link?.PC.Rejected ?? 0,
        cycles = link?.Senders.Select(x => x.State).ToArray() ?? [],
        subscription = sub == null ? null : new { sub.Status, sub.Count, sub.Finished, sub.Active, groups = sub.GroupIds },
        latestEvent = latest
    });

    public async Task<IResult> Start(CancellationToken ct)
    {
        if (link != null) return Status();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(s.TimeoutMs);
        link = await Connection.OpenAsync(s, Ignore, limit.Token);
        link.PC.Received += Received;
        return Status();
    }

    void Received(Packet p)
    {
        if (p.Type != Kind.Notification) return;
        var key = (p.Service, p.Method, p.Version);
        known.TryGetValue(key, out var op);
        var decoded = PayloadCodec.Decode(op?.RequestFields, p.Payload);
        lock (events)
        {
            events.TryGetValue(key, out var previous);
            latest = new(p.Service.ToString("X4"), p.Method.ToString("X4"), Convert.ToHexString(p.Payload), DateTimeOffset.UtcNow,
                p.Version, op?.Name, (previous?.Count ?? 0) + 1, decoded.Values, decoded.Error);
            if (op != null) events[key] = latest;
        }
    }

    public async Task<IResult> Stop()
    {
        await Unsubscribe();
        if (link != null)
        {
            link.PC.Received -= Received;
            await link.DisposeAsync();
            link = null;
        }
        ClearEvents();
        return Status();
    }

    public async Task<IResult> Subscribe(string? group)
    {
        if (link?.PC.Healthy != true) return Results.Conflict(new { error = "not_started" });
        if (s.Discovery == null) return Results.Conflict(new { error = "discovery_not_configured" });
        ushort? only = null;
        var available = s.Discovery.Groups(s);
        if (group != null)
        {
            if (!ushort.TryParse(group, System.Globalization.NumberStyles.HexNumber, null, out var number)
                || !available.ContainsKey(number)) return Results.NotFound(new { error = "unknown_group" });
            only = number;
        }
        if (sub?.Finished == true) await Unsubscribe();
        string[] requested = only.HasValue ? [only.Value.ToString("X4")] : available.Keys.Select(k => k.ToString("X4")).ToArray();
        if (sub != null && !selected.SequenceEqual(requested)) return Results.Conflict(new { error = "unsubscribe_first" });
        if (sub == null)
        {
            ClearEvents();
            selected = requested;
            sub = new Subscription(s, link, Ignore, only);
        }
        return Results.Accepted(value: new { status = sub.Status });
    }

    public async Task<IResult> Unsubscribe()
    {
        if (sub != null) await sub.DisposeAsync();
        sub = null;
        ClearEvents();
        return Status();
    }

    public IResult UpdateCycle(Invocation input)
    {
        if (link?.PC.Healthy != true) return Results.Conflict(new { error = "not_started" });
        var sender = link.Senders.SingleOrDefault(x => x.State.Operation == input.Operation);
        if (sender == null) return Results.NotFound(new { error = "unknown_cycle" });
        var op = s.Outbound.Single(x => x.Name == input.Operation);
        try
        {
            var data = input.Payload(op, true);
            if (data.Length != sender.PayloadLength) return Results.BadRequest(new { error = "length_mismatch", required = sender.PayloadLength });
            var revision = sender.Update(data);
            return Results.Ok(new { op.Name, revision, templateHex = Convert.ToHexString(data) });
        }
        catch (FormatException e) { return Results.BadRequest(new { error = "invalid_payload", detail = e.Message }); }
        catch (InvalidOperationException) { return Results.Conflict(new { error = "cycle_stopped" }); }
    }

    public async Task<IResult> Invoke(Invocation input, CancellationToken ct)
    {
        if (link?.PC.Healthy != true) return Results.Conflict(new { error = "not_started" });
        var op = s.Outbound.SingleOrDefault(o => o.Name == input.Operation);
        if (op == null) return Results.NotFound(new { error = "unknown_operation" });
        byte[] bytes;
        try { bytes = input.Payload(op); }
        catch (FormatException e) { return Results.BadRequest(new { error = e.Message == "invalid_hex" ? "invalid_hex" : "invalid_payload", detail = e.Message }); }
        if (bytes.Length > s.Limit(op, op.Type))
            return Results.BadRequest(new { error = "payload_too_large" });
        var watch = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(s.TimeoutMs);
        if (op.Type != Kind.Request)
        {
            await link.PC.SendOneWayAsync(op.Service, op.Type, bytes, limit.Token);
            return Results.Ok(new { operation = op.Name, type = op.Type.ToString(), sent = true, responseExpected = false, requestHex = Convert.ToHexString(bytes) });
        }
        var reply = await link.PC.CallAsync(op.Service, bytes, TimeSpan.FromMilliseconds(s.TimeoutMs), limit.Token);
        var decoded = PayloadCodec.Decode(reply.Type == Kind.Response && reply.Code == 0 ? op.ResponseFields : null, reply.Payload);
        return Results.Ok(new
        {
            requestHex = Convert.ToHexString(bytes),
            values = decoded.Values,
            decodeError = decoded.Error,
            operation = op.Name,
            type = reply.Type.ToString(),
            op.ServiceId,
            op.MethodId,
            clientId = reply.Client,
            sessionId = reply.Session,
            returnCode = reply.Code,
            payloadHex = Convert.ToHexString(reply.Payload),
            elapsedMs = watch.Elapsed.TotalMilliseconds
        });
    }
}





