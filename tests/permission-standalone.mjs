// node tests/permission-standalone.mjs /tmp/sso-browser [chromium-executable]
import assert from "node:assert/strict";
import { createServer } from "node:http";
import { readFile } from "node:fs/promises";
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { previewRaceChecks } from "./preview-races.mjs";
import { unavailableUserPreviewChecks } from "./preview-unavailable.mjs";
const { chromium } = await import(
  pathToFileURL(resolve(process.argv[2], "node_modules/playwright/index.mjs"))
);
const modules = new Map([
  [
    "/SSO-Auth.permissions.js",
    await readFile(
      new URL("../SSO-Auth/Config/permissions.js", import.meta.url),
    ),
  ],
  [
    "/SSO-Auth.js",
    await readFile(new URL("../SSO-Auth/Config/config.js", import.meta.url)),
  ],
]);
const server = createServer((request, response) => {
  const blob = request.url === "/?modules=blob";
  response.setHeader(
    "Content-Security-Policy",
    `default-src 'none'; script-src 'self'${blob ? " blob:" : ""}; connect-src 'self'; style-src 'self'; frame-ancestors 'none'`,
  );
  response.setHeader("Cross-Origin-Embedder-Policy", "require-corp");
  response.setHeader("Cross-Origin-Opener-Policy", "same-origin");
  response.setHeader("Cross-Origin-Resource-Policy", "same-origin");
  response.setHeader("X-Frame-Options", "DENY");
  if (request.url === "/" || blob) {
    response.setHeader("Content-Type", "text/html");
    response.end(
      "<!doctype html><html><head><title>Permission tests</title></head><body></body></html>",
    );
  } else if (modules.has(request.url)) {
    response.setHeader("Content-Type", "text/javascript");
    response.end(modules.get(request.url));
  } else {
    response.writeHead(404).end();
  }
});
await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
let browser;
try {
  browser = await chromium.launch({
    headless: true,
    ...(process.argv[3] ? { executablePath: process.argv[3] } : {}),
  });
  for (const mode of ["same-origin", "blob"]) {
    const page = await browser.newPage();
    const errors = [];
    page.on("pageerror", (error) => errors.push(error));
    await page.addInitScript(() => {
      globalThis.cspViolations = [];
      document.addEventListener("securitypolicyviolation", (event) =>
        globalThis.cspViolations.push(event.violatedDirective),
      );
    });
    const base = `http://127.0.0.1:${server.address().port}`;
    await page.goto(base + (mode === "blob" ? "/?modules=blob" : "/"));
    assert.equal(await page.evaluate(() => crossOriginIsolated), true);
    if (mode === "same-origin") {
      await unavailableUserPreviewChecks(
        page,
        base + "/SSO-Auth.permissions.js",
      );
      await previewRaceChecks(page, base + "/SSO-Auth.permissions.js");
    } else {
      const urls = await page.evaluate(async () =>
        Promise.all(
          ["SSO-Auth.permissions.js", "SSO-Auth.js"].map(async (name) =>
            URL.createObjectURL(
              new Blob([await (await fetch("/" + name)).text()], {
                type: "text/javascript",
              }),
            ),
          ),
        ),
      );
      try {
        await previewRaceChecks(page, ...urls);
      } finally {
        await page.evaluate(
          (urls) => urls.forEach((url) => URL.revokeObjectURL(url)),
          urls,
        );
      }
    }
    assert.deepEqual(await page.evaluate(() => globalThis.cspViolations), []);
    assert.equal(await page.locator("iframe").count(), 0);
    if (errors.length) throw new AggregateError(errors, "Browser errors");
    await page.close();
    console.log(
      `Permissions: six pending-preview cases passed with ${mode} modules, CSP, COEP/COOP, and frame denial`,
    );
  }
} finally {
  await browser?.close();
  await new Promise((resolve) => server.close(resolve));
}
