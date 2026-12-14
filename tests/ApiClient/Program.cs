using System.Net.Http.Json;
using System.Text.Json;

var port = args.Length == 0 ? 5187 : int.Parse(args[0]);
using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
{
    BaseAddress = new Uri($"http://127.0.0.1:{port}/api/v1/stations"),
    Timeout = TimeSpan.FromSeconds(8)
};

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

async Task<JsonElement> Send(string path, bool post = false, object? data = null, int expected = 200)
{
    using var req = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, http.BaseAddress + path);
    if (data != null) req.Content = JsonContent.Create(data);
    using var res = await http.SendAsync(req);
    var json = await res.Content.ReadAsStringAsync();
    Console.WriteLine($"{(int)res.StatusCode} {req.Method} {path} {json}");
    Check((int)res.StatusCode == expected, path);
    return JsonSerializer.Deserialize<JsonElement>(json);
}

var ids = new[] { "/ST-01", "/ST-02", "/ST-03" };
var list = await Send("");
Check(list.GetArrayLength() == 3 && list.EnumerateArray().All(s => s.GetProperty("simulation").GetBoolean()),
    "同梱の模擬設定専用です。");
foreach (var id in ids)
    Check((await Send(id)).GetProperty("state").GetString() == "stopped", "通信中の台は操作できません。");

var started = new List<string>();
try
{
    var read = new { operation = "ReadTemperature", payloadHex = "" };
    await Send("/ST-01/invoke", true, read, 409);
    foreach (var id in ids)
    {
        await Send(id + "/start", true);
        started.Add(id);
    }
    await Send("/ST-01/start", true);
    foreach (var id in ids)
    {
        var reply = await Send(id + "/invoke", true, read);
        Check(reply.GetProperty("payloadHex").GetString() == "00FD" &&
            reply.GetProperty("returnCode").GetInt32() == 0, "応答形式");
    }
    await Send("/ST-01/invoke", true, new { operation = "SampleCommand", payloadHex = "01 AB" });
    await Send("/ST-01/invoke", true, new { operation = "BadName" }, 404);
    await Send("/ST-01/invoke", true, new { operation = "SampleCommand", payloadHex = "0" }, 400);
    var composite = await Send("/ST-01/invoke", true, new
    {
        operation = "ExchangeSamples",
        values = new { label = "PC", readings = new[] { new { id = 1, value = 25.3m }, new { id = 2, value = -1.2m } }, tail = "AABB" }
    });
    Check(composite.GetProperty("values").GetProperty("label").GetString() == "ECU", "構造体 P04");
    var typed = await Send("/ST-01/invoke", true, new { operation = "SetTarget", values = new { target = 25.3m, enabled = true } });
    Check(typed.GetProperty("requestHex").GetString() == "FD0001", "型付き送信");
    await Send("/ST-01/invoke", true, new { operation = "SetTarget", values = new { target = 1.23, enabled = true } }, 400);
    await Send("/ST-01/invoke", true, new { operation = "SetTarget", payloadHex = "01", values = new { target = 1.0, enabled = true } }, 400);
    await Send("/ST-01/cycles/update", true, new { operation = "SampleCommand", payloadHex = "A0" }, 400);
    await Send("/ST-01/cycles/update", true, new { operation = "SampleCommand", values = new { flags = 176, level = 42 } });
    await Send("/ST-03/subscribe?group=BBBB", true, null, 404);
    await Send("/ST-03/subscribe", true, null, 202);
    await Task.Delay(1700);
    var cycles = (await Send("/ST-01")).GetProperty("cycles");
    Check(cycles.GetArrayLength() == 1, "周期の二重起動");
    var cycle = cycles[0];
    var n = cycle.GetProperty("sent").GetInt64();
    Check(n >= 2 && cycle.GetProperty("lastPayloadHex").GetString() == $"B{(n - 1) % 16:X}2A", "カウンタ");
    var status = await Send("/ST-03");
    var events = await Send("/ST-03/events");
    Check(events.GetArrayLength() == 2 && events[0].GetProperty("payloadHex").GetString() == "00FE"
        && events[1].GetProperty("values").GetProperty("voltage").GetDecimal() == 12.5m
        && status.GetProperty("subscription").GetProperty("count").GetInt32() > 0, "通知");
    await Send("/ST-03/subscribe?group=0002", true, null, 409);
    await Send("/ST-03/unsubscribe", true);
    Check((await Send("/ST-03/events")).GetArrayLength() == 0, "購読解除時のクリア");
}
finally
{
    foreach (var id in started) await Send(id + "/stop", true);
}
Check((await Send("/ST-01")).GetProperty("cycles").GetArrayLength() == 0, "停止後の周期");
Console.WriteLine("HTTP smoke OK");
