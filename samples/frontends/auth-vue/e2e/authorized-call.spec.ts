import { test, expect } from "@playwright/test";

// The generated client calls POST /auth/login and GET /notifications through the adapter SignWeave
// ships (`createHttpAdapter`) inside the one client that src/main.ts creates, whose
// `accessTokenFactory` adds the bearer token and whose `onUnauthorized` ends the session.

test.beforeEach(async ({ page }) => {
    await page.goto("/");
    await page.evaluate(() => localStorage.clear());
});

test("auth-vue: after signing in, the generated client calls the authorized endpoint with the token", async ({ page }) => {
    await page.goto("/");
    await expect(page).toHaveURL(/#\/login/);

    // The token the backend issues …
    const login = page.waitForResponse((r) => new URL(r.url()).pathname === "/auth/login");
    // … is the one the adapter sends with the generated client's request.
    const list = page.waitForResponse(
        (r) => new URL(r.url()).pathname === "/notifications" && r.request().method() === "GET",
    );

    await page.fill('[data-testid="username"]', "demo");
    await page.fill('[data-testid="password"]', "demo");
    await page.click('[data-testid="login-submit"]');

    const { token } = (await (await login).json()) as { token: string };
    expect(token).toBeTruthy();

    const response = await list;
    expect(await response.request().headerValue("authorization")).toBe(`Bearer ${token}`);
    expect(response.status()).toBe(200);
    expect(Array.isArray(await response.json())).toBe(true);

    // The 200 arm is what the page shows: the list, and no error.
    await expect(page).toHaveURL(/#\/inbox/);
    await expect(page.locator('[data-testid="notifications"]')).toBeVisible();
    await expect(page.locator('[data-testid="app-error"]')).toHaveCount(0);
});

test("auth-vue: a wrong password is the sign-in's 401 arm: the page says so and stays", async ({ page }) => {
    await page.goto("/");
    await expect(page).toHaveURL(/#\/login/);

    const login = page.waitForResponse((r) => new URL(r.url()).pathname === "/auth/login");
    await page.fill('[data-testid="username"]', "demo");
    await page.fill('[data-testid="password"]', "wrong");
    await page.click('[data-testid="login-submit"]');

    expect((await login).status()).toBe(401);
    // The sign-in is anonymous: its 401 reaches the page, onUnauthorized does not end a session.
    await expect(page.locator('[data-testid="login-error"]')).toHaveText("Wrong user name or password.");
    await expect(page).toHaveURL(/#\/login/);
    expect(await page.evaluate(() => localStorage.getItem("auth-demo-token"))).toBeNull();
});

test("auth-vue: a token the backend refuses is a 401 arm, and the page goes back to the login", async ({ page }) => {
    await page.evaluate(() => localStorage.setItem("auth-demo-token", "not-a-token"));

    const list = page.waitForResponse(
        (r) => new URL(r.url()).pathname === "/notifications" && r.request().method() === "GET",
    );
    // The store reads the token when the app starts.
    await page.reload();
    await page.goto("/#/inbox");

    const response = await list;
    expect(await response.request().headerValue("authorization")).toBe("Bearer not-a-token");
    expect(response.status()).toBe(401);
    // onUnauthorized of the client (src/main.ts) ended the session and went to the login.
    await expect(page).toHaveURL(/#\/login/);
    expect(await page.evaluate(() => localStorage.getItem("auth-demo-token"))).toBeNull();
    // It marked the 401 as handled, so the inbox, once its load has finished, reported no error for
    // it to App.vue, which stays on the login page: with false instead of handled, it says HTTP 401.
    await expect(page.locator('[data-testid="app"]')).toHaveAttribute("data-loads-finished", "1");
    await expect(page.locator('[data-testid="app-error"]')).toHaveCount(0);
});
