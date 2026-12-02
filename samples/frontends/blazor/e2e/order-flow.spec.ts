import { test, expect } from "@playwright/test";

test("place a card order and land on order tracking", async ({ page }) => {
    await page.goto("/");

    // Restaurants screen
    await expect(page.getByText("Mama Lina's")).toBeVisible();
    await expect(page.getByText("Tokyo Ramen")).toBeVisible();

    // Restaurant details
    await page.locator("[data-testid='restaurant-card'][data-restaurant-name=\"Mama Lina's\"]").click();
    await expect(page.getByText("Pizza Margherita")).toBeVisible();

    // Add first item
    await page.getByTestId("add-menu-item").first().click();
    await expect(page.getByTestId("cart-count")).toContainText("1");

    // Navigate to checkout (cart bar/widget renders a button, not a link)
    await page.getByRole("button", { name: /^Checkout$/i }).click();

    // Address fields — explicit fill for robustness across frontends
    // (some prefill the address from the cart's restaurant; this works either way).
    await page.locator("#line1").fill("Mehringdamm 42");
    await page.locator("#city").fill("Berlin");
    await page.locator("#postal").fill("10961");

    // Card payment
    await page.locator("input[name='paymentType'][value='card']").check();
    await page.getByLabel("Brand").selectOption("Visa");
    await page.getByTestId("card-last4").fill("4242");

    // Place order
    await page.getByTestId("place-order").click();

    // Order tracking
    await expect(page).toHaveURL(/\/orders\/[a-f0-9-]+/i);
    await expect(page.getByTestId("status-badge")).toContainText(/Placed/i);
});

test("the report link is the URL the client gives, and downloads the file", async ({ page }) => {
    await page.goto("/");
    const link = page.getByTestId("report-link");
    // Absolute, on the client's BaseAddress: the backend's origin.
    await expect(link).toHaveAttribute("href", "http://localhost:5080/files/report");

    const download = page.waitForEvent("download");
    await link.click();
    expect((await download).suggestedFilename()).toBe("report.csv");
});
