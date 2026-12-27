using System.Net;
using Jellyfin.Plugin.SSO_Auth.Api;
using Jellyfin.Plugin.SSO_Auth.Config;
using Jellyfin.Plugin.SSO_Auth.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace SSO_Auth.Tests;

public class SignInLimitTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static LoginTransaction Flow() => new("OID", "test", "https://jf/callback", LoginTransactions.Hash("browser"), null, "settings", new OidConfig());

    [Fact]
    public void OneAddressReachingItsLimitDoesNotBlockAnother()
    {
        var clock = new Clock();
        using var store = new LoginTransactions(clock);
        for (var i = 0; i < 3; i++) store.AddFlow("flow:a" + i, Flow(), TimeSpan.FromMinutes(10), "203.0.113.5", 3);
        Assert.Equal(429, Assert.Throws<SsoException>(() => store.AddFlow("flow:a3", Flow(), TimeSpan.FromMinutes(10), "203.0.113.5", 3)).Status);
        store.AddFlow("flow:b0", Flow(), TimeSpan.FromMinutes(10), "203.0.113.6", 3);

        // Finishing a sign-in frees its place, and so does expiry.
        store.Take<LoginTransaction>("flow:a0", _ => true);
        store.AddFlow("flow:a3", Flow(), TimeSpan.FromMinutes(10), "203.0.113.5", 3);
        clock.Now += TimeSpan.FromMinutes(11);
        Assert.Equal(0, store.OpenFlows("203.0.113.5"));
        store.AddFlow("flow:a4", Flow(), TimeSpan.FromMinutes(10), "203.0.113.5", 3);
        Assert.Equal(1, store.OpenFlows("203.0.113.5"));
    }

    [Fact]
    public void LimitIsOffUnlessConfigured()
    {
        using var store = new LoginTransactions(TimeProvider.System);
        for (var i = 0; i < 50; i++) store.AddFlow("flow:" + i, Flow(), TimeSpan.FromMinutes(10), "203.0.113.5", 0);
        Assert.Equal(50, store.OpenFlows("203.0.113.5"));
    }

    [Fact]
    public void StartsCannotCrowdOutCallbacksCompletionsOrReplayChecks()
    {
        using var store = new LoginTransactions(TimeProvider.System);
        for (var i = 0; i < LoginTransactions.FlowCapacity; i++) store.AddFlow("flow:" + i, Flow(), TimeSpan.FromMinutes(10), null, 0);
        Assert.Equal(429, Assert.Throws<SsoException>(() => store.AddFlow("flow:more", Flow(), TimeSpan.FromMinutes(10), "198.51.100.1", 0)).Status);

        // An existing sign-in can still finish, and a SAML assertion is still checked for replay.
        store.Take<LoginTransaction>("flow:0", _ => true);
        store.Add("complete:proof", Flow(), TimeSpan.FromMinutes(2));
        Assert.True(store.RememberReplay("assertion", DateTimeOffset.UtcNow.AddMinutes(5)));
        Assert.False(store.RememberReplay("assertion", DateTimeOffset.UtcNow.AddMinutes(5)));
    }

    [Fact]
    public void AFullStoreIsReportedAsBusyNotAsReplay()
    {
        using var store = new LoginTransactions(TimeProvider.System);
        for (var i = 0; i < LoginTransactions.FlowCapacity; i++) store.AddFlow("flow:" + i, Flow(), TimeSpan.FromMinutes(10), null, 0);
        for (var i = LoginTransactions.FlowCapacity; i < LoginTransactions.Capacity; i++) store.Add("complete:" + i, Flow(), TimeSpan.FromMinutes(2));
        var busy = Assert.Throws<SsoException>(() => store.RememberReplay("fresh-assertion", DateTimeOffset.UtcNow.AddMinutes(5)));
        Assert.Equal(503, busy.Status);
        Assert.DoesNotContain("already", busy.Message);
        Assert.Equal(503, Assert.Throws<SsoException>(() => store.Add("complete:more", Flow(), TimeSpan.FromMinutes(2))).Status);
    }

    [Theory]
    [InlineData("203.0.113.5", "203.0.113.5")]
    [InlineData("::ffff:203.0.113.5", "203.0.113.5")]
    [InlineData("2001:db8:1:2:aaaa::1", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:bbbb::9", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:3::1", "2001:db8:1:3::/64")]
    public void IPv6AddressesAreGroupedByTheirSlash64(string address, string key)
    {
        Assert.Equal(key, LoginTransactions.ClientKey(IPAddress.Parse(address)));
    }

    [Fact]
    public void ClientWithoutAnAddressIsNotCounted()
    {
        Assert.Null(LoginTransactions.ClientKey(null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public void SavingAnOutOfRangeLimitIsRejected(int value)
    {
        var previous = ConfigurationMigration.Normalize(new PluginConfiguration());
        var updated = ConfigurationMigration.Clone(previous);
        updated.LimitSignInsPerAddress = true;
        updated.MaxSignInsPerAddress = value;
        Assert.Throws<SsoException>(() => ProviderValidation.ValidateChanges(updated, previous));
        updated.MaxSignInsPerAddress = 5;
        ProviderValidation.ValidateChanges(updated, previous);
    }

    private sealed class Host : IDisposable
    {
        public readonly OidcTests.Provider Idp = new();
        public readonly LoginTransactions Transactions = new(TimeProvider.System);
        public readonly OidcAdapter Oidc;
        public readonly Mock<ILogger<SSOController>> Logger = new();
        public PluginConfiguration Config = ConfigurationMigration.Normalize(new PluginConfiguration());
        private readonly IPAddress[] _knownProxies;

        public Host(bool limit, int max = 2, params IPAddress[] knownProxies)
        {
            _knownProxies = knownProxies;
            Oidc = new OidcAdapter(Idp);
            Config.LimitSignInsPerAddress = limit;
            Config.MaxSignInsPerAddress = max;
            Config.OidConfigs["test"] = new OidConfig { Enabled = true, OidEndpoint = Idp.Issuer, OidClientId = "jellyfin", OidSecret = "synthetic", DisablePushedAuthorization = true };
            ConfigurationMigration.NormalizeProvider(Config.OidConfigs["test"]);
        }

        // Builds the request as Jellyfin would after its forwarded-headers middleware,
        // configured the way Jellyfin configures it from Known proxies.
        public async Task<(SSOController Controller, DefaultHttpContext Context)> Request(string remote, string? forwardedFor = null)
        {
            var context = new DefaultHttpContext();
            context.Request.Scheme = "https";
            context.Request.Host = new("jellyfin.example");
            context.Request.PathBase = "/base";
            context.Request.Path = "/sso/OID/start/test";
            context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
            if (forwardedFor is not null) context.Request.Headers["X-Forwarded-For"] = forwardedFor;
            var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.None };
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            if (_knownProxies.Length > 0)
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
                foreach (var proxy in _knownProxies) options.KnownProxies.Add(proxy);
                options.ForwardLimit = null;
            }
            await new ForwardedHeadersMiddleware(_ => Task.CompletedTask, NullLoggerFactory.Instance, Options.Create(options)).Invoke(context);
            var controller = new SSOController(new(() => Config, c => Config = c), Transactions, Oidc, null!, null!, null!, Logger.Object)
            { ControllerContext = new() { HttpContext = context } };
            return (controller, context);
        }

        public async Task<ActionResult> Start(string remote, string? forwardedFor = null)
        {
            var (controller, _) = await Request(remote, forwardedFor);
            return await controller.Start("OID", "test");
        }

        public async Task<ActionResult> SignIn(string remote, string? forwardedFor = null)
        {
            var (controller, context) = await Request(remote, forwardedFor);
            var start = Assert.IsType<RedirectResult>(await controller.Start("OID", "test"));
            var query = QueryHelpers.ParseQuery(new Uri(start.Url).Query);
            Idp.Nonce = query["nonce"].ToString();
            Idp.Challenge = query["code_challenge"].ToString();
            context.Request.Headers.Cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0];
            context.Request.Path = "/sso/OID/redirect/test";
            context.Request.QueryString = new("?code=synthetic&state=" + query["state"]);
            return await controller.OidPost("test", query["state"].ToString());
        }

        public bool Warned => Logger.Invocations.Any(i => i.Method.Name == "Log" && i.Arguments[0] is LogLevel.Warning && i.Arguments[2]!.ToString()!.Contains("Known proxies"));

        public void Dispose()
        {
            Idp.Dispose();
            Transactions.Dispose();
        }
    }

    [Fact]
    public async Task ControllerAppliesTheOptInLimitPerAddress()
    {
        using var host = new Host(limit: true, max: 2);
        Assert.IsType<RedirectResult>(await host.Start("203.0.113.5"));
        Assert.IsType<RedirectResult>(await host.Start("203.0.113.5"));
        var refused = Assert.IsType<ObjectResult>(await host.Start("203.0.113.5"));
        Assert.Equal(429, refused.StatusCode);
        Assert.IsType<RedirectResult>(await host.Start("203.0.113.6"));
    }

    [Fact]
    public async Task ControllerDoesNotLimitWhenTheSettingIsOff()
    {
        using var host = new Host(limit: false, max: 2);
        for (var i = 0; i < 5; i++) Assert.IsType<RedirectResult>(await host.Start("203.0.113.5"));
    }

    [Fact]
    public async Task UsersSharingOneAddressCanAllSignInOneAfterAnother()
    {
        using var host = new Host(limit: true, max: 2);
        for (var i = 0; i < 6; i++) Assert.IsType<ContentResult>(await host.SignIn("203.0.113.5"));
        Assert.Equal(0, host.Transactions.OpenFlows("203.0.113.5"));
    }

    [Fact]
    public async Task BehindAKnownProxyEachVisitorIsCountedSeparately()
    {
        using var host = new Host(limit: true, max: 1, IPAddress.Parse("10.0.0.2"));
        Assert.IsType<RedirectResult>(await host.Start("10.0.0.2", "203.0.113.5"));
        Assert.Equal(429, Assert.IsType<ObjectResult>(await host.Start("10.0.0.2", "203.0.113.5")).StatusCode);
        Assert.IsType<RedirectResult>(await host.Start("10.0.0.2", "203.0.113.6"));
        Assert.Equal(1, host.Transactions.OpenFlows("203.0.113.5"));
        Assert.Equal(0, host.Transactions.OpenFlows("10.0.0.2"));
        // The controller's warning relies on Jellyfin removing a header it applied.
        var (_, context) = await host.Request("10.0.0.2", "203.0.113.7");
        Assert.False(context.Request.Headers.ContainsKey("X-Forwarded-For"));
        Assert.Equal(IPAddress.Parse("203.0.113.7"), context.Connection.RemoteIpAddress);
        Assert.False(host.Warned);
    }

    [Fact]
    public async Task WithoutKnownProxiesVisitorsShareTheProxyAddressAndAWarningIsLogged()
    {
        using var host = new Host(limit: true, max: 1);
        Assert.IsType<RedirectResult>(await host.Start("10.0.0.2", "203.0.113.5"));
        Assert.Equal(429, Assert.IsType<ObjectResult>(await host.Start("10.0.0.2", "203.0.113.6")).StatusCode);
        Assert.Equal(1, host.Transactions.OpenFlows("10.0.0.2"));
        var (_, context) = await host.Request("10.0.0.2", "203.0.113.7");
        Assert.True(context.Request.Headers.ContainsKey("X-Forwarded-For"));
        // The warning is logged once per server run; another test may already have logged it.
        Assert.True(host.Warned || ControllerWarningAlreadyLogged());
    }

    private static bool ControllerWarningAlreadyLogged() =>
        typeof(SSOController).GetField("_forwardedWarning", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null) is 1;

    [Fact]
    public async Task StartsReuseRecentDiscoveryButCallbacksLoadItFresh()
    {
        using var host = new Host(limit: false);
        for (var i = 0; i < 3; i++) Assert.IsType<RedirectResult>(await host.Start("203.0.113.5"));
        Assert.Equal(1, host.Idp.DiscoveryRequests);
        // The sign-in's own start uses the cached copy; its callback loads discovery again.
        Assert.IsType<ContentResult>(await host.SignIn("203.0.113.5"));
        Assert.True(host.Idp.DiscoveryRequests > 1);
    }

    [Fact]
    public async Task DiscoveryIsFetchedAgainAfterItExpiresOrSettingsChange()
    {
        using var idp = new OidcTests.Provider();
        var clock = new Clock();
        var adapter = new OidcAdapter(idp, clock);
        var config = new OidConfig { OidEndpoint = idp.Issuer, OidClientId = "jellyfin", DisablePushedAuthorization = true };
        const string callback = "https://jellyfin.example/base/sso/OID/redirect/test";
        Assert.False((await adapter.PrepareLogin(config, callback, "n1")).IsError);
        Assert.False((await adapter.PrepareLogin(config, callback, "n2")).IsError);
        Assert.Equal(1, idp.DiscoveryRequests);
        clock.Now += OidcAdapter.DiscoveryLifetime + TimeSpan.FromSeconds(1);
        Assert.False((await adapter.PrepareLogin(config, callback, "n3")).IsError);
        Assert.Equal(2, idp.DiscoveryRequests);
        config.DoNotValidateIssuerName = true;
        Assert.False((await adapter.PrepareLogin(config, callback, "n4")).IsError);
        Assert.Equal(3, idp.DiscoveryRequests);
    }
}
