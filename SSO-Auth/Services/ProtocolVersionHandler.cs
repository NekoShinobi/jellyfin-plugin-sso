#nullable enable
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.SSO_Auth.Services;

// Duende builds its discovery, JWKS, PAR, token and UserInfo requests itself, so
// HttpClient.DefaultRequestVersion does not apply to them. Offer HTTP/2 on each
// HTTPS request instead: ALPN selects h2 when the provider supports it and falls
// back to HTTP/1.1 otherwise. Plain HTTP is left alone because h2c without
// negotiation would break HTTP/1.1-only servers. HTTP/3 is not offered; it
// depends on libmsquic being present in the host.
public sealed class ProtocolVersionHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (string.Equals(request.RequestUri?.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && request.Version == HttpVersion.Version11
            && request.VersionPolicy == HttpVersionPolicy.RequestVersionOrLower)
        {
            request.Version = HttpVersion.Version20;
        }

        return base.SendAsync(request, cancellationToken);
    }
}
