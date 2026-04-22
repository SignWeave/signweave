import { defineConfig, devices } from "@playwright/test";

export default defineConfig({
    testDir: "./",
    testMatch: /.*\.spec\.ts/,
    // Blazor WASM cold-build can exceed Playwright's default 30s test timeout
    // before the server even comes up. 60s gives enough headroom.
    timeout: 60_000,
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
            // The 3-phase launch (restore --runtime browser-wasm + build + run --no-build)
            // is in start-blazor.{cmd,sh}; see those files for why it can't be a
            // simple `dotnet run`. The script picks the right one per OS.
            command: process.platform === "win32" ? "cmd /c .\\start-blazor.cmd" : "sh ./start-blazor.sh",
            url: "http://localhost:5176",
            reuseExistingServer: !process.env.CI,
            timeout: 120_000,
        },
    ],
});
