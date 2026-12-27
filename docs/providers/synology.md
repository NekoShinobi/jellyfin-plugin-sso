# Synology SSO Server

!!! warning "Community-reported, untested"

    An upstream user reported Synology SSO Server sign-in working before the 5.0
    rewrite ([discussion #226](https://github.com/9p4/jellyfin-plugin-sso/discussions/226)).
    This page is derived from Synology's documentation, reported discovery
    documents, and the plugin's validation rules. It has not been tested on
    Jellyfin 12. Whether Synology echoes the `nonce` the plugin requires has not
    been confirmed. See [Synology's SSO Server help](https://kb.synology.com/en-global/DSM/help/SSOServer/sso_server_service?version=7)
    for current steps.

Follow [initial setup](../getting-started.md) and review
[permissions](../configuration.md#permissions) first. These steps use the **SSO
Server** package on DSM 7.

## Synology's config

1. In **SSO Server → General Settings**, set **Server URL** to the HTTPS domain
   name users and Jellyfin will reach, such as `https://nas.example.com`. Synology
   requires a domain with a valid certificate; IP addresses and QuickConnect are
   not accepted.
2. In **Service → OIDC**, tick **Enable OIDC server** and note the **Well-known
   URL**.
3. In **Application → Add → OIDC**, enter an application name and the plugin's
   exact callback, such as `https://jellyfin.example.com/sso/OID/redirect/synology`.
4. Select the application and choose **Edit** to copy the **Application ID** and
   **Application secret**.

## Jellyfin's config

| Dashboard field   | Value                                           |
| ----------------- | ----------------------------------------------- |
| Provider name     | `synology`                                      |
| Issuer URL        | `https://nas.example.com/webman/sso`            |
| Client ID         | The Application ID                              |
| Client secret     | The Application secret                          |
| Additional scopes | `groups`                                        |
| Role claim        | `groups`                                        |
| Who can sign in   | The DSM groups allowed to sign in, one per line |
| Username claim    | `username`                                      |

The issuer is the well-known URL without `/.well-known/openid-configuration`.
It is built from the **Server URL**, including any port. If Jellyfin reaches the
NAS by a different host or port than that URL, the discovery issuer does not
match and sign-in fails; fix the URL rather than relaxing issuer validation.
The upstream report traced its failure to an outdated domain name in proxy
configuration.

Synology issues no `preferred_username` claim. Set **Username claim** to
`username` so new Jellyfin accounts use the DSM username. Its discovery document
does not list the `profile` scope that the plugin always requests; other clients
report that Synology ignores it.

Synology returns `groups` only when the `groups` scope is requested. Values are
DSM group names, such as `administrators` or a group you create for Jellyfin.
With a directory (AD or LDAP) account type they look like `DOMAIN\group`; enter
them exactly as issued. Synology signs ID tokens with RS256, serves every
endpoint from the issuer host, and does not advertise PAR, so no compatibility
settings in **Advanced** are needed.

Grant administrator status with a [group rule](../permissions.md) rather than
reusing DSM's `administrators` group unless every NAS administrator should also
administer Jellyfin.

Synology's `sub` is the username (with a domain suffix for directory accounts),
so renaming a DSM user changes their identity and the next sign-in does not find
the old link.
