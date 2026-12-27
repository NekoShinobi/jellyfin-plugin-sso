# Tinyauth

!!! warning "Community-reported, untested"

    An upstream user reported Tinyauth OIDC sign-in working, after changing the
    callback scheme to HTTPS ([discussion #362](https://github.com/9p4/jellyfin-plugin-sso/discussions/362)).
    The report has no versions or settings. This page is derived from Tinyauth's
    documentation and source and the plugin's validation rules, and has not been
    tested on Jellyfin 12. See [Tinyauth's OIDC guide](https://tinyauth.app/docs/guides/oidc)
    for current configuration.

Follow [initial setup](../getting-started.md) and review
[permissions](../configuration.md#permissions) first.

Tinyauth acts as an OIDC provider from **v5.0.0**. Earlier releases are only a
forward-auth proxy and cannot be used with this plugin. v5.1.0 fixed security
issues in the OIDC server; use v5.1 or later.

## Tinyauth's config

Tinyauth's OIDC server requires an HTTPS `TINYAUTH_APPURL`; its scheme and host
become the issuer. Generate a client with `tinyauth oidc create jellyfin`, then
configure it with the printed values:

```sh
TINYAUTH_APPURL=https://auth.example.com
TINYAUTH_OIDC_CLIENTS_JELLYFIN_CLIENTID=<printed-client-id>
TINYAUTH_OIDC_CLIENTS_JELLYFIN_CLIENTSECRET=<printed-client-secret>
TINYAUTH_OIDC_CLIENTS_JELLYFIN_TRUSTEDREDIRECTURIS=https://jellyfin.example.com/sso/OID/redirect/tinyauth
TINYAUTH_OIDC_CLIENTS_JELLYFIN_NAME=Jellyfin
```

The redirect URI must match the plugin's callback exactly. Persist Tinyauth's
`/data` volume so its signing keys survive restarts.

## Jellyfin's config

| Dashboard field           | Value                                                       |
| ------------------------- | ----------------------------------------------------------- |
| Provider name             | `tinyauth`                                                  |
| Issuer URL                | `https://auth.example.com`                                  |
| Client ID / Client secret | The values printed by `tinyauth oidc create`                |
| Additional scopes         | `groups` (only for LDAP or upstream-OAuth users; see below) |
| Role claim                | `groups` (only with the scope above)                        |

Tinyauth serves every endpoint from the issuer host, accepts the plugin's
`client_secret_post` token request, signs ID tokens with RS256, and does not
advertise PAR, so no compatibility settings in **Advanced** are needed.

`preferred_username` is the Tinyauth username. Tinyauth includes `groups` only
for users from LDAP or an upstream OAuth provider; local Tinyauth users have no
groups. If you leave **Role claim** and **Who can sign in** empty, every user who
can sign in to Tinyauth is admitted to Jellyfin. Enter admitted groups only when
all intended users receive them.

If the callback is generated with `http://` behind a TLS-terminating proxy, as in
the upstream report, fix the proxy's forwarded protocol and Jellyfin's known
proxies first; set **Scheme override** to `https` only if that is not possible.
See [public URLs and proxies](../troubleshooting.md#public-urls-and-proxies).

Tinyauth derives each user's `sub` from the username and client ID. Renaming a
user or changing the client ID changes their identity, and the next sign-in does
not find the old link.
