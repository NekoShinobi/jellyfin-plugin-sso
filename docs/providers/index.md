# Identity providers

!!! note "Recipe validation status"

    These recipes preserve useful setup information. None is yet a Jellyfin 12
    certification; record the plugin/server/provider/client versions and test
    date when validating a recipe.

## Maintained recipes

These recipes are inherited from upstream and were reviewed against current
provider documentation and the plugin's validation rules.

| Provider                  | Protocol    | Role mapping                                             |
| ------------------------- | ----------- | -------------------------------------------------------- |
| [Authelia](authelia.md)   | OIDC        | `groups`, with the groups scope                          |
| [authentik](authentik.md) | OIDC        | `groups`, from the default profile scope                 |
| [Keycloak](keycloak.md)   | OIDC / SAML | Match the configured claim path or SAML `Role` attribute |
| [Pocket ID](pocket-id.md) | OIDC        | `groups`, with the groups scope                          |
| [Kanidm](kanidm.md)       | OIDC        | `groups` (group SPNs), with scope mapping                |
| [Google](google.md)       | OIDC        | No group claim                                           |

## Community-reported providers

Upstream users reported these providers working before the 5.0 rewrite. The
recipes are written from provider documentation and the plugin's validation
rules and are **untested** on Jellyfin 12. Upstream status is history, not a
compatibility claim for this fork.

| Provider                           | Protocol | Role mapping                               | Upstream report                                                             |
| ---------------------------------- | -------- | ------------------------------------------ | --------------------------------------------------------------------------- |
| [Microsoft Entra ID](entra-id.md)  | OIDC     | `roles` (app roles)                        | [Working, #328](https://github.com/9p4/jellyfin-plugin-sso/discussions/328) |
| [Synology SSO Server](synology.md) | OIDC     | `groups`, with the groups scope            | [Working, #226](https://github.com/9p4/jellyfin-plugin-sso/discussions/226) |
| [Tinyauth](tinyauth.md)            | OIDC     | `groups`, for LDAP or upstream-OAuth users | [Working, #362](https://github.com/9p4/jellyfin-plugin-sso/discussions/362) |
| [ZITADEL](zitadel.md)              | OIDC     | ZITADEL role objects                       | [Working, #168](https://github.com/9p4/jellyfin-plugin-sso/discussions/168) |

## Unresolved requests

No one has reported these working. Their recipes are untested starting points.

| Provider                                             | Protocol | Role mapping                     | Upstream request                                                               |
| ---------------------------------------------------- | -------- | -------------------------------- | ------------------------------------------------------------------------------ |
| [Microsoft Entra ID SAML](entra-id.md#entra-id-saml) | SAML     | `Role` from `user.assignedroles` | [Unanswered, #208](https://github.com/9p4/jellyfin-plugin-sso/discussions/208) |

All providers need a stable plugin provider name, an exact callback URL, and a
separate recovery administrator. Configure admitted groups and permission
synchronization explicitly; copying credentials alone is not a complete policy.

For a new provider, document its issuer, callbacks, scopes, role claim shape,
login/denial behavior, and tested versions. Use a non-administrator test account.

## Provider compatibility checklist

The plugin's protocol behavior decides most provider settings:

- It always requests `openid profile` and uses the authorization code flow with
  PKCE (S256). Public clients without a secret are not supported.
- It sends the client secret in the token request body (`client_secret_post`).
  A client restricted to HTTP Basic authentication fails at the code exchange.
- If discovery advertises pushed authorization requests (PAR), it uses them with
  HTTP Basic authentication. Turn on **Disable pushed authorization requests** if
  the provider rejects that.
- Every discovery endpoint must be on the issuer's host unless **Allow endpoints
  on other hosts** is on.
- ID tokens must be signed with RSA or EC keys (RS, PS, or ES 256/384/512), must
  not be encrypted, and must return the `nonce` sent by the plugin.

## Other OIDC providers

GitLab and tsidp have appeared in upstream setup requests. They have no validated
Jellyfin 12 recipe in this repository; the links below are starting points, not
a compatibility claim.

| Provider | Starting point                                                                                       | Plugin configuration to verify                                                                                         |
| -------- | ---------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------- |
| GitLab   | [GitLab's OIDC provider documentation](https://docs.gitlab.com/integration/openid_connect_provider/) | Use the GitLab instance authority and enable `openid` for the application; confirm the requested profile/group claims. |
| tsidp    | [The tsidp project](https://github.com/tailscale/tsidp)                                              | Verify the deployed issuer, client registration, and reachability from both Jellyfin's runtime and the browser.        |

Use [the generic setup flow](../getting-started.md), map the client credentials
to `OidClientId`/`OidSecret`, and configure only scopes and role claims actually
provided by that deployment. Keep discovery validation enabled. Do not assume
an unlisted provider emits `groups` or that leaving `Roles` empty restricts
admission. Before contributing a recipe, record exact versions and test allowed
and denied users, linking an existing account, and a restart. GitLab and tsidp
recipes remain pending that evidence.
