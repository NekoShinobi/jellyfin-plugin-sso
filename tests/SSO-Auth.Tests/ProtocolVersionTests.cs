using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Jellyfin.Plugin.SSO_Auth;
using Jellyfin.Plugin.SSO_Auth.Config;
using Jellyfin.Plugin.SSO_Auth.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SSO_Auth.Tests;

public class ProtocolVersionTests
{
    private sealed class Recorder : HttpMessageHandler
    {
        public HttpRequestMessage? Request;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    // Kestrel over TLS on loopback, answering with the negotiated protocol and a
    // minimal discovery document whose issuer is the listener's own authority.
    private sealed class Server : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private Server(WebApplication app, X509Certificate2 certificate)
        {
            _app = app;
            Certificate = certificate;
        }

        public X509Certificate2 Certificate { get; }

        public string Authority => _app.Urls.Single().Replace("127.0.0.1", "localhost", StringComparison.Ordinal);

        public static async Task<Server> Start(HttpProtocols protocols)
        {
            var certificate = CreateCertificate();
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen =>
            {
                listen.Protocols = protocols;
                listen.UseHttps(certificate);
            }));
            var app = builder.Build();
            var server = new Server(app, certificate);
            app.MapGet("/protocol", (HttpContext context) => context.Request.Protocol);
            app.MapGet("/.well-known/openid-configuration", () => Results.Json(new
            {
                issuer = server.Authority,
                authorization_endpoint = server.Authority + "/authorize",
                token_endpoint = server.Authority + "/token",
                jwks_uri = server.Authority + "/jwks",
            }));
            app.MapGet("/jwks", () => Results.Text(JsonSerializer.Serialize(new { keys = Array.Empty<object>() }), "application/json"));
            await app.StartAsync();
            return server;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            Certificate.Dispose();
        }

        private static X509Certificate2 CreateCertificate()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("localhost");
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
            using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
            return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
        }
    }

    // The plugin's own registration, with only the primary handler replaced so the
    // synthetic certificate is trusted.
    private static ServiceProvider Services(X509Certificate2 trusted, bool registerPlugin = true)
    {
        var services = new ServiceCollection();
        if (registerPlugin)
        {
            new PluginServiceRegistrator().RegisterServices(services, null!);
        }

        services.AddHttpClient("sso-protocol").ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null && certificate.GetCertHashString() == trusted.GetCertHashString(),
            },
        });
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("https://idp.example/token", "1.1", HttpVersionPolicy.RequestVersionOrLower, "2.0")]
    [InlineData("HTTPS://idp.example/token", "1.1", HttpVersionPolicy.RequestVersionOrLower, "2.0")]
    [InlineData("http://idp.example/token", "1.1", HttpVersionPolicy.RequestVersionOrLower, "1.1")]
    [InlineData("https://idp.example/token", "1.1", HttpVersionPolicy.RequestVersionExact, "1.1")]
    [InlineData("https://idp.example/token", "1.0", HttpVersionPolicy.RequestVersionOrLower, "1.0")]
    [InlineData("https://idp.example/token", "3.0", HttpVersionPolicy.RequestVersionOrLower, "3.0")]
    public async Task HttpsRequestsOfferHttp2WithoutOverridingExplicitChoices(string uri, string version, HttpVersionPolicy policy, string expected)
    {
        var recorder = new Recorder();
        using var client = new HttpClient(new ProtocolVersionHandler { InnerHandler = recorder });
        using var request = new HttpRequestMessage(HttpMethod.Get, uri) { Version = Version.Parse(version), VersionPolicy = policy };
        using var _ = await client.SendAsync(request);
        Assert.Equal(Version.Parse(expected), recorder.Request!.Version);
        Assert.Equal(policy, recorder.Request.VersionPolicy);
    }

    [Fact]
    public async Task Http2OnlyProviderIsUnreachableWithoutNegotiation()
    {
        await using var server = await Server.Start(HttpProtocols.Http2);
        using var services = Services(server.Certificate, registerPlugin: false);
        using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient("sso-protocol");
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(new HttpRequestMessage(HttpMethod.Get, server.Authority + "/protocol")));
    }

    [Theory]
    [InlineData(HttpProtocols.Http2, "HTTP/2")]
    [InlineData(HttpProtocols.Http1AndHttp2, "HTTP/2")]
    [InlineData(HttpProtocols.Http1, "HTTP/1.1")]
    public async Task ProtocolClientNegotiatesHttp2AndFallsBack(HttpProtocols protocols, string expected)
    {
        await using var server = await Server.Start(protocols);
        using var services = Services(server.Certificate);
        using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient("sso-protocol");
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Authority + "/protocol");
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        Assert.Equal(expected, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OidcDiscoveryWorksAgainstHttp2OnlyProvider()
    {
        await using var server = await Server.Start(HttpProtocols.Http2);
        using var services = Services(server.Certificate);
        var adapter = new OidcAdapter(services.GetRequiredService<IHttpClientFactory>());
        var config = new OidConfig { OidEndpoint = server.Authority, OidClientId = "jellyfin", DisablePushedAuthorization = true };
        var state = await adapter.Client(config, "https://jellyfin.example/sso/OID/redirect/test").PrepareLoginAsync();
        Assert.False(state.IsError, state.Error);
        Assert.StartsWith(server.Authority + "/authorize?", state.StartUrl, StringComparison.Ordinal);
    }
}
