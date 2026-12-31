import { defineConfig, devices } from "@playwright/test";

export default defineConfig({
    testDir: "./",
    testMatch: /.*\.spec\.ts/,
    // Blazor WASM cold-build can exceed Playwright's default 30s test timeout
    // before the server even comes up. 60s gives enough headroom.
    timeout: 60_000,
    expect: { timeout: 10_000 },
    // Re-run flaky *tests* on CI. NOTE: this does NOT cover webServer startup
    // (Playwright never retries webServer launch) -- the browser-wasm launch
    // flake is handled by the bounded retry inside start-blazor.sh. This only
    // absorbs an occasional flaky assertion once the app is up.
    retries: process.env.CI ? 2 : 0,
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
            // An order keeps its status for the whole test, however slow the page is.
            env: { OrderLifecycle__StepDelay: "00:05:00" },
            url: "http://localhost:5080/healthz",
            reuseExistingServer: !process.env.CI,
            timeout: 120_000,
            // Surface backend output so a startup failure is diagnosable in CI
            // (Playwright ignores webServer stdout/stderr by default).
            stdout: "pipe",
            stderr: "pipe",
        },
        {
            // The 3-phase launch (restore --runtime browser-wasm + build + run --no-build)
            // is in start-blazor.{cmd,sh}; see those files for why it can't be a
            // simple `dotnet run`. The script picks the right one per OS.
            command: process.platform === "win32" ? "cmd /c .\\start-blazor.cmd" : "sh ./start-blazor.sh",
            url: "http://localhost:5176",
            reuseExistingServer: !process.env.CI,
            // The launch retries the browser-wasm restore/build on transient
            // failures, so allow extra headroom over a single cold build.
            timeout: 180_000,
            // Pipe the launch script's output through so the failing phase
            // (restore vs build vs run) is visible in the job log -- Playwright
            // otherwise suppresses it, which is why past failures were opaque.
            stdout: "pipe",
            stderr: "pipe",
        },
    ],
});
