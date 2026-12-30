import { expect, test, type Page } from "@playwright/test";
import fs from "node:fs";
import path from "node:path";
import { mockAppRoutes } from "./fixtures";

type Scenario = {
  id: string;
  route: string;
  viewport: { width: number; height: number };
  readyHeading: RegExp;
  scrollSteps: number;
  wheelDeltaY: number;
  wheelDelayMs: number;
};

type RunMetrics = {
  run: number;
  scrollY: number;
  maxScrollable: number;
  rafCount: number;
  rafP50Ms: number;
  rafP95Ms: number;
  rafMaxGapMs: number;
  rafOver50msCount: number;
  longTaskCount: number;
  longTaskTotalMs: number;
  longTaskMaxMs: number;
};

type ScenarioSummary = {
  id: string;
  route: string;
  viewport: { width: number; height: number };
  median: Omit<RunMetrics, "run">;
  runs: RunMetrics[];
};

const RUNS_PER_SCENARIO = Math.max(1, Number(process.env.PERF_RUNS ?? "3"));
const CPU_THROTTLE_RATE = Math.max(1, Number(process.env.PERF_CPU_THROTTLE ?? "4"));
const CAPTURE_TRACE = process.env.PERF_TRACE === "1";

const RESULTS_DIR = path.resolve(process.cwd(), "perf-results");
const TRACES_DIR = path.join(RESULTS_DIR, "traces");

const SCENARIOS: Scenario[] = [
  {
    id: "home-desktop",
    route: "/",
    viewport: { width: 1440, height: 900 },
    readyHeading: /now showing/i,
    scrollSteps: 16,
    wheelDeltaY: 220,
    wheelDelayMs: 60,
  },
  {
    id: "home-mobile",
    route: "/",
    viewport: { width: 390, height: 844 },
    readyHeading: /now showing/i,
    scrollSteps: 18,
    wheelDeltaY: 240,
    wheelDelayMs: 60,
  },
  {
    id: "movies-desktop",
    route: "/movies",
    viewport: { width: 1440, height: 900 },
    readyHeading: /now showing/i,
    scrollSteps: 20,
    wheelDeltaY: 260,
    wheelDelayMs: 60,
  },
  {
    id: "movies-mobile",
    route: "/movies",
    viewport: { width: 390, height: 844 },
    readyHeading: /now showing/i,
    scrollSteps: 24,
    wheelDeltaY: 320,
    wheelDelayMs: 60,
  },
];

function percentile(values: number[], p: number): number {
  if (values.length === 0) return 0;
  const sorted = [...values].sort((a, b) => a - b);
  const idx = Math.min(sorted.length - 1, Math.ceil((p / 100) * sorted.length) - 1);
  return round2(sorted[Math.max(0, idx)]);
}

function median(values: number[]): number {
  if (values.length === 0) return 0;
  const sorted = [...values].sort((a, b) => a - b);
  const mid = Math.floor(sorted.length / 2);
  if (sorted.length % 2 === 1) return round2(sorted[mid]);
  return round2((sorted[mid - 1] + sorted[mid]) / 2);
}

function round2(n: number): number {
  return Math.round(n * 100) / 100;
}

async function waitForPageSettled(page: Page, readyHeading: RegExp): Promise<void> {
  await expect(page.getByRole("heading", { name: readyHeading }).first()).toBeVisible({
    timeout: 15_000,
  });
  await page.waitForTimeout(300);
}

async function startCollectors(page: Page): Promise<void> {
  await page.evaluate(() => {
    const state = {
      active: true,
      rafId: 0,
      lastTs: performance.now(),
      rafDeltas: [] as number[],
      longTasks: [] as number[],
      observer: null as PerformanceObserver | null,
    };

    try {
      const observer = new PerformanceObserver((list) => {
        for (const entry of list.getEntries()) {
          state.longTasks.push(entry.duration);
        }
      });
      observer.observe({ type: "longtask", buffered: false });
      state.observer = observer;
    } catch {
      // PerformanceObserver longtask unavailable in this environment.
    }

    const tick = (ts: number) => {
      if (!state.active) return;
      const dt = ts - state.lastTs;
      state.lastTs = ts;
      if (dt > 0) state.rafDeltas.push(dt);
      state.rafId = requestAnimationFrame(tick);
    };
    state.rafId = requestAnimationFrame(tick);

    (window as unknown as Record<string, unknown>).__perfTrial = state;
  });
}

async function stopCollectors(page: Page): Promise<{
  rafDeltas: number[];
  longTasks: number[];
  scrollY: number;
  maxScrollable: number;
}> {
  return page.evaluate(() => {
    const state = (
      window as unknown as Record<
        string,
        {
          active: boolean;
          rafId: number;
          rafDeltas: number[];
          longTasks: number[];
          observer: PerformanceObserver | null;
        }
      >
    ).__perfTrial;

    if (state) {
      state.active = false;
      cancelAnimationFrame(state.rafId);
      state.observer?.disconnect();
    }

    const maxScrollable = Math.max(
      0,
      document.documentElement.scrollHeight - window.innerHeight,
    );

    return {
      rafDeltas: state ? state.rafDeltas : [],
      longTasks: state ? state.longTasks : [],
      scrollY: Math.round(window.scrollY),
      maxScrollable: Math.round(maxScrollable),
    };
  });
}

const collectedSummaries: ScenarioSummary[] = [];

test.describe.configure({ mode: "serial" });

test.afterAll(() => {
  if (collectedSummaries.length === 0) return;
  fs.mkdirSync(RESULTS_DIR, { recursive: true });

  const report = {
    generatedAt: new Date().toISOString(),
    environment: {
      cpuThrottlingRate: CPU_THROTTLE_RATE,
      cpuThrottlingLabel:
        CPU_THROTTLE_RATE > 1
          ? `Emulated ${CPU_THROTTLE_RATE}x CPU throttling (Chromium CDP)`
          : "Unthrottled (1x)",
      runsPerScenario: RUNS_PER_SCENARIO,
      traceCaptured: CAPTURE_TRACE,
      note: "Local runtime-perf trial on production build via vite preview. Results are baseline diagnostics, not a CI pass/fail FPS gate.",
      limitations: [
        "rAF interval sampling measures main-thread callback pacing and is imperfect for compositor-only animations (e.g. transform/opacity running off the main thread).",
        "CPU throttling is Chromium CDP emulation in headless mode, not a physical low-end device.",
        "Poster/backdrop images and API responses are deterministically mocked locally to avoid backend/network variance.",
      ],
    },
    scenarios: collectedSummaries,
  };

  const jsonPath = path.join(RESULTS_DIR, "summary.json");
  fs.writeFileSync(jsonPath, JSON.stringify(report, null, 2), "utf-8");

  console.log("\n=== Ticketa Frontend Runtime Performance Summary ===");
  console.log(
    `Runs/scenario: ${RUNS_PER_SCENARIO} | CPU: ${report.environment.cpuThrottlingLabel} | Trace: ${CAPTURE_TRACE ? "ON" : "OFF"}`,
  );
  console.log(
    "Scenario          | ScrollY | rAF n | p50 ms | p95 ms | max ms | >50ms | LongTasks | LT total ms",
  );
  console.log(
    "------------------|---------|-------|--------|--------|--------|-------|-----------|------------",
  );
  for (const s of collectedSummaries) {
    const m = s.median;
    console.log(
      `${s.id.padEnd(17)} | ${String(m.scrollY).padStart(7)} | ${String(m.rafCount).padStart(5)} | ${String(m.rafP50Ms).padStart(6)} | ${String(m.rafP95Ms).padStart(6)} | ${String(m.rafMaxGapMs).padStart(6)} | ${String(m.rafOver50msCount).padStart(5)} | ${String(m.longTaskCount).padStart(9)} | ${String(m.longTaskTotalMs).padStart(11)}`,
    );
  }
  console.log(
    `Limitations: rAF sampling does not fully capture compositor-only animations; headless CDP throttling is emulated.\nJSON report: ${jsonPath}\n`,
  );
});

for (const scenario of SCENARIOS) {
  test(`perf trial: ${scenario.id}`, async ({ browser }) => {
    const runs: RunMetrics[] = [];

    for (let run = 1; run <= RUNS_PER_SCENARIO; run++) {
      const context = await browser.newContext({ viewport: scenario.viewport });
      const page = await context.newPage();
      const pageErrors: string[] = [];
      const stripeRequests: string[] = [];

      page.on("pageerror", (err) => {
        pageErrors.push(err.message);
      });
      page.on("request", (req) => {
        if (req.url().includes("js.stripe.com")) {
          stripeRequests.push(req.url());
        }
      });

      const cdp = await context.newCDPSession(page);
      if (CPU_THROTTLE_RATE > 1) {
        await cdp.send("Emulation.setCPUThrottlingRate", {
          rate: CPU_THROTTLE_RATE,
        });
      }

      await mockAppRoutes(page);
      await page.goto(scenario.route, { waitUntil: "domcontentloaded" });
      await waitForPageSettled(page, scenario.readyHeading);

      const traceEvents: unknown[] = [];
      const shouldTraceThisRun = CAPTURE_TRACE && run === RUNS_PER_SCENARIO;
      if (shouldTraceThisRun) {
        fs.mkdirSync(TRACES_DIR, { recursive: true });
        cdp.on("Tracing.dataCollected", (event) => {
          traceEvents.push(...event.value);
        });
        await cdp.send("Tracing.start", {
          categories:
            "devtools.timeline,disabled-by-default-devtools.timeline,v8.execute,blink.user_timing",
        });
      }

      await startCollectors(page);
      await page.mouse.move(
        Math.floor(scenario.viewport.width / 2),
        Math.floor(scenario.viewport.height / 2),
      );

      for (let i = 0; i < scenario.scrollSteps; i++) {
        await page.mouse.wheel(0, scenario.wheelDeltaY);
        await page.waitForTimeout(scenario.wheelDelayMs);
      }

      // Let trailing frame callbacks and animations finish inside the window.
      await page.waitForTimeout(250);
      const raw = await stopCollectors(page);

      if (shouldTraceThisRun) {
        const traceDone = new Promise<void>((resolve) => {
          cdp.once("Tracing.tracingComplete", () => resolve());
        });
        await cdp.send("Tracing.end");
        await traceDone;
        fs.writeFileSync(
          path.join(TRACES_DIR, `${scenario.id}.trace.json`),
          JSON.stringify({ traceEvents }),
          "utf-8",
        );
      }

      await context.close();

      expect(pageErrors, `JS runtime errors in ${scenario.id} run ${run}`).toEqual([]);
      expect(
        stripeRequests,
        `Unexpected Stripe script request in ${scenario.id} run ${run}`,
      ).toEqual([]);
      expect(
        raw.scrollY,
        `Expected scroll to occur in ${scenario.id} run ${run}`,
      ).toBeGreaterThan(0);
      expect(
        raw.rafDeltas.length,
        `Expected rAF samples in ${scenario.id} run ${run}`,
      ).toBeGreaterThan(5);

      const longTaskTotalMs = round2(raw.longTasks.reduce((sum, d) => sum + d, 0));
      const longTaskMaxMs =
        raw.longTasks.length > 0 ? round2(Math.max(...raw.longTasks)) : 0;

      runs.push({
        run,
        scrollY: raw.scrollY,
        maxScrollable: raw.maxScrollable,
        rafCount: raw.rafDeltas.length,
        rafP50Ms: percentile(raw.rafDeltas, 50),
        rafP95Ms: percentile(raw.rafDeltas, 95),
        rafMaxGapMs: raw.rafDeltas.length > 0 ? round2(Math.max(...raw.rafDeltas)) : 0,
        rafOver50msCount: raw.rafDeltas.filter((d) => d > 50).length,
        longTaskCount: raw.longTasks.length,
        longTaskTotalMs,
        longTaskMaxMs,
      });
    }

    collectedSummaries.push({
      id: scenario.id,
      route: scenario.route,
      viewport: scenario.viewport,
      median: {
        scrollY: median(runs.map((r) => r.scrollY)),
        maxScrollable: median(runs.map((r) => r.maxScrollable)),
        rafCount: median(runs.map((r) => r.rafCount)),
        rafP50Ms: median(runs.map((r) => r.rafP50Ms)),
        rafP95Ms: median(runs.map((r) => r.rafP95Ms)),
        rafMaxGapMs: median(runs.map((r) => r.rafMaxGapMs)),
        rafOver50msCount: median(runs.map((r) => r.rafOver50msCount)),
        longTaskCount: median(runs.map((r) => r.longTaskCount)),
        longTaskTotalMs: median(runs.map((r) => r.longTaskTotalMs)),
        longTaskMaxMs: median(runs.map((r) => r.longTaskMaxMs)),
      },
      runs,
    });
  });
}
