import { defineConfig, devices } from "@playwright/test";

export default defineConfig({
    testDir: "./",
    testMatch: /.*\.spec\.ts/,
    timeout: 30_000,
    expect: { timeout: 10_000 },
    retries: 0,
    workers: 1,
    reporter: [["list"]],
    use: {
        baseURL: "http://localhost:5176",
        trace: "on-first-retry",
    },
    projects: [
        { name: "chromium", use: { ...devices["Desktop Chrome"] } },
    ],
    webServer: [
        {
            command: "dotnet run --project ../../../SampleBackend/SampleBackend.csproj",
            url: "http://localhost:5080/healthz",
            reuseExistingServer: !process.env.CI,
            timeout: 120_000,
        },
        {
            command: "dotnet run --project ../SampleBackend.Blazor.csproj",
            url: "http://localhost:5176",
            reuseExistingServer: !process.env.CI,
            timeout: 120_000,
        },
    ],
});
