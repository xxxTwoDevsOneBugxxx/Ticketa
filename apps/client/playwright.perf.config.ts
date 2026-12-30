import { chromium, defineConfig } from "@playwright/test";
import fs from "node:fs";

const PORT = 4173;
const HOST = "127.0.0.1";
const channel =
  process.env.PERF_CHANNEL ||
  (fs.existsSync(chromium.executablePath()) ? undefined : "chrome");

export default defineConfig({
  testDir: "./perf",
  testMatch: "**/*.spec.ts",
  fullyParallel: false,
  workers: 1,
  retries: 0,
  timeout: 120_000,
  outputDir: "./perf-results/playwright-output",
  reporter: [["list"]],
  use: {
    baseURL: `http://${HOST}:${PORT}`,
    browserName: "chromium",
    channel,
    headless: true,
  },
  webServer: {
    // Production build + vite preview (never vite dev).
    command: `npm run build && npm run preview -- --host ${HOST} --port ${PORT} --strictPort`,
    url: `http://${HOST}:${PORT}`,
    reuseExistingServer: false,
    timeout: 120_000,
  },
});
