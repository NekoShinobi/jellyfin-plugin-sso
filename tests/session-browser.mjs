import assert from "node:assert/strict";

// Observe before login: completion immediately returns to the web client.
export function observeSession(page) {
  const sockets = [];
  const capabilities = [];
  page.on("websocket", (socket) => sockets.push(socket));
  page.on("response", (response) => {
    if (
      new URL(response.url()).pathname
        .toLowerCase()
        .includes("/sessions/capabilities")
    )
      capabilities.push(response);
  });
  return async (login, api, label) => {
    await page.waitForFunction(() => globalThis.ApiClient?.deviceId());
    const device = await page.evaluate(() => ApiClient.deviceId());
    assert.equal(
      device,
      login.SessionInfo.DeviceId,
      `${label}: login and web device`,
    );
    const matchesSocket = (socket) => {
      const query = new URL(socket.url()).searchParams;
      // Modern SDK uses ApiKey alone; the host resolves its bound device/session.
      // Legacy web additionally supplies deviceId.
      const token = query.get("ApiKey") ?? query.get("api_key");
      return (
        token === login.AccessToken &&
        (!query.has("deviceId") || query.get("deviceId") === device)
      );
    };
    const matchesCapabilities = (response) =>
      response.ok() &&
      Object.entries(response.request().headers()).some(
        ([key, value]) =>
          /authorization|x-emby-token/i.test(key) &&
          value.includes(login.AccessToken),
      );
    let session;
    for (let attempt = 0; attempt < 80; attempt++) {
      session = (await api("/Sessions")).find(
        (s) => s.Id === login.SessionInfo.Id,
      );
      if (
        session?.Capabilities?.SupportsMediaControl &&
        sockets.some(matchesSocket) &&
        capabilities.some(matchesCapabilities)
      )
        break;
      await new Promise((resolve) => setTimeout(resolve, 250));
    }
    assert.ok(
      session?.Capabilities?.SupportsMediaControl,
      `${label}: login session received web capabilities`,
    );
    assert.equal(session.DeviceId, device, `${label}: active session device`);
    assert.equal(
      session.UserId,
      login.User.Id,
      `${label}: active session user`,
    );
    assert.ok(
      capabilities.some(matchesCapabilities),
      `${label}: capability registration succeeded`,
    );
    // Never print socket URLs or tokens in assertion diagnostics.
    assert.ok(
      sockets.some(matchesSocket),
      `${label}: WebSocket authenticates the login session`,
    );
  };
}

export async function passwordSessionCheck(browser, state, api) {
  const context = await browser.newContext({ ignoreHTTPSErrors: true });
  try {
    const page = await context.newPage();
    const check = observeSession(page);
    await page.goto(state.base + "/web/");
    await page.locator("#txtManualName").fill("local-admin");
    await page.locator("#txtManualPassword").fill(state.password);
    const authentication = page.waitForResponse((r) =>
      new URL(r.url()).pathname
        .toLowerCase()
        .endsWith("/users/authenticatebyname"),
    );
    await page.getByRole("button", { name: "Sign In", exact: true }).click();
    const response = await authentication;
    assert.equal(response.status(), 200);
    await check(await response.json(), api, "Password");
  } finally {
    await context.close();
  }
}
