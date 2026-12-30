import type { Page } from "@playwright/test";
import type { PagedResultDto } from "../src/types/api";
import type { MostPopularMovies, Movie } from "../src/types/movie";

const GENRES = ["Action", "Sci-Fi", "Drama", "Thriller", "Comedy", "Adventure"];

const POSTER_SVG = Buffer.from(
  `<svg xmlns="http://www.w3.org/2000/svg" width="500" height="750" viewBox="0 0 500 750">` +
    `<defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1">` +
    `<stop offset="0%" stop-color="#1f2937"/><stop offset="100%" stop-color="#ea580c"/>` +
    `</linearGradient></defs>` +
    `<rect width="500" height="750" fill="url(#g)"/>` +
    `<circle cx="250" cy="340" r="110" fill="#ffffff" fill-opacity="0.14"/>` +
    `</svg>`,
  "utf-8",
);

const BACKDROP_SVG = Buffer.from(
  `<svg xmlns="http://www.w3.org/2000/svg" width="1280" height="720" viewBox="0 0 1280 720">` +
    `<defs><linearGradient id="b" x1="0" y1="0" x2="1" y2="0.8">` +
    `<stop offset="0%" stop-color="#09090b"/><stop offset="55%" stop-color="#1e293b"/>` +
    `<stop offset="100%" stop-color="#9a3412"/></linearGradient></defs>` +
    `<rect width="1280" height="720" fill="url(#b)"/>` +
    `</svg>`,
  "utf-8",
);

function buildMovie(index: number, prefix: string): Movie {
  const g1 = GENRES[index % GENRES.length];
  const g2 = GENRES[(index + 2) % GENRES.length];
  return {
    id: `${prefix}-${index + 1}`,
    title: `${prefix === "soon" ? "Upcoming" : "Feature"} Film ${index + 1}`,
    posterPath: `/${prefix}-poster-${index + 1}.svg`,
    backdropPath: `/${prefix}-backdrop-${index + 1}.svg`,
    voteAverage: Number((6.2 + (index % 35) * 0.1).toFixed(1)),
    runtime: 95 + (index % 55),
    overview:
      "Deterministic mock movie overview used solely for local frontend scroll performance measurements.",
    language: "en",
    genres: [g1, g2],
    releaseDate: `2026-${String((index % 12) + 1).padStart(2, "0")}-15`,
  };
}

export const NOW_PLAYING_MOVIES: Movie[] = Array.from({ length: 60 }, (_, i) =>
  buildMovie(i, "now"),
);

export const COMING_SOON_MOVIES: Movie[] = Array.from({ length: 12 }, (_, i) =>
  buildMovie(i, "soon"),
);

export const TOP_BOOKED_MOVIES: MostPopularMovies[] = NOW_PLAYING_MOVIES.slice(
  0,
  5,
).map((m, i) => ({
  id: m.id,
  title: m.title,
  posterPath: m.posterPath ?? undefined,
  backdropPath: m.backdropPath ?? undefined,
  overview: m.overview,
  voteAverage: m.voteAverage,
  totalRevenue: 1_200_000 - i * 150_000,
  runtime: m.runtime,
  genres: m.genres,
}));

function buildPagedMovies(page: number, pageSize: number): PagedResultDto<Movie> {
  const start = (page - 1) * pageSize;
  const items = NOW_PLAYING_MOVIES.slice(start, start + pageSize);
  return {
    items,
    page,
    pageSize,
    totalCount: NOW_PLAYING_MOVIES.length,
    hasMore: start + pageSize < NOW_PLAYING_MOVIES.length,
  };
}

export async function mockAppRoutes(page: Page): Promise<void> {
  await page.route("**/*", async (route) => {
    const req = route.request();
    const url = new URL(req.url());
    const resourceType = req.resourceType();

    // Stub external images locally so measurements do not depend on network latency.
    if (url.hostname === "image.tmdb.org") {
      const isBackdrop = url.pathname.includes("backdrop");
      await route.fulfill({
        status: 200,
        contentType: "image/svg+xml",
        body: isBackdrop ? BACKDROP_SVG : POSTER_SVG,
      });
      return;
    }

    // Block third-party auth/analytics scripts during offline perf trial.
    if (
      url.hostname === "accounts.google.com" ||
      url.hostname === "va.vercel-scripts.com" ||
      url.pathname.startsWith("/_vercel/")
    ) {
      await route.fulfill({ status: 204, body: "" });
      return;
    }

    // Distinguish API XHR/fetch requests from SPA document navigation to /movies.
    if (resourceType === "xhr" || resourceType === "fetch") {
      if (url.pathname.endsWith("/auth/refresh")) {
        await route.fulfill({
          status: 401,
          contentType: "application/json",
          body: JSON.stringify({ message: "Not authenticated" }),
        });
        return;
      }

      if (url.pathname.endsWith("/movies/top-booked")) {
        await route.fulfill({
          status: 200,
          contentType: "application/json",
          body: JSON.stringify(TOP_BOOKED_MOVIES),
        });
        return;
      }

      if (url.pathname.endsWith("/movies/coming-soon")) {
        await route.fulfill({
          status: 200,
          contentType: "application/json",
          body: JSON.stringify(COMING_SOON_MOVIES),
        });
        return;
      }

      if (url.pathname.endsWith("/movies")) {
        const pageNum = Math.max(1, Number(url.searchParams.get("page") ?? "1"));
        const pageSize = Math.max(1, Number(url.searchParams.get("pageSize") ?? "30"));
        await route.fulfill({
          status: 200,
          contentType: "application/json",
          body: JSON.stringify(buildPagedMovies(pageNum, pageSize)),
        });
        return;
      }
    }

    await route.continue();
  });
}
