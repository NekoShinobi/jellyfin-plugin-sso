# ZITADEL

!!! warning "Community-reported, untested"

    An upstream user reported ZITADEL sign-in working before the 5.0 rewrite
    ([discussion #168](https://github.com/9p4/jellyfin-plugin-sso/discussions/168)).
    This page is derived from ZITADEL's documentation and the plugin's validation
    rules, and has not been tested against a live instance on Jellyfin 12. Console
    labels change; see [ZITADEL's documentation](https://zitadel.com/docs/guides/integrate/login/oidc/login-users)
    for current steps.

Follow [initial setup](../getting-started.md) and review
[permissions](../configuration.md#permissions) first.

## ZITADEL's config

1. In the console, open **Projects**, choose or create a project, then
   **Applications → New**. Choose type **Web**.
2. For the authentication method, choose **POST**. The plugin always sends the
   client secret in the token request body (`client_secret_post`). **Code** and
   **Basic** send it in an authorization header and fail at the token exchange;
   **PKCE** creates a client without a secret.
3. Add the exact redirect URI, such as
   `https://jellyfin.example.com/sso/OID/redirect/zitadel`. Copy the client ID
   and secret when ZITADEL shows them. Upstream reports confirm the full callback
   path is required, not just the Jellyfin URL.
4. In the project, create roles such as `jellyfin_users` and `jellyfin_admins`,
   then grant them to users under **Authorizations**.
5. In the project's settings, turn on **Return user roles during authentication**
   (older consoles: **Assert Roles on Authentication**). Optionally turn on
   **Only authorized users can authenticate** so ZITADEL itself refuses users
   without a project role.

Leave **Development mode** off for an HTTPS Jellyfin; with it off, ZITADEL
requires an exact redirect URI match. ZITADEL signs tokens with RS256 by
default. Keep RSA or EC signing keys: the plugin rejects EdDSA (Ed25519) tokens.

## Jellyfin's config

| Dashboard field           | Value                                                       |
| ------------------------- | ----------------------------------------------------------- |
| Provider name             | `zitadel`                                                   |
| Issuer URL                | `https://auth.example.com` (your instance or custom domain) |
| Client ID / Client secret | From the ZITADEL application                                |
| Role claim                | `urn:zitadel:iam:org:project:roles`                         |
| Read ZITADEL role objects | On                                                          |
| ZITADEL organization IDs  | The ID of each organization whose role grants count         |
| Who can sign in           | `jellyfin_users` and `jellyfin_admins`, one per line        |

The issuer is the bare domain users sign in on, with no path, such as
`https://INSTANCE.zitadel.cloud` or your custom domain. If the instance has
several domains, use the one ZITADEL reports as `issuer` in its discovery
document. ZITADEL does not advertise PAR and serves every endpoint from that
domain, so no compatibility settings in **Advanced** are needed.

ZITADEL's role claim is an object that maps each role to the organizations that
granted it:

```json
{
  "urn:zitadel:iam:org:project:roles": {
    "jellyfin_users": { "123456789012345678": "acme.example.com" }
  }
}
```

The plugin rejects an object-valued role claim unless **Read ZITADEL role
objects** (`UseZitadelRoles`) is on, so this setting is required. The organization
IDs are the numeric IDs shown on the organization's page, not its domain or
name. Roles granted only in unlisted organizations are ignored. See
[ZITADEL role objects](../configuration.md#zitadel-role-objects) for the exact
matching rules.

With **Return user roles during authentication** on, the roles arrive in the
UserInfo response, which the plugin loads by default. If you turn on **Skip the
UserInfo endpoint**, also enable **User roles inside ID Token** in the
application's token settings.

Grant administrator status with a [group rule](../permissions.md) for
`jellyfin_admins`, and keep that role in **Who can sign in** too.

### Usernames

ZITADEL's `preferred_username` is the user's login name, typically
`username@primarydomain`. That does not match a local account named `username`,
so the first sign-in creates a new Jellyfin user. To keep an existing account,
[link it](../accounts-and-clients.md#linking-existing-accounts) first.
