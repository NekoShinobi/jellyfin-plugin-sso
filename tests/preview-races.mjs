import assert from "node:assert/strict";

// Real DOM events and deliberately deferred promises, without timing sleeps.
export async function previewRaceChecks(
  page,
  moduleUrl,
  helpersUrl = moduleUrl.replace("SSO-Auth.permissions.js", "SSO-Auth.js"),
) {
  const cases = await page.evaluate(
    async ([url, helpers]) => {
      const { createPermissionEditor } = await import(url);
      const { element, iconButton, checkbox } = await import(helpers);
      const results = [];
      for (const change of ["remove", "membership", "libraries"]) {
        for (const failure of [false, true]) {
          const root = document.createElement("div");
          document.body.append(root);
          const pending = [];
          let changes = 0;
          const editor = createPermissionEditor(root, {
            element,
            iconButton,
            checkbox,
            definitions: [
              {
                Key: "EnableContentDownloading",
                Name: "Downloads",
                Category: "Media",
                Editable: true,
              },
            ],
            users: [],
            folders: [], // All saved library IDs are now unavailable.
            folderChoices: () => {},
            chosenFolders: () => [],
            changed: () => changes++,
            readProvider: () => editor.read(),
            preview: (request) =>
              new Promise((resolve, reject) =>
                pending.push({ request, resolve, reject }),
              ),
          });
          editor.load({
            PermissionDefaults: { EnableContentDownloading: false },
            EnableAllFolders: false,
            EnabledFolders: [],
            GroupPermissions: [
              {
                Role: "downloaders",
                Permissions: { EnableContentDownloading: true },
                LibraryMode: "Selected",
                Folders: ["deleted-library"],
              },
            ],
          });
          const roles = root.querySelector("#sso-preview-roles");
          const button = root.querySelector("#sso-preview-permissions");
          const output = root.querySelector(".sso-preview-output");
          roles.value = "downloaders";
          roles.dispatchEvent(new Event("input"));
          const response = (granted) => ({
            Admitted: true,
            Synchronize: true,
            Permissions: [
              {
                Key: "EnableContentDownloading",
                Name: "Downloads",
                Managed: true,
                Effective: granted,
                Current: false,
                Source: granted ? "Group: downloaders" : "Everyone",
              },
            ],
            Libraries: {
              All: false,
              Effective: granted ? ["deleted-library"] : [],
              Source: granted ? "Group: downloaders" : "Everyone",
            },
          });
          button.click();
          pending[0].resolve(response(true));
          await Promise.resolve();
          const initial = output.textContent;
          button.click();
          if (change === "remove")
            root.querySelector('[aria-label="Remove downloaders"]').click();
          if (change === "membership") {
            roles.value = "other-group";
            roles.dispatchEvent(new Event("input"));
          }
          if (change === "libraries") {
            root.querySelector('[aria-label="Edit downloaders"]').click();
            const mode = root.querySelector('[data-library-mode="true"]');
            mode.value = "Inherit";
            mode.dispatchEvent(new Event("change"));
          }
          const invalidated = output.childElementCount === 0;
          if (failure)
            pending[1].reject(new Error("stale failure must stay hidden"));
          else pending[1].resolve(response(true));
          await Promise.resolve();
          const staleHidden = output.childElementCount === 0;
          const staleErrorHidden = root.querySelector(
            ".sso-permission-preview [role=status]",
          ).hidden;
          const enabled = !button.disabled;
          button.click();
          const fresh = pending[2].request;
          const revoked = response(false);
          if (change === "libraries")
            revoked.Permissions = response(true).Permissions;
          pending[2].resolve(revoked);
          await Promise.resolve();
          results.push({
            change,
            failure,
            initial,
            invalidated,
            staleHidden,
            staleErrorHidden,
            enabled,
            changes,
            old: pending[1].request,
            fresh,
            text: output.textContent,
          });
          root.remove();
        }
      }
      return results;
    },
    [moduleUrl, helpersUrl],
  );
  for (const result of cases) {
    const label = `${result.change}, stale ${result.failure ? "error" : "success"}`;
    assert.match(result.initial, /Unavailable library.*deleted-library/, label);
    for (const key of [
      "invalidated",
      "staleHidden",
      "staleErrorHidden",
      "enabled",
    ])
      assert.equal(result[key], true, `${label}: ${key}`);
    assert.deepEqual(result.old.Roles, ["downloaders"], label);
    assert.equal(result.old.Configuration.GroupPermissions.length, 1, label);
    if (result.change === "remove") {
      assert.deepEqual(result.fresh.Configuration.GroupPermissions, [], label);
      assert.equal(
        result.fresh.Configuration.PermissionDefaults.EnableContentDownloading,
        false,
        label,
      );
    } else if (result.change === "membership") {
      assert.deepEqual(result.fresh.Roles, ["other-group"], label);
    } else {
      assert.equal(
        result.fresh.Configuration.GroupPermissions[0].LibraryMode,
        "Inherit",
        label,
      );
    }
    if (result.change !== "membership") assert.equal(result.changes, 1, label);
    assert.match(result.text, /No libraries/, label);
    assert.doesNotMatch(result.text, /deleted-library|stale failure/, label);
    assert.match(
      result.text,
      result.change === "libraries" ? /DownloadsOn/ : /DownloadsOff/,
      label,
    );
  }
}
