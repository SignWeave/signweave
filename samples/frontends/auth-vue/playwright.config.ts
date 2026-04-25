import { defineConfig, devices } from "@playwright/test";

export default defineConfig({
    testDir: "./e2e",
    timeout: 60_000,
    expect: { timeout: 10_000 },
    retries: 0,
    workers: 1,
    reporter: [["list"]],
    use: {
        baseURL: "http://localhost:5180",
        trace: "on-first-retry",
    },
    projects: [
        { name: "chromium", use: { ...devices["Desktop Chrome"] } },
    ],
    webServer: [
        {
            command: "dotnet run --project ../../SampleAuthBackend/SampleAuthBackend.csproj",
            url: "http://localhost:5081/healthz",
            reuseExistingServer: !process.env.CI,
            timeout: 120_000,
        },
        {
            command: "npm run dev",
            url: "http://localhost:5180",
            reuseExistingServer: !process.env.CI,
            timeout: 60_000,
        },
    ],
});
