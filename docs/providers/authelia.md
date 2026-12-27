# Authelia

!!! note "Recipe validation status"

    This recipe is inherited from upstream and has **not been revalidated on
    Jellyfin 12**. Provider UI labels may differ by version. Use the
    [provider's documentation](https://www.authelia.com/integration/openid-connect/clients/jellyfin/) for current administration steps.

Follow [initial setup](../getting-started.md) and review
[permissions](../configuration.md#permissions) first. YAML blocks below describe
plugin field values; the plugin does not import YAML. Include explicit shared
policy fields when using the JSON API.

## Authelia's config

The `identity_providers` client for Authelia v4.38 and later:

```yaml
identity_providers:
  oidc:
    # hmac secret and JWKS signing keys omitted; see Authelia's documentation
    clients:
      - client_id: jellyfin
        client_name: Jellyfin
        # Digest of a random secret, created with `authelia crypto hash generate`
        client_secret: "$pbkdf2-sha512$310000$..."
        public: false
        authorization_policy: two_factor
        require_pkce: true
        pkce_challenge_method: S256
        redirect_uris:
          - https://jellyfin.example.com/sso/OID/redirect/authelia
        scopes: [openid, profile, groups]
        response_types: [code]
        grant_types: [authorization_code]
        userinfo_signed_response_alg: none
        token_endpoint_auth_method: client_secret_post
```

`token_endpoint_auth_method` must be `client_secret_post`: the plugin sends the
client secret in the token request body. Store a hashed `client_secret`; Authelia
has deprecated plaintext client secrets. Configure the omitted signing keys
following [Authelia's Jellyfin guide](https://www.authelia.com/integration/openid-connect/clients/jellyfin/)
for your Authelia version. The discovered `jwks_uri` must be reachable from
Jellyfin's runtime.

## Jellyfin's config

```yaml
authelia:
  OidEndpoint: https://authelia.example.com
  OidClientId: jellyfin
  OidSecret: <the unhashed secret>
  OidScopes: ["groups"]
  RoleClaim: groups
  DisablePushedAuthorization: true
```

The issuer is Authelia's root URL. Request the `groups` scope to receive group
membership. Authelia returns `groups` and `preferred_username` from UserInfo
rather than the ID token by default; the plugin loads UserInfo, so leave **Skip
the UserInfo endpoint** off.

Authelia advertises pushed authorization requests (PAR), and the plugin uses them
automatically with HTTP Basic client authentication. Authelia 4.39 accepts that
by default, but upcoming releases authenticate PAR with the client's
`token_endpoint_auth_method`, which would reject it. `DisablePushedAuthorization`
avoids both cases. It does not repair signing keys, TLS, issuer, or callback
mismatches.

List the groups allowed to sign in under **Who can sign in**, and grant
administrator status with a [group rule](../permissions.md).
