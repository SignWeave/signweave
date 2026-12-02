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
    await expect(page.getByTestId("cart-count")).toHaveText("1");

    // Navigate to checkout (cart widget renders a button, not a link)
    await page.getByRole("button", { name: /^Checkout$/i }).click();

    // Card payment
    await page.locator("input[name='paymentType'][value='card']").check();
    await page.getByLabel("Brand").selectOption("Visa");
    await page.getByTestId("card-last4").fill("4242");

    // Place order
    await page.getByTestId("place-order").click();

    // Order tracking
    await expect(page).toHaveURL(/\/orders\/[a-f0-9-]+/i);
    await expect(page.getByTestId("status-badge")).toContainText(/Placed/i);

    // The status as server-sent events, on the URL the client gives for the streaming operation.
    await expect(page.getByTestId("status-events")).toContainText(/placed/);
});

test("the report link is the URL the client gives, and downloads the file", async ({ page }) => {
    await page.goto("/");
    const link = page.getByTestId("report-link");
    await expect(link).toHaveAttribute("href", "/files/report");

    const download = page.waitForEvent("download");
    await link.click();
    expect((await download).suggestedFilename()).toBe("report.csv");
});
