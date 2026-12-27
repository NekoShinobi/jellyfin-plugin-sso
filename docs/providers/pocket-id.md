# Pocket ID

!!! note "Recipe validation status"

    This recipe is inherited from upstream and has **not been revalidated on
    Jellyfin 12**. Labels below follow Pocket ID 3. Use the
    [provider's Jellyfin example](https://pocket-id.org/docs/client-examples/jellyfin) for current administration steps.

Follow [initial setup](../getting-started.md) and review
[permissions](../configuration.md#permissions) first. YAML blocks below describe
plugin field values; the plugin does not import YAML. Include explicit shared
policy fields when using the JSON API.

Pocket ID is a simple OIDC provider that signs users in with passkeys.

## Pocket ID's config

1. Sign in to Pocket ID as an administrator and open **OIDC Clients → Add OIDC
   Client**.
2. Name the client, for example `Jellyfin`, and choose client type
   **Confidential**.
3. Set **Callback URLs** to `https://jellyfin.example.com/sso/OID/redirect/pocketid`.
   The `pocketid` part must match the plugin's provider name.
4. Keep **PKCE** on, and use HTTPS for Pocket ID's public URL.
5. On the **Access** tab, choose who can sign in. A new client admits no one
   until you select groups, such as `jellyfin_users` and `jellyfin_admins`, or
   all users.
6. Copy the client ID and secret.

## Jellyfin's config

```yaml
pocketid:
  OidEndpoint: https://pocketid.example.com
  OidClientId: <pocket-id-client-id>
  OidSecret: <pocket-id-secret>
  OidScopes: ["groups"] # Pocket ID returns group names with this scope
  RoleClaim: groups
  Roles: ["jellyfin_users", "jellyfin_admins"] # groups allowed to sign in
  EnableAuthorization: true # optional: manage Jellyfin permissions from groups
  AvatarUrlFormat: "@{picture}" # optional: use each user's Pocket ID picture
```

The issuer is Pocket ID's `APP_URL`. Pocket ID advertises pushed authorization
requests (PAR), which the plugin uses automatically. If `INTERNAL_APP_URL` is
set, Pocket ID advertises its token, UserInfo, PAR, and key endpoints on that
internal host; the plugin's endpoint-host check then fails unless **Allow
endpoints on other hosts** is on, and Jellyfin must be able to reach that host.

Grant administrator status with a [group rule](../permissions.md) for
`jellyfin_admins`, and keep that group in **Who can sign in** too. The
`AdminRoles` field shown in older versions of this recipe is converted into such
a rule.

The plugin downloads avatars only from public HTTPS addresses. A Pocket ID
reachable only on a private network address produces no avatar; sign-in still
succeeds. See [avatar downloads](../configuration.md#shared-settings-and-stored-state).
