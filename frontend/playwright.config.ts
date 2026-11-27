import { defineConfig, devices } from "@playwright/test";

/**
 * End-to-end tests run against a real stack (API + PostgreSQL + workers + frontend):
 *   local:  docker compose up, or `dotnet run` + `npm run dev`
 *   CI:     see .github/workflows/e2e.yml
 * The demo password comes from the environment (never committed).
 */
export default defineConfig({
  testDir: "./tests/e2e",
  timeout: 120_000,
  globalTimeout: 15 * 60_000,
  expect: { timeout: 20_000 },
  fullyParallel: false,
  workers: 1,
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [["github"], ["html", { open: "never" }]] : [["list"]],
  use: {
    baseURL: process.env.E2E_BASE_URL ?? "http://localhost:5173",
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
    launchOptions: { args: ["--use-angle=swiftshader", "--enable-unsafe-swiftshader", "--ignore-gpu-blocklist"] },
  },
  projects: [{ name: "chromium", use: { ...devices["Desktop Chrome"], viewport: { width: 1440, height: 900 } } }],
});
