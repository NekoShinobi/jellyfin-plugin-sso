# authentik

!!! note "Recipe validation status"

    This recipe is inherited from upstream and has **not been revalidated on
    Jellyfin 12**. Provider UI labels may differ by version. authentik's own
    Jellyfin page now covers only LDAP; use its
    [OAuth2/OpenID provider documentation](https://docs.goauthentik.io/add-secure-apps/providers/oauth2/)
    for current administration steps.

Follow [initial setup](../getting-started.md) and review
[permissions](../configuration.md#permissions) first. YAML blocks below describe
plugin field values; the plugin does not import YAML. Include explicit shared
policy fields when using the JSON API.

## authentik's config

Create an **OAuth2/OpenID Provider** and an application for it, for example with
**Applications → Create with provider**:

- **Client type**: Confidential.
- **Redirect URIs**: one entry with matching mode **Strict** and the exact URL
  `https://jellyfin.example.com/sso/OID/redirect/authentik`.
- **Signing Key**: select a certificate, such as the built-in self-signed one.
  Without a signing key authentik signs ID tokens with HS256 using the client
  secret, which the plugin rejects; it accepts only RSA and EC signatures.
- Keep the default scope mappings, including the `profile` mapping.

authentik's built-in `profile` scope mapping already returns `groups` (the user's
group names) and `preferred_username`. The plugin always requests `profile`, so
no custom groups mapping or extra scope is needed. Older guides used a custom
`groups` scope with `user.ak_groups`; authentik 2026.2 deprecated `ak_groups` in
favor of `user.groups`.

## Jellyfin's config

```yaml
authentik:
  OidEndpoint: https://authentik.example.com/application/o/jellyfin/
  OidClientId: <same-as-in-authentik>
  OidSecret: <redacted>
  RoleClaim: groups
```

With the default per-provider issuer mode, the issuer is
`https://authentik.example.com/application/o/APPLICATION_SLUG/`, using your
application's slug. Copy the **OpenID Configuration Issuer** from the provider's
overview rather than another installation's path. authentik serves every
endpoint from the same host and does not advertise PAR, so no compatibility
settings in **Advanced** are needed. For discovery errors, see
[discovery diagnostics](../troubleshooting.md#discovery-and-claims-diagnostics);
do not disable endpoint validation as a default.

Use the exact provider key `authentik` in both the login and callback URL. The
client must issue signed ID tokens without encryption; leave the provider's
**Encryption Key** empty because this plugin has no JWE decryption-key
configuration. See [supported tokens and claims](../configuration.md#oidc-settings).

List the groups allowed to sign in under **Who can sign in**, and grant
administrator status with a [group rule](../permissions.md).
