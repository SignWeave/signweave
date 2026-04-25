import { test, expect } from "@playwright/test";

test("auth-vue: login → inbox → push notification → expire → re-login", async ({ page }) => {
    // Start with a clean slate (no leftover token from a previous test).
    await page.goto("/");
    await page.evaluate(() => localStorage.clear());

    // 1. Visit root → router redirects to /#/login (requiresAuth on /inbox).
    await page.goto("/");
    await expect(page).toHaveURL(/#\/login/);

    // 2. Login.
    await page.fill('[data-testid="username"]', "demo");
    await page.fill('[data-testid="password"]', "demo");
    await page.click('[data-testid="login-submit"]');
    await expect(page).toHaveURL(/#\/inbox/);

    // 3. Wait for the publisher to push at least one notification (15s interval).
    await expect(page.locator('[data-testid="notification-item"]').first()).toBeVisible({
        timeout: 25_000,
    });

    // 4. Expire the token → router redirects back to /login.
    await page.click('[data-testid="expire-token"]');
    await expect(page).toHaveURL(/#\/login/);

    // 5. Re-login → inbox loads again.
    await page.fill('[data-testid="username"]', "demo");
    await page.fill('[data-testid="password"]', "demo");
    await page.click('[data-testid="login-submit"]');
    await expect(page).toHaveURL(/#\/inbox/);
});
