using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

[CollectionDefinition("DedicatedSD", DisableParallelization=true)]
public class DedicatedSD {}

[Collection("DedicatedSD")]
public class ListenOnlyTests
{
    [Fact]
    public async Task SubscribeWithoutMethods()
    {
        var config=Path.Combine(AppContext.BaseDirectory,"ListenOnly.xlsx");
        await using var app=ServerHost.Build(["--allowSimulation","true","--port","0","--stations",config],"");
        await app.StartAsync();
        try
        {
            using var client=new HttpClient(new HttpClientHandler{UseProxy=false})
                {BaseAddress=new Uri(app.Urls.Single()+"/api/v1/stations/")};
            var stations=await client.GetFromJsonAsync<JsonElement>("");
            Assert.Equal(0,stations[0].GetProperty("operations").GetArrayLength());
            foreach(var action in new[]{"start","subscribe"})
            {
                using var reply=await client.PostAsync("BENCH-A/"+action,null);
                reply.EnsureSuccessStatusCode();
            }
            using var timeout=new CancellationTokenSource(5000);
            JsonElement events;
            do
            {
                await Task.Delay(50,timeout.Token);
                events=await client.GetFromJsonAsync<JsonElement>("BENCH-A/events",timeout.Token);
            } while(events.GetArrayLength()<2);
            Assert.Equal(25.4m,events[0].GetProperty("values").GetProperty("temperature").GetDecimal());
            Assert.Equal(12.5m,events[1].GetProperty("values").GetProperty("voltage").GetDecimal());
            using var stopped=await client.PostAsync("BENCH-A/stop",null);
            stopped.EnsureSuccessStatusCode();
        }
        finally { await app.StopAsync(); }
    }
}
