using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

public class ServerTests
{
    [Fact]
    public void GatewayDoesNotAnswerFromSimulationProfile()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ServerHost.Build(["--allowSimulation", "false"], "test"));
        Assert.Contains("Simulation=false", error.Message);
    }

    [Fact]
    public async Task HttpsLoopbackWithIsolatedTrust()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Loopback", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var original = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(5));
        var key = Guid.NewGuid().ToString();
        using var cert = new X509Certificate2(original.Export(X509ContentType.Pfx, key), key);
        await using var app = ServerHost.Build(["--allowSimulation", "true", "--port", "0", "--tls", "true"], key, cert);
        await app.StartAsync();
        try
        {
            var handler = new SocketsHttpHandler { UseProxy = false };
            handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                CustomTrustStore = { cert },
                RevocationMode = X509RevocationMode.NoCheck
            };
            using var http = new HttpClient(handler) { BaseAddress = new Uri(app.Urls.Single()) };
            const string path = "/api/v1/stations";
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(path)).StatusCode);
            http.DefaultRequestHeaders.Add("X-Api-Key", key);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(path)).StatusCode);
            http.DefaultRequestHeaders.Add("Origin", "https://example.invalid");
            Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(path)).StatusCode);
        }
        finally { await app.StopAsync(); }
    }
}



