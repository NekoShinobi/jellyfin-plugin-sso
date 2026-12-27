# Microsoft Entra ID (OIDC and SAML)

!!! warning "Community-reported, untested"

    An upstream user reported Entra ID **OIDC** sign-in working before the 5.0
    rewrite ([discussion #328](https://github.com/9p4/jellyfin-plugin-sso/discussions/328)).
    No one has reported a working Entra ID **SAML** setup; the upstream request
    ([discussion #208](https://github.com/9p4/jellyfin-plugin-sso/discussions/208))
    was closed without an answer. This page is derived from Microsoft's documentation
    and the plugin's validation rules. Neither protocol has been tested against a
    live tenant on Jellyfin 12. Portal labels change; see
    [Microsoft's OIDC documentation](https://learn.microsoft.com/en-us/entra/identity-platform/v2-protocols-oidc)
    for current steps.

Follow [initial setup](../getting-started.md) and review
[permissions](../configuration.md#permissions) first. Prefer OIDC: it has a
dashboard editor, and SAML needs an extra token-lifetime policy (see below).

Both protocols need your **tenant ID**, a GUID shown on the Entra admin center's
**Overview** page. Do not use a domain name such as `contoso.onmicrosoft.com` or
the `common` and `organizations` endpoints: their discovery issuer does not match
the authority, so issuer validation fails.

## Entra ID OIDC

### Entra's config

1. In the [Microsoft Entra admin center](https://entra.microsoft.com), open
   **App registrations → New registration**. Choose **Accounts in this
   organizational directory only** (single tenant).
2. Under **Redirect URI**, select the **Web** platform and enter the plugin's exact
   callback, such as `https://jellyfin.example.com/sso/OID/redirect/entra`. Leave
   the implicit-flow **ID tokens** checkbox off; the plugin uses the authorization
   code flow.
3. Under **Certificates & secrets**, create a client secret and copy its
   **Value** (not its secret ID). Secrets expire; record the expiry date.
4. Under **App roles → Create app role**, create a role for sign-in, such as
   display name `Jellyfin users`, **Allowed member types** `Users/Groups`, and
   **Value** `jellyfin_users`. Add others, such as `jellyfin_admins`, as needed.
5. In **Enterprise applications**, open the same application, then **Users and
   groups → Add user/group**. Assign each user or group a role. Assigning
   **groups** requires Entra ID P1 or P2, and nested groups are not expanded;
   assigning individual users works on the free tier.

Assigned app role **values** appear in the ID token's `roles` claim. Use app roles
rather than the `groups` claim: `groups` contains group object IDs, not names,
and is replaced by an overage link when a user has more than 200 groups.

### Jellyfin's config

| Dashboard field                               | Value                                                |
| --------------------------------------------- | ---------------------------------------------------- |
| Provider name                                 | `entra`                                              |
| Issuer URL                                    | `https://login.microsoftonline.com/TENANT_ID/v2.0`   |
| Client ID                                     | The application (client) ID                          |
| Client secret                                 | The secret **Value**                                 |
| Additional scopes                             | `email` (optional, only if you use an `email` claim) |
| Role claim                                    | `roles`                                              |
| Who can sign in                               | `jellyfin_users` and `jellyfin_admins`, one per line |
| **Advanced** → Allow endpoints on other hosts | On                                                   |

Entra's discovery document serves every endpoint from `login.microsoftonline.com`
except UserInfo, which is `https://graph.microsoft.com/oidc/userinfo`. The plugin's
endpoint-host check rejects that document unless **Allow endpoints on other hosts**
(`DoNotValidateEndpoints`) is on. Skipping UserInfo does not avoid the check.
Keep issuer, HTTPS, and signature checks enabled. Entra does not advertise PAR,
accepts the plugin's `client_secret_post` token request, and signs ID tokens with
RS256.

UserInfo returns only basic profile claims; `roles` and `preferred_username` come
from the ID token. Do not add scopes for another API (such as a custom
`api://…` scope): an access token for another resource cannot call Graph UserInfo.

Grant administrator status with a [group rule](../permissions.md) for
`jellyfin_admins`, and keep that role in **Who can sign in** too.

### Usernames and existing accounts

The default username claim, `preferred_username`, is the user's sign-in name
(UPN), such as `alice@example.com`. It does not match an existing local account
named `alice`, so the first sign-in creates a new Jellyfin user, as reported
upstream. To keep an existing account, have the user sign in locally first and
link the provider from [Account connections](../accounts-and-clients.md#linking-existing-accounts).
The stable identity is the ID token's `sub`, which Entra issues per application;
recreating the app registration changes every user's `sub`.

## Entra ID SAML

!!! warning "Default Entra assertions are rejected"

    The plugin rejects SAML assertions valid for more than one hour. Microsoft
    documents Entra's default assertion validity as 60–70 minutes after issue,
    so sign-in can fail with an invalid-validity error until you assign the
    token-lifetime policy described below.

SAML has no dashboard editor; configure it with the
[administrative API](../reference/api.md#administration).

### Entra's config

1. In **Enterprise applications → New application → Create your own
   application**, choose **Integrate any other application you don't find in the
   gallery (Non-gallery)**.
2. Open **Single sign-on → SAML** and edit **Basic SAML Configuration**. Set
   **Identifier (Entity ID)** to a URI you choose, such as
   `https://jellyfin.example.com/sso/SAML/entra`. This becomes `SamlClientId`;
   Entra requires the request's issuer to match it exactly.
3. In the same section, set **Reply URL (Assertion Consumer Service URL)** to
   `https://jellyfin.example.com/sso/SAML/post/entra`, which must match the
   callback the plugin sends. Leave **Sign on URL** and **Relay State** empty:
   IdP-initiated sign-in from My Apps is rejected, so users start at Jellyfin's
   `/sso/SAML/start/entra`.
4. In **Attributes & Claims**, choose **Add new claim** with **Name** `Role`, an
   empty **Namespace**, and **Source attribute** `user.assignedroles`. The plugin
   reads roles only from an attribute named exactly `Role`; Entra's default role
   claim uses a long URI name and is ignored.
5. Create app roles and assign users or groups as in the [OIDC steps](#entras-config)
   above (app roles are created on the matching **App registrations** entry).
6. Keep the default signing option, **Sign SAML assertion**, with SHA-256. Leave
   **Token encryption** off: the plugin cannot decrypt assertions.
7. Under **SAML Certificates**, download **Certificate (Base64)**.

The plugin requests a persistent NameID, and Entra honors the request's format
over the portal's **Unique User Identifier** setting. Entra issues an opaque,
per-application pairwise value, which also becomes the new Jellyfin username.
[Link existing accounts](../accounts-and-clients.md#linking-existing-accounts)
before relying on SAML for them.

### Limit the assertion lifetime

Assign a token-lifetime policy to the Jellyfin service principal so the assertion
expires within the plugin's one-hour window. Entra adds five minutes of skew to
the configured lifetime, so 45 minutes leaves room. With the
[Microsoft Graph PowerShell SDK](https://learn.microsoft.com/en-us/entra/identity-platform/configure-token-lifetimes):

```powershell
Connect-MgGraph -Scopes "Policy.ReadWrite.ApplicationConfiguration","Policy.Read.All","Application.ReadWrite.All"

$policy = New-MgPolicyTokenLifetimePolicy -DisplayName "Jellyfin SAML 45 minutes" `
  -Definition @('{"TokenLifetimePolicy":{"Version":1,"AccessTokenLifetime":"00:45:00"}}') `
  -IsOrganizationDefault:$false

$sp = Get-MgServicePrincipal -Filter "appId eq 'APPLICATION_ID'"
New-MgServicePrincipalTokenLifetimePolicyByRef -ServicePrincipalId $sp.Id `
  -OdataId "https://graph.microsoft.com/v1.0/policies/tokenLifetimePolicies/$($policy.Id)"
```

`AccessTokenLifetime` also governs this application's OIDC tokens; the minimum
is ten minutes. An organization-default policy takes precedence over a policy
assigned to the application.

### Jellyfin's config

Copy the certificate body only: remove the `-----BEGIN CERTIFICATE-----` and
`-----END CERTIFICATE-----` lines, leaving the base64 text.

```json
{
  "samlEndpoint": "https://login.microsoftonline.com/TENANT_ID/saml2",
  "samlIssuer": "https://sts.windows.net/TENANT_ID/",
  "samlClientId": "https://jellyfin.example.com/sso/SAML/entra",
  "samlNameIdFormat": "urn:oasis:names:tc:SAML:2.0:nameid-format:persistent",
  "samlCertificate": "BASE64_CERTIFICATE_BODY",
  "enabled": true,
  "enableAuthorization": true,
  "enableAllFolders": false,
  "enabledFolders": [],
  "roles": ["jellyfin_users", "jellyfin_admins"],
  "permissionDefaults": {
    "IsAdministrator": false
  },
  "groupPermissions": []
}
```

Send it to `/sso/SAML/Add/entra` as shown in the [API reference](../reference/api.md#administration).
`samlIssuer` is the **Microsoft Entra Identifier** from the SAML page, including
its trailing slash. `samlClientId` must equal the **Identifier (Entity ID)**
exactly. Review the [SAML requirements](../configuration.md#saml-settings) and
add your library policy and [group rules](../permissions.md) before testing.
