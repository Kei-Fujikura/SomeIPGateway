using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SomeIP.Core;
using Xunit;

public class CollectionTests
{
    [Fact]
    public async Task ReplayBundledRequestsTwice()
    {
        var root = AppContext.BaseDirectory;
        var config = Path.GetTempFileName();
        var json = File.ReadAllText(Path.Combine(root, "stations.json"));
        // Keep these stations independent from the concurrently running Core tests.
        foreach (var port in new[] { 31001, 31002, 31003, 32001, 32002, 32003, 30490, 30491 })
            json = json.Replace(port.ToString(), (port + 3000).ToString());
        File.WriteAllText(config, json);
        Assert.All(Station.Load(config), s => Assert.True(s.Simulation));
        using var postman = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "SomeIP.postman_collection.json")));
        var requests = postman.RootElement.GetProperty("item");
        Assert.Equal(32, requests.GetArrayLength());
        await using var app = ServerHost.Build(["--allowSimulation", "true", "--port", "0", "--stations", config], "");
        await app.StartAsync();
        try
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri(app.Urls.Single()) };
            for (int iteration = 0; iteration < 2; iteration++)
                foreach (var item in requests.EnumerateArray())
                {
                    var req = item.GetProperty("request");
                    var url = req.GetProperty("url").GetString()!;
                    Assert.StartsWith("{{baseUrl}}/api/v1/stations", url);
                    var path = url["{{baseUrl}}".Length..];
                    if (path.EndsWith("ST-03") || path.EndsWith("/events")) await Task.Delay(1350);
                    if (path.EndsWith("ST-01")) await Task.Delay(700);
                    using var request = new HttpRequestMessage(new HttpMethod(req.GetProperty("method").GetString()!), path);
                    if (req.TryGetProperty("body", out var body))
                        request.Content = new StringContent(body.GetProperty("raw").GetString()!, Encoding.UTF8, "application/json");
                    using var response = await client.SendAsync(request);
                    Assert.True(response.IsSuccessStatusCode, path + " " + await response.Content.ReadAsStringAsync());
                    var result = await response.Content.ReadFromJsonAsync<JsonElement>();
                    if (path.EndsWith("ST-03")) Assert.True(result.GetProperty("subscription").GetProperty("active").GetBoolean());
                    var number = int.Parse(item.GetProperty("name").GetString()![..2]);
                    switch (number)
                    {
                        case 29:
                            Assert.Equal("02504300080301FD000302F4FF02AABB", result.GetProperty("requestHex").GetString());
                            Assert.Equal("ECU", result.GetProperty("values").GetProperty("label").GetString());
                            Assert.Equal(25.3m, result.GetProperty("values").GetProperty("readings")[0].GetProperty("value").GetDecimal());
                            break;
                        case 30: Assert.Equal("00000000", result.GetProperty("requestHex").GetString()); break;
                        case 31: Assert.Equal(0, result.GetProperty("e2eRejected").GetInt32()); break;
                        case 3: Assert.Equal(25.3m, result.GetProperty("values").GetProperty("temperature").GetDecimal()); break;
                        case 16:
                            Assert.Equal("FD0001", result.GetProperty("requestHex").GetString());
                            Assert.True(result.GetProperty("values").GetProperty("accepted").GetBoolean()); break;
                        case 18:
                            var cycle = result.GetProperty("cycles")[0];
                            Assert.Equal(1, cycle.GetProperty("appliedRevision").GetInt64());
                            Assert.Matches("^B[0-9A-F]2A$", cycle.GetProperty("lastPayloadHex").GetString()!); break;
                        case 22: Assert.Equal(2, result.GetArrayLength()); break;
                        case 23:
                        case 26:
                            Assert.Equal(1, result.GetArrayLength());
                            Assert.Equal(12.5m, result[0].GetProperty("values").GetProperty("voltage").GetDecimal()); break;
                    }
                    if (path.EndsWith("ST-01")) Assert.True(result.GetProperty("cycles")[0].GetProperty("sent").GetInt32() > 0);
                }
        }
        finally { await app.StopAsync(); File.Delete(config); }
    }
}


