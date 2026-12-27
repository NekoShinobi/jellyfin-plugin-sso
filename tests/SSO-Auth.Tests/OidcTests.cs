using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.SSO_Auth.Config;
using Jellyfin.Plugin.SSO_Auth.Services;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;

namespace SSO_Auth.Tests;

public class OidcTests
{
    internal sealed class Provider : HttpMessageHandler, IHttpClientFactory
    {
        public readonly RSA Key = RSA.Create(2048);
        public string Issuer = "https://idp.example/realm";
        public string Nonce = "";
        public string Invalid = "";
        public object Roles = new[] { "allowed", "admin" };
        public string RoleClaim = "groups";
        public Dictionary<string, object> ExtraClaims = new();
        public string? Challenge;
        public bool ProfileRequested;
        public bool ParRequested;
        public bool MultiHost;
        public string? RequiredAuthentication;
        public string? ParAuthentication;
        public string State = "";
        public string Secret = "synthetic";
        public bool RejectPar;
        public int TokenRequests;
        public int DiscoveryRequests;
        public int IssuedTokens;
        public string Callback = "https://jellyfin.example/base/sso/OID/redirect/test";
        public readonly List<string> AuthenticationMethods = [];

        private static HttpResponseMessage Error(string error) => new(HttpStatusCode.BadRequest)
        {
            // Deliberately hostile diagnostics must not reach the controller response.
            Content = new StringContent(JsonSerializer.Serialize(new { error, error_description = "synthetic-secret synthetic-code synthetic-access" }), Encoding.UTF8, "application/json"),
        };

        private bool Authenticate(HttpRequestMessage request, Dictionary<string, Microsoft.Extensions.Primitives.StringValues> form)
        {
            var method = request.Headers.Authorization?.Scheme == "Basic" ? "client_secret_basic"
                : form.ContainsKey("client_secret") ? "client_secret_post" : "none";
            AuthenticationMethods.Add(method);
            var required = request.RequestUri!.AbsolutePath.EndsWith("par") ? ParAuthentication ?? RequiredAuthentication : RequiredAuthentication;
            if (required is null) return true;
            if (method != required) return false;
            if (method == "client_secret_basic")
            {
                Assert.False(form.ContainsKey("client_secret"));
                return request.Headers.Authorization!.Parameter == Convert.ToBase64String(Encoding.UTF8.GetBytes("jellyfin:" + Secret));
            }
            Assert.Null(request.Headers.Authorization);
            return form["client_id"] == "jellyfin" && (method == "none" || form["client_secret"] == Secret);
        }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        private static string B64(byte[] value) => WebEncoders.Base64UrlEncode(value);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            object body;
            if (request.RequestUri!.AbsolutePath.EndsWith("openid-configuration"))
            {
                Interlocked.Increment(ref DiscoveryRequests);
                body = new
                {
                    issuer = Issuer,
                    authorization_endpoint = Issuer + "/authorize",
                    token_endpoint = (MultiHost ? "https://tokens.example" : Issuer) + "/token",
                    jwks_uri = Issuer + "/jwks",
                    userinfo_endpoint = Issuer + "/userinfo",
                    pushed_authorization_request_endpoint = Issuer + "/par",
                    response_types_supported = new[] { "code" },
                    subject_types_supported = new[] { "public" },
                    id_token_signing_alg_values_supported = new[] { "RS256" },
                    token_endpoint_auth_methods_supported = RequiredAuthentication is null ? new[] { "client_secret_basic", "client_secret_post" } : new[] { RequiredAuthentication }
                };
            }
            else if (request.RequestUri.AbsolutePath.EndsWith("jwks"))
            {
                var key = Key.ExportParameters(false);
                body = new { keys = new[] { new { kty = "RSA", use = "sig", kid = "test", alg = "RS256", n = B64(key.Modulus!), e = B64(key.Exponent!) } } };
            }
            else if (request.RequestUri.AbsolutePath.EndsWith("par"))
            {
                ParRequested = true;
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
                if (!Authenticate(request, form)) return Error("invalid_client");
                if (RejectPar) return Error("invalid_request");
                Assert.Equal("S256", form["code_challenge_method"].ToString());
                State = form["state"].ToString();
                Nonce = form["nonce"].ToString();
                Challenge = form["code_challenge"].ToString();
                body = new { request_uri = "urn:ietf:params:oauth:request_uri:fixture", expires_in = 90 };
            }
            else if (request.RequestUri.AbsolutePath.EndsWith("token"))
            {
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
                TokenRequests++;
                if (!Authenticate(request, form)) return Error("invalid_client");
                var verifier = form["code_verifier"].ToString();
                if (string.IsNullOrEmpty(verifier) || Challenge != B64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))) return Error("invalid_grant");
                Assert.Equal(Callback, form["redirect_uri"].ToString());
                IssuedTokens++;
                var claims = new Dictionary<string, object>
                {
                    ["iss"] = Invalid == "issuer" ? "https://attacker.example" : Issuer,
                    ["sub"] = "stable-subject",
                    ["aud"] = Invalid == "audience" ? "other" : "jellyfin",
                    ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    ["exp"] = DateTimeOffset.UtcNow.AddMinutes(Invalid == "expiry" ? -10 : 5).ToUnixTimeSeconds(),
                    ["nonce"] = Invalid == "nonce" ? "other" : Nonce,
                    ["preferred_username"] = "display-name",
                    [RoleClaim] = Roles,
                };
                foreach (var claim in ExtraClaims) claims[claim.Key] = claim.Value;
                var jwt = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", kid = "test", typ = "JWT" })) + "." + B64(JsonSerializer.SerializeToUtf8Bytes(claims));
                var signature = Key.SignData(Encoding.ASCII.GetBytes(jwt), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                if (Invalid == "signature") signature[0] ^= 1;
                body = new { id_token = jwt + "." + B64(signature), access_token = "synthetic-access", token_type = "Bearer", expires_in = 300 };
            }
            else if (request.RequestUri.AbsolutePath.EndsWith("userinfo"))
            {
                ProfileRequested = true;
                body = new { sub = Invalid == "userinfo-subject" ? "attacker" : "stable-subject", preferred_username = "profile-name" };
            }
            else throw new InvalidOperationException("Unexpected fixture endpoint");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        }
        protected override void Dispose(bool disposing) { if (disposing) Key.Dispose(); base.Dispose(disposing); }
    }

    [Theory]
    [InlineData("authentik", "groups", false, false, false)]
    [InlineData("authelia", "groups", false, false, false)]
    [InlineData("keycloak", "realm_access.roles", false, false, false)]
    [InlineData("pocket-id", "groups", true, false, false)]
    [InlineData("kanidm-par", "groups", true, true, false)]
    [InlineData("google-multi-host", "groups", false, false, true)]
    public async Task ProviderShapesPreservePkceNonceRolesAndOptionalUserInfo(string fixture, string roleClaim, bool noProfile, bool par, bool multiHost)
    {
        using var provider = new Provider { MultiHost = multiHost };
        var config = new OidConfig { OidEndpoint = provider.Issuer, OidClientId = "jellyfin", OidSecret = "synthetic", RoleClaim = roleClaim, DoNotLoadProfile = noProfile, DisablePushedAuthorization = !par, DoNotValidateEndpoints = multiHost };
        if (roleClaim.Contains('.')) { provider.RoleClaim = "realm_access"; provider.Roles = new { roles = new[] { "allowed", "admin" } }; }
        var (adapter, transaction) = await Start(provider, config);
        var identity = await adapter.Verify(transaction, "?code=synthetic&state=" + transaction.OidState!.State);
        Assert.Equal(provider.Issuer, identity.Issuer);
        Assert.Equal("stable-subject", identity.Subject);
        Assert.Contains("allowed", identity.Roles);
        Assert.Equal(!noProfile, provider.ProfileRequested);
        Assert.Equal(par, provider.ParRequested);
        Assert.NotEmpty(fixture);
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("nonce")]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("expiry")]
    [InlineData("userinfo-subject")]
    [InlineData("state")]
    public async Task RejectsUnverifiedIdentity(string invalid)
    {
        using var provider = new Provider { Invalid = invalid };
        var config = new OidConfig { OidEndpoint = provider.Issuer, OidClientId = "jellyfin", DisablePushedAuthorization = true };
        var (adapter, transaction) = await Start(provider, config);
        await Assert.ThrowsAsync<SsoException>(() => adapter.Verify(transaction, "?code=synthetic&state=" + (invalid == "state" ? "other" : transaction.OidState!.State)));
    }

    [Theory]
    [InlineData("@{avatar-url}", "https://images.example/a b.png?size=1&name=a/b")]
    [InlineData("@{picture}", "https://images.example/a b.png?size=1&name=a/b")]
    [InlineData("https://images.example/@{filename}?name=@{name}", "https://images.example/a%2Fb%3F.png?name=a%26b%3Dc")]
    [InlineData("@{missing}", null)]
    [InlineData("@{avatar-url}/@{filename}", "https%3A%2F%2Fimages.example%2Fa%20b.png%3Fsize%3D1%26name%3Da%2Fb/a%2Fb%3F.png")]
    public async Task AvatarTemplatesDistinguishWholeUrlsFromComponents(string format, string? expected)
    {
        using var provider = new Provider { ExtraClaims = new()
        {
            ["avatar-url"] = "https://images.example/a b.png?size=1&name=a/b",
            ["picture"] = "https://images.example/a b.png?size=1&name=a/b",
            ["filename"] = "a/b?.png", ["name"] = "a&b=c",
        } };
        var config = new OidConfig { OidEndpoint = provider.Issuer, OidClientId = "jellyfin", AvatarUrlFormat = format, DisablePushedAuthorization = true };
        var (adapter, transaction) = await Start(provider, config);
        var identity = await adapter.Verify(transaction, "?code=synthetic&state=" + transaction.OidState!.State);
        Assert.Equal(expected, identity.AvatarUrl);
    }

    [Fact]
    public async Task SignedZitadelRolesAreOptInScopedAndRevocable()
    {
        using var provider = new Provider { RoleClaim = "urn:zitadel:iam:org:project:roles", Roles = new Dictionary<string, object>
        {
            ["allowed"] = new Dictionary<string, string> { ["org-a"] = "example.test", ["org-b"] = "other.test" },
            ["admin"] = new Dictionary<string, string> { ["org-b"] = "other.test" },
            ["download"] = new Dictionary<string, string> { ["org-a"] = "example.test" },
        } };
        var config = new OidConfig { OidEndpoint = provider.Issuer, OidClientId = "jellyfin", RoleClaim = provider.RoleClaim,
            DisablePushedAuthorization = true, UseZitadelRoles = true, ZitadelOrganizationIds = ["org-a"], Roles = ["allowed"],
            EnableAuthorization = true, AdminRoles = ["admin"], GroupPermissions = [new() { Role = "download", Permissions = new() { ["EnableContentDownloading"] = true } }] };
        ConfigurationMigration.NormalizeProvider(config);
        async Task<ExternalIdentity> Verify()
        {
            var (adapter, transaction) = await Start(provider, config);
            return await adapter.Verify(transaction, "?code=synthetic&state=" + transaction.OidState!.State);
        }
        var identity = await Verify();
        Assert.Equal(new[] { "allowed", "download" }, identity.Roles);
        var policy = PermissionPolicy.Resolve(config, identity.Roles, null);
        Assert.False(policy.Values[Jellyfin.Database.Implementations.Enums.PermissionKind.IsAdministrator]);
        Assert.True(policy.Values[Jellyfin.Database.Implementations.Enums.PermissionKind.EnableContentDownloading]);
        config.ZitadelOrganizationIds = ["org-a", "org-b"];
        identity = await Verify();
        Assert.True(PermissionPolicy.Resolve(config, identity.Roles, null).Values[Jellyfin.Database.Implementations.Enums.PermissionKind.IsAdministrator]);
        config.ZitadelOrganizationIds = ["org-a"];
        provider.Roles = new Dictionary<string, object> { ["allowed"] = new Dictionary<string, string> { ["org-a"] = "example.test" } };
        identity = await Verify();
        policy = PermissionPolicy.Resolve(config, identity.Roles, null);
        Assert.False(policy.Values[Jellyfin.Database.Implementations.Enums.PermissionKind.IsAdministrator]);
        Assert.False(policy.Values[Jellyfin.Database.Implementations.Enums.PermissionKind.EnableContentDownloading]);
        provider.Roles = new Dictionary<string, object> { ["allowed"] = new Dictionary<string, string> { ["org-b"] = "other.test" } };
        identity = await Verify();
        Assert.Empty(identity.Roles);
        Assert.Equal(403, Assert.Throws<SsoException>(() => IdentityPolicy.Admit(config, identity.Roles)).Status);
        config.UseZitadelRoles = false;
        await Assert.ThrowsAsync<SsoException>(Verify);
    }

    [Theory]
    [InlineData("client_secret_post", "client_secret_basic", false, false)]
    [InlineData("client_secret_post", "client_secret_basic", true, false)]
    [InlineData("client_secret_post", "client_secret_basic", true, true)]
    [InlineData("client_secret_post", "client_secret_basic", false, true)]
    [InlineData("client_secret_post", "client_secret_post", true, false)]
    [InlineData("client_secret_post", "client_secret_post", true, true)]
    [InlineData("client_secret_basic", "client_secret_basic", false, false)]
    [InlineData("client_secret_basic", "client_secret_basic", true, false)]
    [InlineData("client_secret_basic", "client_secret_post", true, false)]
    [InlineData("client_secret_basic", "client_secret_post", true, true)]
    [InlineData("client_secret_basic", "client_secret_basic", true, true)]
    [InlineData("client_secret_basic", "client_secret_basic", false, true)]
    [InlineData("none", "none", true, false)]
    public async Task ClientAuthenticationAndParFailuresAreEnforcedAndRedacted(string tokenMethod, string parMethod, bool par, bool rejectPar)
    {
        using var provider = new Provider { RequiredAuthentication = tokenMethod, ParAuthentication = parMethod, Secret = "synthetic-secret", RejectPar = rejectPar };
        var config = ConfigurationMigration.Normalize(new PluginConfiguration());
        config.OidConfigs["test"] = new OidConfig { Enabled = true, OidEndpoint = provider.Issuer, OidClientId = "jellyfin", OidSecret = tokenMethod == "none" ? "" : provider.Secret, DisablePushedAuthorization = !par };
        ConfigurationMigration.NormalizeProvider(config.OidConfigs["test"]);
        using var transactions = new LoginTransactions(TimeProvider.System);
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new("jellyfin.example");
        context.Request.PathBase = "/base";
        context.Request.Path = "/sso/OID/start/test";
        var logger = new Moq.Mock<Microsoft.Extensions.Logging.ILogger<Jellyfin.Plugin.SSO_Auth.Api.SSOController>>();
        var controller = new Jellyfin.Plugin.SSO_Auth.Api.SSOController(new(() => config, c => config = c), transactions, new(provider), null!, null!, null!, logger.Object)
        { ControllerContext = new() { HttpContext = context } };
        var start = await controller.Start("OID", "test");
        Assert.Equal(par, provider.ParRequested);
        // Characterize the pinned dependency's distinct endpoint defaults. These
        // rejected combinations remain compatibility follow-ups, not supported flows.
        var rejectedAtStart = par && (parMethod != "client_secret_basic" || rejectPar);
        Microsoft.AspNetCore.Mvc.ActionResult result = start;
        if (rejectedAtStart)
        {
            Assert.Equal(0, transactions.Count);
            Assert.Equal(0, provider.TokenRequests);
        }
        else
        {
            var redirect = Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectResult>(start);
            var query = QueryHelpers.ParseQuery(new Uri(redirect.Url).Query);
            var state = par ? provider.State : query["state"].ToString();
            if (!par)
            {
                provider.Nonce = query["nonce"].ToString();
                provider.Challenge = query["code_challenge"].ToString();
            }
            context.Request.Headers.Cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0];
            context.Request.Path = "/sso/OID/redirect/test";
            context.Request.QueryString = new("?code=synthetic-code&state=" + state);
            result = await controller.OidPost("test", state);
            Assert.Equal(1, provider.TokenRequests);
        }
        var success = !rejectedAtStart && tokenMethod == "client_secret_post";
        if (success) Assert.IsType<Microsoft.AspNetCore.Mvc.ContentResult>(result);
        else
        {
            var error = Assert.IsType<Microsoft.AspNetCore.Mvc.ObjectResult>(result);
            Assert.Equal(400, error.StatusCode);
            Assert.DoesNotContain("synthetic-", JsonSerializer.Serialize(error.Value));
            Assert.Equal(0, transactions.Count);
        }
        foreach (var entry in logger.Invocations.Where(i => i.Method.Name == "Log"))
        {
            Assert.DoesNotContain("synthetic-", entry.Arguments[2]?.ToString());
            Assert.Null(entry.Arguments[3]); // Never log a raw provider exception.
        }
        if (!success) Assert.NotEmpty(logger.Invocations);
        Assert.Equal(success ? 1 : 0, provider.IssuedTokens);
        Assert.Equal(par ? rejectedAtStart ? new[] { "client_secret_basic" } : new[] { "client_secret_basic", "client_secret_post" } : new[] { "client_secret_post" }, provider.AuthenticationMethods);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("wrong")]
    [InlineData("plain")]
    public async Task PublicClientsRequireS256WithoutSendingASecret(string verifier)
    {
        using var provider = new Provider { RequiredAuthentication = "none" };
        var config = new OidConfig { OidEndpoint = provider.Issuer, OidClientId = "jellyfin", OidSecret = "", DisablePushedAuthorization = true };
        var (adapter, transaction) = await Start(provider, config);
        Assert.False(string.IsNullOrWhiteSpace(provider.Challenge));
        if (verifier != "valid")
        {
            transaction.OidState!.CodeVerifier = verifier switch { "missing" => "", "plain" => provider.Challenge!, _ => LoginTransactions.Secret() };
            await Assert.ThrowsAsync<SsoException>(() => adapter.Verify(transaction, "?code=synthetic&state=" + transaction.OidState.State));
        }
        else
        {
            Assert.Equal("stable-subject", (await adapter.Verify(transaction, "?code=synthetic&state=" + transaction.OidState!.State)).Subject);
        }
        Assert.Equal(verifier == "valid" ? 1 : 0, provider.IssuedTokens);
        Assert.All(provider.AuthenticationMethods, method => Assert.Equal("none", method));
        Assert.False(provider.ParRequested);
        Assert.Equal(1, provider.TokenRequests);
    }

    private static async Task<(OidcAdapter, LoginTransaction)> Start(Provider provider, OidConfig config)
    {
        const string callback = "https://jellyfin.example/base/sso/OID/redirect/test";
        var adapter = new OidcAdapter(provider);
        var nonce = LoginTransactions.Secret();
        var state = await adapter.PrepareLogin(config, callback, nonce);
        Assert.False(state.IsError, state.Error);
        if (!provider.ParRequested)
        {
            var query = QueryHelpers.ParseQuery(new Uri(state.StartUrl).Query);
            provider.Nonce = query["nonce"].ToString();
            provider.Challenge = query["code_challenge"].ToString();
            Assert.Equal("S256", query["code_challenge_method"].ToString());
        }
        return (adapter, new LoginTransaction("OID", "test", callback, "browser", null, ConfigurationMigration.Fingerprint(config), config, OidState: state, Nonce: nonce));
    }
}
