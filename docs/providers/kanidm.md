# Kanidm

!!! note "Recipe validation status"

    This recipe is inherited from upstream and has **not been revalidated on
    Jellyfin 12**. Provider commands may differ by version. Use the
    [provider's documentation](https://kanidm.github.io/kanidm/stable/integrations/oauth2.html) for current administration steps.

Follow [initial setup](../getting-started.md) and review
[permissions](../configuration.md#permissions) first. YAML blocks below describe
plugin field values; the plugin does not import YAML. Include explicit shared
policy fields when using the JSON API.

Kanidm is a modern and simple identity management platform written in Rust.

## Kanidm's config

```shell
kanidm system oauth2 create jellyfin "Jellyfin" https://jellyfin.example.com/

# Use the short name instead of the SPN (name@idm.example.com) as preferred_username
kanidm system oauth2 prefer-short-username jellyfin

kanidm system oauth2 add-redirect-url jellyfin https://jellyfin.example.com/sso/OID/redirect/kanidm
# Optional: the legacy callback used by old /sso/OID/p/kanidm login links
kanidm system oauth2 add-redirect-url jellyfin https://jellyfin.example.com/sso/OID/r/kanidm

# Optionally set up groups for Jellyfin
kanidm group create jellyfin_admins
kanidm group create jellyfin_users

kanidm system oauth2 update-scope-map jellyfin jellyfin_admins openid profile groups
kanidm system oauth2 update-scope-map jellyfin jellyfin_users openid profile groups
```

Get the client secret with `kanidm system oauth2 show-basic-secret jellyfin`.

Kanidm requires PKCE, which the plugin always uses, and signs ID tokens with
ES256, which the plugin accepts; `warning-enable-legacy-crypto` is not needed.
It serves every endpoint from the issuer host and does not advertise PAR.

## Jellyfin's config

```yaml
kanidm:
  OidEndpoint: https://idm.example.com/oauth2/openid/jellyfin
  OidClientId: jellyfin
  OidSecret: <kanidm-secret>
  OidScopes: ["groups"]
  RoleClaim: groups
  Roles: # groups allowed to sign in
    - jellyfin_users@idm.example.com
    - jellyfin_admins@idm.example.com
  EnableAuthorization: true # optional: manage Jellyfin permissions from groups
```

The `groups` claim lists each group twice, by SPN (`jellyfin_users@idm.example.com`)
and by UUID. Enter the SPN form, including your Kanidm domain, in **Who can sign
in** and in group rules. Include administrators' groups in **Who can sign in**
even if they are not members of `jellyfin_users`.

Grant administrator status with a [group rule](../permissions.md) for
`jellyfin_admins@idm.example.com`. The `AdminRoles` field shown in older versions
of this recipe is converted into such a rule.

`preferred_username` is the plugin's default username claim. With
`prefer-short-username`, it is the short Kanidm name; without it, the SPN.
