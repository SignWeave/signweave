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

test("cancel an order on the orders page: a TanStack mutation, then the list loads again", async ({ page }) => {
    // An order to cancel, placed through the checkout as above.
    await page.goto("/");
    await page.locator("[data-testid='restaurant-card'][data-restaurant-name=\"Mama Lina's\"]").click();
    await page.getByTestId("add-menu-item").first().click();
    await page.getByRole("button", { name: /^Checkout$/i }).click();
    await page.locator("input[name='paymentType'][value='card']").check();
    await page.getByLabel("Brand").selectOption("Visa");
    await page.getByTestId("card-last4").fill("4242");
    await page.getByTestId("place-order").click();
    await expect(page).toHaveURL(/\/orders\/[a-f0-9-]+/i);
    const id = page.url().split("/orders/")[1];

    // The orders page: the list is a query; cancelling is a mutation that invalidates the orders' keys.
    await page.getByRole("link", { name: "My Orders", exact: true }).click();
    const row = page.locator(`[data-testid='order-row'][data-order-id='${id}']`);
    await expect(row).toBeVisible();
    await row.getByTestId("cancel-order").click();

    // The page does not use the mutation's answer: the new status comes from the list loaded again.
    await expect(row.getByTestId("status-badge")).toContainText(/Cancelled/i);
    await expect(row.getByTestId("cancel-order")).toHaveCount(0);
});
