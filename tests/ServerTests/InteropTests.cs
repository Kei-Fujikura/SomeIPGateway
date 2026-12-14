using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public class InteropTests
{
    sealed class NativeFact : FactAttribute
    {
        public NativeFact()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VSOMEIP_FIXTURE")))
                Skip = "Set VSOMEIP_FIXTURE to the local native fixture directory";
        }
    }
    [NativeFact]
    public async Task VsomeipEcho()
    {
        var dir = Environment.GetEnvironmentVariable("VSOMEIP_FIXTURE")!;
        var info = new ProcessStartInfo(Path.Combine(dir, "InteropFixture.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.Environment["VSOMEIP_CONFIGURATION"] = Path.Combine(dir, "fixture.json");
        using var child = Process.Start(info)!;
        var output = child.StandardOutput.ReadToEndAsync();
        var errors = child.StandardError.ReadToEndAsync();
        var key = Guid.NewGuid().ToString();
        await using var app = ServerHost.Build(["--stations", Path.Combine(dir, "stations.json"), "--port", "0"], key);
        try
        {
            await app.StartAsync();
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(app.Urls.Single()) };
            http.DefaultRequestHeaders.Add("X-Api-Key", key);
            const string path = "/api/v1/stations/VS-01/";
            await Task.Delay(2000);
            Assert.False(child.HasExited);
            (await http.PostAsync(path + "start", null)).EnsureSuccessStatusCode();
            const string bytes = "11223344CAFE";
            var reply = await http.PostAsJsonAsync(path + "invoke", new { operation = "Echo", payloadHex = bytes });
            var raw = await reply.Content.ReadAsStringAsync();
            Assert.True(reply.IsSuccessStatusCode, raw);
            Assert.Equal(bytes, JsonSerializer.Deserialize<JsonElement>(raw).GetProperty("payloadHex").GetString());
            (await http.PostAsync(path + "stop", null)).EnsureSuccessStatusCode();
        }
        finally
        {
            await app.StopAsync();
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync();
            await File.WriteAllTextAsync(Path.Combine(dir, "last-run.log"), await output + await errors);
        }
    }
}
