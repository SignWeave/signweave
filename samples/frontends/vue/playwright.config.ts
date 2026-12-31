import { defineConfig, devices } from "@playwright/test";

export default defineConfig({
    testDir: "./e2e",
    timeout: 30_000,
    expect: { timeout: 10_000 },
    retries: 0,
    workers: 1,
    reporter: [["list"]],
    use: {
        baseURL: "http://localhost:5174",
        trace: "on-first-retry",
    },
    projects: [
        { name: "chromium", use: { ...devices["Desktop Chrome"] } },
    ],
    webServer: [
        {
            command: "dotnet run --project ../../SampleBackend/SampleBackend.csproj",
            // An order keeps its status for the whole test, however slow the page is.
            env: { OrderLifecycle__StepDelay: "00:05:00" },
            url: "http://localhost:5080/healthz",
            reuseExistingServer: !process.env.CI,
            timeout: 120_000,
        },
        {
            command: "npm run dev",
            url: "http://localhost:5174",
            reuseExistingServer: !process.env.CI,
            timeout: 60_000,
        },
    ],
});
