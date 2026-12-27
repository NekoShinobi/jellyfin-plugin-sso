# Google OIDC

!!! note "Recipe validation status"

    Upstream reported Google sign-in working with limitations, including numeric
    usernames and an endpoint-validation exception. This has not been revalidated
    on Jellyfin 12, and no group/administrator mapping recipe is maintained here.

Follow [initial setup](../getting-started.md) and review
[permissions](../configuration.md#permissions) first.

## Google's config

Use Google's [OpenID Connect documentation](https://developers.google.com/identity/openid-connect/openid-connect)
to create an OAuth client of type **Web application** in the Google Cloud console.
Add the plugin's exact callback, such as
`https://jellyfin.example.com/sso/OID/redirect/google`, as an authorized redirect
URI, and note the client ID and secret.

## Jellyfin's config

| Dashboard field                               | Value                         |
| --------------------------------------------- | ----------------------------- |
| Provider name                                 | `google`                      |
| Issuer URL                                    | `https://accounts.google.com` |
| Client ID / Client secret                     | From the Google OAuth client  |
| Additional scopes                             | `email`                       |
| Username claim                                | `email`                       |
| **Advanced** → Allow endpoints on other hosts | On                            |

Google's discovery document places its authorization, token, UserInfo, and key
endpoints on different hosts (`accounts.google.com`, `oauth2.googleapis.com`,
`openidconnect.googleapis.com`, and `www.googleapis.com`). The plugin's
endpoint-host check rejects that document unless **Allow endpoints on other hosts**
(`DoNotValidateEndpoints`) is on. Keep issuer, HTTPS, and signature checks enabled.

Google ID tokens have no `preferred_username` claim. Without a username claim the
plugin falls back to `sub`, an opaque account ID (digits in practice), which produces numeric Jellyfin
usernames. Requesting `email` and setting the username claim to `email` gives a
readable name instead. The stable identity remains the Google `sub`.

Google issues no group claim, so leave **Role claim** empty. An empty **Who can
sign in** list then admits **every Google account** that completes sign-in,
including accounts outside your organization. Restrict the client in Google (for
example, an Internal consent screen for a Google Workspace organization, or a
Testing publishing status with listed test users) before enabling sign-in.

Do not assume a Google account's email or display name safely proves ownership
of an existing local Jellyfin user: a matching username signs in to that account.
Review [OIDC settings](../configuration.md#oidc-settings) and
[account matching](../accounts-and-clients.md#automatic-account-matching) before testing.
