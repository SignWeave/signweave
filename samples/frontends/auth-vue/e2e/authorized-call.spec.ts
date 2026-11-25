import { test, expect } from "@playwright/test";

// The generated client calls GET /notifications through the adapter SignWeave ships
// (`createHttpAdapter`) inside the client that src/main.ts creates, whose `accessTokenFactory` adds the bearer token.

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
    await expect(page.locator('[data-testid="inbox-error"]')).toHaveCount(0);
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
    await expect(page).toHaveURL(/#\/login/);
});
