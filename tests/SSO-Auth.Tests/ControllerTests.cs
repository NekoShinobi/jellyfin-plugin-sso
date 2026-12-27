using Jellyfin.Plugin.SSO_Auth.Api;
using Jellyfin.Plugin.SSO_Auth.Config;
using Jellyfin.Plugin.SSO_Auth.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace SSO_Auth.Tests;

public class ControllerTests
{
    [Fact]
    public async Task UnexpectedSignInFailureLogsOnlyTypesAndKeepsGenericResponse()
    {
        var error = new HttpRequestException("synthetic-token synthetic-secret", new IOException("synthetic-provider-response"));
        var providers = new ProviderStore(() => throw error, _ => { });
        var logger = new Mock<ILogger<SSOController>>();
        var controller = new SSOController(providers, null!, null!, null!, null!, null!, logger.Object)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { TraceIdentifier = "sign-in-trace" } },
        };

        var response = Assert.IsType<BadRequestObjectResult>(await controller.Start("OID", "test"));

        Assert.Equal(400, response.StatusCode);
        Assert.Equal("""{"Error":"Sign-in could not be completed. Check provider settings or start again."}""",
            System.Text.Json.JsonSerializer.Serialize(response.Value));
        LogAssertions.Failure(Assert.Single(logger.Invocations), "sign-in-trace", nameof(HttpRequestException), nameof(IOException));
    }

    [Theory]
    [InlineData("provider")]
    [InlineData("protocol")]
    [InlineData("browser")]
    [InlineData("purpose")]
    public async Task CompletionCannotCrossTransactionBoundaries(string mismatch)
    {
        using var transactions = new LoginTransactions(TimeProvider.System);
        var config = new PluginConfiguration(); config.OidConfigs["test"] = new OidConfig { Enabled = true };
        var providers = new ProviderStore(() => config, c => config = c);
        var tx = new LoginTransaction("OID", "test", "https://jf/sso/OID/redirect/test", LoginTransactions.Hash("browser"), mismatch == "purpose" ? Guid.NewGuid() : null, ConfigurationMigration.Fingerprint(config.OidConfigs["test"]), config.OidConfigs["test"]);
        transactions.Add("complete:proof", new LoginCompletion(tx, new("issuer", "sub", "name", [])), TimeSpan.FromMinutes(2));
        var context = new DefaultHttpContext(); context.Request.Headers.Cookie = "sso-" + LoginTransactions.Hash("proof") + "=" + (mismatch == "browser" ? "other" : "browser");
        var controller = new SSOController(providers, transactions, null!, null!, null!, null!, NullLogger<SSOController>.Instance) { ControllerContext = new ControllerContext { HttpContext = context } };
        var response = Assert.IsType<ObjectResult>(await controller.Authenticate(mismatch == "protocol" ? "SAML" : "OID", mismatch == "provider" ? "other" : "test", new AuthResponse { Data = "proof" }));
        Assert.Equal(403, response.StatusCode);
        Assert.Equal(1, transactions.Count);
    }

    [Theory]
    [InlineData("alias")]
    [InlineData("scheme")]
    [InlineData("host")]
    [InlineData("port")]
    [InlineData("base")]
    [InlineData("encoding")]
    public async Task CallbackMustMatchTheOriginalAliasAndPublicUrl(string mismatch)
    {
        using var transactions = new LoginTransactions(TimeProvider.System);
        var config = ConfigurationMigration.Normalize(new PluginConfiguration()); config.OidConfigs["test"] = new OidConfig { Enabled = true };
        ConfigurationMigration.NormalizeProvider(config.OidConfigs["test"]);
        var providers = new ProviderStore(() => config, c => config = c);
        var tx = new LoginTransaction("OID", "test", "https://jf:9443/base/sso/OID/redirect/test", LoginTransactions.Hash("browser"), null, ConfigurationMigration.Fingerprint(config.OidConfigs["test"]), config.OidConfigs["test"]);
        transactions.Add("flow:state", tx, TimeSpan.FromMinutes(2));
        var context = new DefaultHttpContext(); context.Request.Scheme = "https"; context.Request.Host = new HostString("jf", 9443); context.Request.PathBase = "/base"; context.Request.Path = "/sso/OID/redirect/test";
        switch (mismatch)
        {
            case "alias": context.Request.Path = "/sso/OID/r/test"; break;
            case "scheme": context.Request.Scheme = "http"; break;
            case "host": context.Request.Host = new HostString("other", 9443); break;
            case "port": context.Request.Host = new HostString("jf", 9444); break;
            case "base": context.Request.PathBase = "/other"; break;
            case "encoding": context.Request.Path = "/sso/OID/redirect/test%2Fother"; break;
        }
        context.Request.Headers.Cookie = "sso-" + LoginTransactions.Hash("state") + "=browser";
        var controller = new SSOController(providers, transactions, null!, null!, null!, null!, NullLogger<SSOController>.Instance) { ControllerContext = new ControllerContext { HttpContext = context } };
        var response = Assert.IsType<ObjectResult>(await controller.OidPost("test", "state"));
        Assert.Equal(400, response.StatusCode);
        Assert.Contains("callback URL", System.Text.Json.JsonSerializer.Serialize(response.Value));
    }

    [Theory]
    [InlineData("média.example", "/médiathèque", "家庭 %", "https://média.example:9443/m%C3%A9diath%C3%A8que/sso/OID/redirect/%E5%AE%B6%E5%BA%AD%20%25")]
    [InlineData("xn--mdia-bpa.example", "/media space", "home %", "https://média.example:9443/media%20space/sso/OID/redirect/home%20%25")]
    [InlineData("[2001:db8::1]", "/base", "test", "https://[2001:db8::1]:9443/base/sso/OID/redirect/test")]
    [InlineData("jf", "/base", "home+", "https://jf:9443/base/sso/OID/redirect/home%2B", false)]
    public async Task EncodedAndInternationalCallbacksPreserveTransactionBinding(string host, string pathBase, string name, string callback, bool accepted = true)
    {
        using var idp = new OidcTests.Provider { Callback = callback };
        using var transactions = new LoginTransactions(TimeProvider.System);
        var config = new PluginConfiguration();
        config.OidConfigs[name] = new() { Enabled = true, OidEndpoint = idp.Issuer, OidClientId = "jellyfin", DisablePushedAuthorization = true };
        ConfigurationMigration.Normalize(config);
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString(host, 9443);
        context.Request.PathBase = pathBase;
        context.Request.Path = "/sso/OID/start/" + name;
        var controller = new SSOController(new(() => config, c => config = c), transactions, new(idp), null!, null!, null!, NullLogger<SSOController>.Instance)
        { ControllerContext = new() { HttpContext = context } };
        var start = Assert.IsType<RedirectResult>(await controller.Start("OID", name));
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(start.Url).Query);
        Assert.Equal(callback, query["redirect_uri"].ToString());
        idp.Nonce = query["nonce"].ToString();
        idp.Challenge = query["code_challenge"].ToString();
        context.Request.Headers.Cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0];
        context.Request.Path = "/sso/OID/redirect/" + name;
        context.Request.QueryString = new("?code=synthetic&state=" + query["state"]);
        var result = await controller.OidPost(name, query["state"].ToString());
        if (!accepted)
        {
            // Known compatibility gap: EscapeDataString escapes '+' at start,
            // while PathString preserves it at callback. Keep this fail-closed.
            var error = Assert.IsType<ObjectResult>(result);
            Assert.Equal(400, error.StatusCode);
            Assert.Contains("callback URL", System.Text.Json.JsonSerializer.Serialize(error.Value));
            Assert.Equal(0, idp.TokenRequests);
            Assert.Equal(0, transactions.Count);
            return;
        }
        Assert.IsType<ContentResult>(result);
        Assert.Equal(1, idp.IssuedTokens);
        Assert.Equal(1, transactions.Count); // One-time completion, no remaining flow.
        var replay = Assert.IsType<ObjectResult>(await controller.OidPost(name, query["state"].ToString()));
        Assert.Equal(400, replay.StatusCode);
        Assert.Equal(1, idp.TokenRequests);
    }

    [Theory]
    [InlineData("names")]
    [InlineData("get")]
    [InlineData("delete")]
    public async Task UnknownProtocolsReturnStructured404WithoutChangingConfiguration(string action)
    {
        var config = new PluginConfiguration();
        config.OidConfigs["test"] = new() { Enabled = true };
        var before = System.Text.Json.JsonSerializer.Serialize(config);
        var writes = 0;
        var providers = new ProviderStore(() => config, c => { config = c; writes++; });
        var controller = ConfigurationController(providers);

        var result = await (action switch
        {
            "names" => controller.Names("invalid"),
            "get" => controller.Get("invalid"),
            _ => controller.Delete("invalid", "test"),
        });

        var response = Assert.IsType<ObjectResult>(result);
        Assert.Equal(404, response.StatusCode);
        Assert.Contains("Unknown authentication protocol.", System.Text.Json.JsonSerializer.Serialize(response.Value));
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
        Assert.Equal(0, writes);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(config));
    }

    [Theory]
    [InlineData("OID")]
    [InlineData("SAML")]
    public async Task InvalidProviderUpdatesReturnStructured400AndPreserveSavedConfiguration(string mode)
    {
        var config = new PluginConfiguration();
        config.OidConfigs["test"] = new() { Enabled = true, OidSecret = "saved-secret" };
        config.SamlConfigs["test"] = new() { Enabled = true, SamlIssuer = "saved-issuer" };
        var before = System.Text.Json.JsonSerializer.Serialize(config);
        var writes = 0;
        var providers = new ProviderStore(() => config, c => { config = c; writes++; });
        var controller = ConfigurationController(providers);
        var permissions = new SerializableDictionary<string, bool> { ["unsupported"] = true };

        var result = mode == "OID"
            ? await controller.AddOid("test", new OidConfig { PermissionDefaults = permissions })
            : await controller.AddSaml("test", new SamlConfig { PermissionDefaults = permissions });

        var response = Assert.IsType<ObjectResult>(result);
        Assert.Equal(400, response.StatusCode);
        Assert.Contains("unsupported permission", System.Text.Json.JsonSerializer.Serialize(response.Value));
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
        Assert.Equal(0, writes);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(config));
    }

    [Theory]
    [InlineData("OID")]
    [InlineData("SAML")]
    public async Task ValidConfigurationActionsKeepTheirSuccessfulResponses(string mode)
    {
        var config = new PluginConfiguration();
        var providers = new ProviderStore(() => config, c => config = c);
        var controller = ConfigurationController(providers);
        var result = mode == "OID"
            ? await controller.AddOid("test", ProviderFixtures.Oid())
            : await controller.AddSaml("test", ProviderFixtures.Saml());
        Assert.IsType<NoContentResult>(result);
        Assert.True(providers.Get(mode, "test").Enabled);
        Assert.IsType<OkObjectResult>(await controller.Get(mode));
        var names = Assert.IsType<OkObjectResult>(await controller.Names(mode));
        Assert.Equal(new[] { "test" }, Assert.IsAssignableFrom<IEnumerable<string>>(names.Value));
        Assert.IsType<NoContentResult>(await controller.Delete(mode, "test"));
        Assert.Empty(config.OidConfigs);
        Assert.Empty(config.SamlConfigs);
    }

    private static SSOController ConfigurationController(ProviderStore providers) =>
        new(providers, null!, null!, null!, null!, null!, NullLogger<SSOController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

}
