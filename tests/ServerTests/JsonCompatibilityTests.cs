using System.Net;
using System.Text;
using Xunit;

public class JsonCompatibilityTests
{
    [Fact]
    public async Task RejectInvalidRequestBeforeDispatch()
    {
        await using var app = ServerHost.Build(["--allowSimulation", "true", "--port", "0"], "local-test");
        await app.StartAsync();
        try
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false })
                { BaseAddress = new Uri(app.Urls.Single()) };
            http.DefaultRequestHeaders.Add("X-Api-Key", "local-test");
            foreach (string body in new[]
            {
                "{}",
                """{"operation":null}""",
                """{"operation":"one","Operation":"two"}""",
                """{"operation":"one","values":{"a":1,"a":2}}""",
                """{"operation":"one","typo":1}"""
            })
            {
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await http.PostAsync("/api/v1/stations/ST-01/invoke", content);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
        }
        finally { await app.StopAsync(); }
    }
}

