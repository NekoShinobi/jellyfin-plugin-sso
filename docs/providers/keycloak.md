# Keycloak (OIDC and SAML)

!!! note "Recipe validation status"

    This recipe is inherited from upstream and has **not been revalidated on
    Jellyfin 12**. Labels below follow the Keycloak 26 admin console. Use the
    [provider's documentation](https://www.keycloak.org/docs/latest/server_admin/) for current administration steps.

Follow [initial setup](../getting-started.md) and review
[permissions](../configuration.md#permissions) first. YAML blocks below describe
plugin field values; the plugin does not import YAML. Include explicit shared
policy fields when using the JSON API.

Create a realm with some usable users before starting.

## Keycloak OIDC

### Keycloak's config

Create a client with type **OpenID Connect** and these settings:

- **Client authentication**: On (a confidential client).
- **Authentication flow**: **Standard flow**.
- **Root URL** and **Home URL**: your Jellyfin URL, such as `https://jellyfin.example.com`.
- **Valid redirect URIs**: `https://jellyfin.example.com/sso/OID/redirect/keycloak`.

Save, open the **Credentials** tab, and note the client secret. Keep the default
**Client Id and Secret** authenticator: the plugin sends the secret in the token
request body and with HTTP Basic for pushed authorization requests (PAR), which
Keycloak advertises and the plugin uses automatically.

The claim used for roles must reach the ID token or UserInfo response; a claim
only in the access token is not read. Choose one:

- **Groups**: open the client's **Client scopes** tab, then the
  `CLIENT_ID-dedicated` scope, and choose **Add mapper → By configuration →
  Group Membership**. Set **Token Claim Name** to `groups` and turn on **Add to
  ID token** and **Add to userinfo**. **Full group path** is on by default, which
  produces values such as `/jellyfin_users`; turn it off for bare names, or enter
  the full paths in Jellyfin.
- **Realm roles**: the default `roles` client scope puts `realm_access.roles` in
  the access token only. Either turn on **Add to ID token** or **Add to userinfo**
  on its **realm roles** mapper (this affects every client using that scope), or
  add a **User Realm Role** mapper to the dedicated scope with **Multivalued**,
  **Add to ID token**, and **Add to userinfo** on.
- **Client roles**: as for realm roles, using a **User Client Role** mapper. Its
  default claim name contains `${client_id}`; use the actual client ID in the
  Jellyfin role claim path.

### Jellyfin's config

```yaml
keycloak:
  OidEndpoint: https://keycloak.example.com/realms/<realm>
  OidClientId: <same-as-in-keycloak>
  OidSecret: <redacted>
  RoleClaim: groups # or realm_access.roles, matching the mapper above
```

Keycloak releases before 17 include `/auth` in the issuer, such as
`https://keycloak.example.com/auth/realms/<realm>`. Copy the `issuer` from the
realm's discovery document.

## Keycloak SAML

### Keycloak's config

Create a client with type **SAML**. Its **Client ID** is the service provider
entity ID, which becomes `SamlClientId`. Set:

- **Root URL** and **Home URL**: your Jellyfin URL.
- **Valid redirect URIs** and **Master SAML Processing URL**:
  `https://jellyfin.example.com/sso/SAML/post/keycloak`.
- **Name ID format**: `persistent`. Keycloak returns a generated per-client value
  such as `G-0b1c…`, which also becomes the new Jellyfin username;
  [link existing accounts](../accounts-and-clients.md#linking-existing-accounts)
  first.
- **Signature and Encryption**: **Sign documents** On, using RSA_SHA256.
- **Keys** tab: **Client signature required** Off, because the plugin does not
  sign its requests, and **Encrypt assertions** Off, because it cannot decrypt
  them.

Roles come from SAML attributes named exactly `Role`. Keycloak's default
`role_list` client scope provides them with its **role list** mapper, which emits
the user's roles under that name. OIDC token and UserInfo mapper toggles do not
apply to SAML.

Copy the realm signing certificate from **Realm settings → Keys**, using the
**Certificate** button on the RS256 key, or from the `X509Certificate` element of
`https://keycloak.example.com/realms/<realm>/protocol/saml/descriptor`.

### Jellyfin's config

```yaml
keycloak:
  SamlEndpoint: https://keycloak.example.com/realms/<realm>/protocol/saml
  SamlIssuer: https://keycloak.example.com/realms/<realm>
  SamlNameIdFormat: urn:oasis:names:tc:SAML:2.0:nameid-format:persistent
  SamlClientId: <same-as-in-keycloak>
  SamlCertificate: <base64 certificate body>
```
