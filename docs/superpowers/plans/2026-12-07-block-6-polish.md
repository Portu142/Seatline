# Block 6 — Polish Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make Seatline look and behave like a finished product: fix every audit finding, add the box office Sales
view, seed a cinema that looks in use, reach Lighthouse ≥ 90, add a Playwright E2E test in CI and a showcase README.

**Architecture:** API changes stay inside the existing feature folders (`Data/` seeding, a new `Sales/` query +
controller next to `Door/`). Web changes reuse the existing pages, i18n and TanStack Query patterns; a new
top-level `e2e/` package (own `package.json`) holds Playwright tests, the screenshot/GIF script and the Lighthouse
script, so the web app's dependencies stay unchanged.

**Tech Stack:** .NET 10, EF Core 10 + Npgsql, SignalR, xUnit v3 + Testcontainers; React 19, TypeScript, Vite,
Tailwind 4, TanStack Query, Vitest; Playwright (Chromium); nginx; GitHub Actions.

**Spec:** `docs/superpowers/specs/2026-12-07-block-6-polish-design.md` (audit numbering 1–16 is used below).

## Global Constraints

- No deployment and no external accounts (Render, Neon, Vercel, Stripe); payments stay simulated in the demo.
- No push to GitHub; merge only when Portu asks.
- Palette (paper/ink, yellow accent), Archivo type and logo stay; no new visual identity, no gradients, no
  gratuitous animation, no card-everything.
- No third-party film art, stock photos or real film titles.
- Never weaken tests or the double-booking / one-time-acceptance guarantees.
- Every new UI string exists in `web/src/i18n/en.ts` and `es.ts` (`es` is typed against `en`).
- Accessibility stays at 100: keyboard, visible focus, labels, `prefers-reduced-motion` respected.
- Code, docs and commits in English, Conventional Commits, no attribution trailers. New files mode 100644.
- Docker builds on this machine need `--network host`; WSL file edits go through the shell.
- Lighthouse pass criterion: every category (performance, accessibility, best practices, SEO) ≥ 90 on home, login
  and a screening page, mobile and desktop (six runs), against the production web container.
- Commands: API tests `cd api && dotnet test`; format `cd api && dotnet format --verify-no-changes`; web
  `cd web && npm test && npm run lint && npm run format:check && npm run build`.

## Review Focus

1. A local database that already has real purchases, live holds or admin-made screenings: the sales seeder must
   leave those screenings alone and never double-book (test in Task 2).
2. A seeded week that crosses a daylight-saving change: past-day screenings land at the same Madrid wall-clock
   slots (test in Task 1).
3. A Sales day with no screenings, or with a cancelled screening: an empty state, cancelled screenings excluded
   from totals (tests in Tasks 3 and 9).
4. Long admin-created titles with no poster at 375 px: billboard rows, screening header and admin rows wrap without
   horizontal overflow (Playwright check in Task 11).
5. A ticket whose screening is in progress shows "Valid", and turns "Not used" only after the screening ends
   (test in Task 8).

---

### Task 1: Catalog seeding — past week, posters, demo account names (audit 1, 14)

**Files:**
- Modify: `api/src/Seatline.Api/Data/DemoCatalogSeeder.cs`
- Modify: `api/src/Seatline.Api/Data/DatabaseInitializer.cs` (demo account names)
- Modify: `api/src/Seatline.Api/Controllers/AdminMoviesController.cs:87` (poster URL validation)
- Test: `api/tests/Seatline.Api.Tests/DemoCatalogSeederTests.cs` (create if absent; extend if present)

**Interfaces:**
- Produces: `DemoCatalogSeeder.DaysBack = 7`; `DemoCatalogSeeder.PosterPath(string title) -> string?` returning
  `/posters/<slug>.svg` for the six seeded titles (slugs: `lighthouse-cartographer`, `midnight-tram`,
  `saffron-and-static`, `glass-orchard`, `paper-moons`, `orbit-quiet-hour`), else null.
- Produces: demo names — `customer@seatline.dev` "Lucía Ortega", `admin@seatline.dev` "Daniel Ruiz",
  `validator@seatline.dev` "Sara Núñez".

- [ ] **Step 1: Write failing tests**
  - `Seeds_screenings_for_the_past_seven_days_at_the_usual_slots`: with a `FakeTimeProvider` at a fixed date,
    screenings exist for each of the 7 days before today at 16:00/18:30/21:00/23:15 Madrid (skipping overlaps).
  - `Past_days_keep_wall_clock_slots_across_a_dst_change`: clock on 2041-11-01 (week back crosses 27 Oct 2041);
    every seeded start converts to one of the four Madrid slots.
  - `Fills_missing_posters_of_seeded_titles_only`: a seeded movie with `PosterUrl` null gets
    `/posters/<slug>.svg`; a movie with a custom URL and an admin movie with another title keep theirs.
  - `Renames_demo_accounts_only_while_they_have_the_old_names`: "Demo Customer" → "Lucía Ortega"; a hand-edited
    name stays.
  - `Admin_can_save_a_movie_with_a_site_relative_poster`: PUT with `PosterUrl = "/posters/glass-orchard.svg"` →
    200; `"/etc/passwd"` and `"javascript:x"` → 400.
- [ ] **Step 2: Run** `cd api && dotnet test --filter DemoCatalogSeederTests` → the new tests FAIL.
- [ ] **Step 3: Implement.** Past days use the same slot loop for `today-7 … today-1` (no `startsAt <= now` skip for
  those days; same overlap rule). Poster backfill matches by exact seeded title where `PosterUrl` is null. Admin
  validation accepts absolute https URLs or paths matching `^/posters/[a-z0-9-]+\.svg$`.
- [ ] **Step 4: Run** the filter again → PASS; full `dotnet test` → all pass; `dotnet format --verify-no-changes`.
- [ ] **Step 5: Commit** `feat(api): seed a past week, poster paths and named demo accounts`

### Task 2: Demo sales seeder (audit 3)

**Files:**
- Create: `api/src/Seatline.Api/Data/DemoSalesSeeder.cs`
- Modify: `api/src/Seatline.Api/Data/DatabaseInitializer.cs` (call after the catalog seeder, same failure guard)
- Test: `api/tests/Seatline.Api.Tests/DemoSalesSeederTests.cs`

**Interfaces:**
- Consumes: Task 1 seeded screenings; `Order`, `OrderSeat`, `SeatReservation` (Status `Sold`), `Ticket.IssueFor`,
  `HallLayout`, `TicketCodes` (codes derive from the ticket id, nothing to store).
- Produces: `DemoSalesSeeder.SeedAsync(AppDbContext db, UserManager<AppUser> users, TimeProvider clock,
  ScreeningOptions options, CancellationToken ct) -> Task<int>` (screenings filled);
  `DemoSalesSeeder.AudienceEmail(int n) => $"audience-{n}@seatline.invalid"`, `AudienceCount = 12`;
  `DemoSalesSeeder.TargetFill(Guid screeningId, DateTimeOffset startsAt, TimeZoneInfo zone) -> double`
  (0.15–0.85, deterministic).

- [ ] **Step 1: Write failing tests**
  - `Fills_each_seeded_screening_within_its_target`: after seeding, sold seats per screening ∈ [15 %, 85 %] of 200
    and equal `round(TargetFill × 200)` ± one group.
  - `Evening_and_weekend_targets_are_higher`: mean target of 21:00/23:15 slots and Fri–Sun > mean of 16:00 weekdays.
  - `Seeding_twice_changes_nothing`: second run returns 0 and row counts are unchanged.
  - `Skips_screenings_with_real_orders_or_live_holds`: a screening with a customer hold and one with a Pending
    order stay untouched.
  - `Seeded_rows_match_a_real_purchase`: each seeded order is Paid, `Provider = simulated`, one Sold reservation
    and one Valid/Used ticket per seat, ticket code verifies via `TicketCodes.TryVerify`.
  - `Past_screenings_have_mostly_used_tickets`: ≥ 70 % Used, `UsedAt` between start −45 min and start +15 min,
    `UsedByUserId` = validator.
  - `Never_enqueues_ticket_emails`: `OutgoingEmails` count unchanged.
  - `Customer_gets_one_upcoming_and_one_past_order`: `customer@` has exactly those two seeded orders.
  - `Upcoming_screenings_keep_free_seats`: every future screening has ≥ 30 free seats.
- [ ] **Step 2: Run** `dotnet test --filter DemoSalesSeederTests` → FAIL.
- [ ] **Step 3: Implement.** Seeded-screening rule: skip any screening with any order or reservation. Random
  source `new Random(screeningId.GetHashCode())` is not stable across runtimes — derive the seed from the id bytes
  (e.g. `BitConverter.ToInt32(id.ToByteArray())`). Groups of 1–4 seats, preferring rows D–H, contiguous in one
  half of the hall. Audience accounts created with `UserManager` and a random 32-char password that is never
  stored. One transaction per screening; a unique-index violation rolls back that screening only.
- [ ] **Step 4: Run** the filter → PASS; full suite and format → clean.
- [ ] **Step 5: Commit** `feat(api): seed realistic sales into the demo cinema`

### Task 3: Sales endpoint (audit 5, API)

**Files:**
- Create: `api/src/Seatline.Api/Sales/SalesQueries.cs`, `api/src/Seatline.Api/Sales/SalesContracts.cs`
- Create: `api/src/Seatline.Api/Controllers/AdminSalesController.cs`
- Modify: `api/src/Seatline.Api/Program.cs` (register `SalesQueries`)
- Test: `api/tests/Seatline.Api.Tests/SalesTests.cs`

**Interfaces:**
- Produces: `GET /api/admin/sales?date=yyyy-MM-dd` (Admin policy; default today, Madrid) →
  `DaySalesDto(DateOnly Date, int TicketsSold, decimal Revenue, int Capacity, IReadOnlyList<ScreeningSalesDto> Screenings)`;
  `ScreeningSalesDto(Guid ScreeningId, string MovieTitle, DateTimeOffset StartsAt, int Capacity, int TicketsSold, decimal Revenue)`.
  Scheduled screenings only (cancelled excluded); `Capacity` = 200 per screening; day average occupancy is computed
  by the client as `TicketsSold / Capacity`.

- [ ] **Step 1: Write failing tests**
  - `Counts_paid_tickets_and_revenue_per_screening`: two paid orders (2 and 3 seats at 8.50) → 5 tickets, 42.50.
  - `Refunded_orders_and_live_holds_are_not_sales`: a Refunded order and an active hold add nothing.
  - `Used_tickets_count_cancelled_do_not`: Used counts; a Cancelled ticket (order refunded by "no email, no
    charge") does not.
  - `Cancelled_screenings_are_left_out`: an admin-cancelled screening is absent and not in totals.
  - `Empty_day_returns_zero_totals_and_no_rows`.
  - `Only_admins_can_read_sales`: customer and validator → 403, anonymous → 401.
- [ ] **Step 2: Run** `dotnet test --filter SalesTests` → FAIL.
- [ ] **Step 3: Implement** with one grouped query; revenue = sum of the screening price per non-cancelled ticket
  of Paid orders (equals what was charged, since orders have one price per screening). Reuse `CinemaDays.Range`.
- [ ] **Step 4: Run** → PASS; full suite, format.
- [ ] **Step 5: Commit** `feat(api): add box office sales figures per day`

### Task 4: Shared web fixes — errors, footer, ratings, countdown (audit 8, 10, 12, 13)

**Files:**
- Create: `web/src/lib/errors.ts`, `web/src/lib/errors.test.ts`, `web/src/lib/ratings.ts`, `web/src/lib/ratings.test.ts`
- Modify: `web/src/lib/countdown.ts`, `web/src/lib/countdown.test.ts`, `web/src/pages/ScreeningPage.tsx`
- Modify: every caller of a `loadError(message)`-style string (12 in `i18n/en.ts`) and both i18n files
- Modify: `web/src/pages/admin/MovieForm.tsx` (rating select with shared labels), `web/src/components/Layout.tsx` (footer)
- Modify: `api/src/Seatline.Api/Reservations/ReservationContracts.cs` (`HoldDto` gains `DateTimeOffset ServerNow`)
  and where `HoldDto` is built; adjust affected API tests

**Interfaces:**
- Produces: `humanError(error: unknown): string` — `TypeError`/network → `t.errors.offline`
  ("Couldn't reach Seatline. Check your connection and try again."), `ApiError` 429 → `t.errors.tooMany`,
  ≥ 500 → `t.errors.server`, 4xx with a known API title → that title translated as today, else `t.errors.generic`;
  logs the original with `console.error`.
- Produces: `ratingLabel(rating: string): string` ("All ages"/"Todos los públicos", `"12+"`; unknown → as-is) and
  `ratingLongLabel(rating: string): string` (accessible name); replaces `t.billboard.ageRating*` usages.
- Produces: `remainingSeconds(expiresAt: string, now: number, offsetMs = 0, maxSeconds = 600): number` clamped to
  `[0, maxSeconds]`; `serverOffsetMs(serverNow: string, receivedAt: number): number`.
- Footer copy — en: "Demo project: no real money is charged." · es: "Proyecto de demostración: no se cobra dinero real."

- [ ] **Step 1: Write failing tests** (Vitest): `humanError` maps each case and never returns a string containing
  "Failed to fetch"; `ratingLabel('TP')`, `('16')`, `('X')`; `remainingSeconds` clamps 602 s → 600 and applies a
  +3 s offset.
- [ ] **Step 2: Run** `npm test` → FAIL.
- [ ] **Step 3: Implement**; i18n error strings drop the `(message)` parameter; screens with a refetch get a
  "Try again" button.
- [ ] **Step 4: Run** web checks and `dotnet test` → PASS.
- [ ] **Step 5: Commit** `fix(web): human error messages, honest footer, shared rating labels, clamped countdown`

### Task 5: Poster artwork and `Poster` component (audit 1)

**Files:**
- Create: `web/public/posters/{lighthouse-cartographer,midnight-tram,saffron-and-static,glass-orchard,paper-moons,orbit-quiet-hour}.svg`
- Create: `web/src/components/Poster.tsx` (replaces direct `PosterPlaceholder` use; keeps it as fallback)
- Modify: `web/src/pages/HomePage.tsx`, `web/src/pages/admin/MoviesPage.tsx`

**Interfaces:**
- Consumes: Task 1 poster paths.
- Produces: `<Poster title: string, posterUrl: string | null, className?: string, size: 'sm' | 'md' | 'lg' />`
  rendering `<img width height alt="Poster: {title}" loading>` (eager for the first billboard row, lazy after) or
  the placeholder when `posterUrl` is null or fails to load. Alt copy via i18n (`t.poster.alt(title)`).

- [ ] **Step 1: Write a failing component test** `Poster.test.tsx`: renders img with alt and explicit size; falls
  back to the placeholder on `null` and on the `error` event.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Draw the six SVGs**: 2:3 viewBox (`0 0 400 600`), title set in Archivo-like condensed lettering as
  outlined paths or `<text>` with a system fallback stack, one shared grid (title band position, margins), each
  with its own illustration from its synopsis (lighthouse beam over a moving coastline; a tram at an unlisted stop;
  two microphones in a storm; a greenhouse in bloom; puppet and telescope over a harbor; a space station window).
  Palette per poster drawn from 3–4 colours that sit well on paper and ink backgrounds; < 20 KB each; no external
  references. Implement `Poster`.
- [ ] **Step 4: Run** web checks → PASS; open the billboard locally and check both themes.
- [ ] **Step 5: Commit** `feat(web): original posters for the demo films`

### Task 6: Billboard and screening page — synopsis, film header, no layout shift (audit 2, 7-CLS)

**Files:**
- Modify: `web/src/pages/HomePage.tsx`, `web/src/pages/ScreeningPage.tsx`, i18n files
- Create: `web/src/components/BillboardSkeleton.tsx`
- Modify: `api/src/Seatline.Api/...` only if the screening endpoint lacks synopsis/rating/duration/poster (add them
  to its DTO with a test)

**Interfaces:**
- Consumes: `Poster` (Task 5), `ratingLabel` (Task 4).

- [ ] **Step 1: Write failing tests**: a Vitest/RTL test for `HomePage` rendering the synopsis and the rating label
  from mocked data; if the API DTO changes, an integration test asserting the new fields.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement**: billboard row = poster `md`, title, rating, duration, synopsis (`line-clamp-2` mobile,
  `line-clamp-3` from `md`), times. Screening page header = poster `sm` on mobile / `lg` on desktop, synopsis,
  facts; map still reachable in one scroll on 375 × 812. Skeleton mirrors the row geometry while loading.
- [ ] **Step 4: Run** web checks → PASS.
- [ ] **Step 5: Commit** `feat(web): show synopsis and film details, reserve billboard space while loading`

### Task 7: Mobile purchase bar and centred seat map (audit 11)

**Files:**
- Modify: `web/src/pages/ScreeningPage.tsx`, `web/src/components/HoldPanel.tsx`, `web/src/components/SeatMap.tsx`
- Create: `web/src/components/MobileBuyBar.tsx`

**Interfaces:**
- Produces: `<MobileBuyBar seats: SeatRef[], total: string, remaining: number | null, action: ReactNode />`, shown
  below the `lg` breakpoint only when ≥ 1 seat is selected; the page adds bottom padding equal to its height so
  nothing is hidden behind it. HoldPanel stays the desktop sidebar.

- [ ] **Step 1: Write a failing test**: with one selected seat at a mobile viewport mock, the bar shows the seat,
  total and the same primary button as HoldPanel; with none, it is absent.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement**; on mount the map's scroll container scrolls so the aisle is centred; respect reduced
  motion (no smooth scroll).
- [ ] **Step 4: Run** web checks → PASS.
- [ ] **Step 5: Commit** `feat(web): fixed buy bar on mobile and a centred seat map`

### Task 8: My tickets and My account (audit 9, 16)

**Files:**
- Modify: `web/src/pages/TicketsPage.tsx`, `web/src/components/TicketRow.tsx`, `web/src/lib/tickets.ts` (+ test),
  `web/src/pages/AccountPage.tsx`, i18n files
- Modify: `api/src/Seatline.Api/Tickets/TicketContracts.cs` + `TicketsController.cs` (`TicketDto` gains
  `DateTimeOffset OrderPaidAt`) and its test

**Interfaces:**
- Produces: `displayStatus(ticket: Ticket, now: Date): 'Valid' | 'Used' | 'Cancelled' | 'NotUsed'` — `NotUsed` only
  when status is Valid and `now ≥ screening.endsAt`.
- Produces: PDF button label `t.tickets.pdfFor(time)` → "PDF · bought 2 Dec, 18:04" when a screening has several
  orders; plain "Download PDF" when one.

- [ ] **Step 1: Write failing tests**: `displayStatus` before start, during the screening (Valid), after end
  (NotUsed), Used stays Used; API test that `orderPaidAt` is returned.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement**: past QR buttons secondary; past list shows the 3 most recent screenings plus
  "Show older"; account page shows the next screening with a link to its tickets, upcoming ticket count, and staff
  shortcuts (Box office / Door) by role.
- [ ] **Step 4: Run** web + API checks → PASS.
- [ ] **Step 5: Commit** `feat(web): clearer ticket history and a useful account page`

### Task 9: Sales tab (audit 5, web)

**Files:**
- Create: `web/src/lib/sales.ts` (+ `sales.test.ts`), `web/src/pages/admin/SalesPage.tsx`
- Modify: `web/src/pages/admin/AdminLayout.tsx`, `web/src/App.tsx`, i18n files

**Interfaces:**
- Consumes: Task 3 endpoint; `useOccupancyUpdates(ids, onChange)` (existing) to refetch.
- Produces: route `/admin/sales`, tab label "Sales"/"Ventas"; `salesApi.day(date)`, `salesKeys`;
  `averageOccupancy(day: DaySales): number` (0–1, 0 when capacity is 0).

- [ ] **Step 1: Write failing tests**: `averageOccupancy` weighted (two screenings 50/200 and 150/200 → 0.5);
  formatting of euros in `es` and `en`; empty day → 0.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement**: day picker from 7 days back to 7 ahead (same component style as other tabs); day
  totals (tickets, revenue, average occupancy); per-screening rows with a bar like Occupancy; empty state for a day
  without screenings; stacked layout at 375 px.
- [ ] **Step 4: Run** web checks → PASS.
- [ ] **Step 5: Commit** `feat(web): box office sales tab`

### Task 10: Mobile header, responsive admin tables, door title (audit 4, 15)

**Files:**
- Modify: `web/src/components/Layout.tsx`, `web/src/pages/admin/MoviesPage.tsx`, `ScreeningsPage.tsx`,
  `OccupancyPage.tsx`, `web/src/pages/DoorPage.tsx`, i18n files
- Create: `web/src/components/MobileMenu.tsx` (+ test)

**Interfaces:**
- Produces: below `sm` the header shows logo + "Seatline" + a menu button (`aria-expanded`, `aria-controls`);
  the menu holds nav links, sign out and the theme toggle; closes on Escape, outside click and route change, and
  returns focus to the button.

- [ ] **Step 1: Write failing tests** (`MobileMenu.test.tsx`): toggles `aria-expanded`; Escape closes and focuses
  the button; navigating closes.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement**; admin tables become stacked blocks below `md` with every action visible; door page gets
  an `h1` "Door"/"Puerta" sized so the scanner stays above the fold at 375 × 812.
- [ ] **Step 4: Run** web checks → PASS.
- [ ] **Step 5: Commit** `fix(web): mobile header menu and admin pages that fit small screens`

### Task 11: E2E package, Playwright purchase test and CI job (spec Testing; Review Focus 4)

**Files:**
- Create: `e2e/package.json` (Playwright only), `e2e/playwright.config.ts`, `e2e/tests/purchase.spec.ts`,
  `e2e/tests/layout.spec.ts`, `e2e/.gitignore`
- Create: `docker-compose.e2e.yml` (override: `Seed__DemoCatalog: "false"`, fresh named volume, simulated payments)
- Modify: `.github/workflows/ci.yml` (job `e2e`: compose build + up, wait for health, `npx playwright test`,
  upload report on failure)

**Interfaces:**
- Produces: `cd e2e && npm test` runs against `E2E_BASE_URL` (default `http://localhost:4173`) and `E2E_API_URL`
  (default `http://localhost:8080`).

- [ ] **Step 1: Write the tests**
  - `purchase.spec.ts` › `customer buys two seats and the door admits one ticket once`: admin creates a movie and a
    screening starting in 10 minutes via the API; customer signs in through the UI, picks two seats, continues,
    pays on the simulated page, sees "Purchase confirmed" and both tickets in My tickets; validator opens the door,
    types the first ticket's code (fetched via the customer's API token), sees **Valid**, types it again, sees
    **Already used**.
  - `layout.spec.ts` › `no page overflows at 375 px`: for home, a screening, login, my tickets and each admin tab,
    `document.documentElement.scrollWidth <= 375`; includes a movie with a 60-character title and no poster.
- [ ] **Step 2: Run locally** `docker compose -f docker-compose.yml -f docker-compose.e2e.yml up -d --build`
  (images pre-built with `--network host` on this machine) then `cd e2e && npm test` → both PASS.
- [ ] **Step 3: Add the CI job**; verify the workflow file with `npx action-validator` or a careful YAML review
  (no push in this block).
- [ ] **Step 4: Investigate the in-container restore failure** seen on this machine: if environmental (DNS in
  WSL Docker), document the `--network host` workaround in README; if caused by the repo, fix it.
- [ ] **Step 5: Commit** `test: end-to-end purchase and layout checks with Playwright in CI`

### Task 12: Performance and SEO (audit 7)

**Files:**
- Modify: `web/nginx.conf` (gzip on for text/js/css/svg/json/html, `gzip_min_length 1024`), `web/src/App.tsx`
  (lazy-load admin pages, Login stays eager), `web/index.html` (preload the display font only if it is the LCP
  blocker)
- Create: `web/public/robots.txt` (`User-agent: *` / `Allow: /`)
- Create: `e2e/scripts/lighthouse.mjs` (launches Playwright's Chromium with a debugging port and runs
  `lighthouse` against it — chrome-launcher fails under WSL; writes a markdown table)

- [ ] **Step 1: Run** `node e2e/scripts/lighthouse.mjs` against the current container → record baseline.
- [ ] **Step 2: Implement** the changes; inspect `vite build` output and move any large dependency that the home
  page does not need behind a dynamic import.
- [ ] **Step 3: Rebuild the web image, rerun the script** → all six runs ≥ 90 in every category; CLS < 0.1.
- [ ] **Step 4: Run** web checks → PASS.
- [ ] **Step 5: Commit** `perf(web): compress assets, split admin code, add robots.txt`

### Task 13: README, media and deployment docs (audit 6, spec README section)

**Files:**
- Create: `e2e/scripts/media.mjs` (screenshots + GIF), `docs/media/*.png`, `docs/media/choosing-seats.gif`
- Modify: `README.md`, `docs/deployment.md`, `render.yaml`, `web/vercel.json`, `.env.example`

**Interfaces:**
- Consumes: the running demo stack with seeded data; Lighthouse table from Task 12.

- [ ] **Step 1: Generate media** with `node e2e/scripts/media.mjs`: hero (billboard, desktop, dark), seat map with
  a selection, door Valid verdict, box office Sales, one mobile shot; GIF of choosing seats → paying → ticket
  (Playwright video → GIF via an `ffmpeg` binary from npm `ffmpeg-static`, ≤ 3 MB, ~12 s).
- [ ] **Step 2: Rewrite the README top**: pitch, hero image, GIF, "Run it in one command", demo accounts with the
  new names, feature tour (3–4 images); remove the "Work in progress" banner; keep technical sections; add
  Lighthouse scores, "Deploy your own" and roadmap block 6 ticked.
- [ ] **Step 3: Bring deployment docs and `render.yaml` / `vercel.json` / `.env.example` up to date** with every
  setting from blocks 4–6 (`Tickets__SigningKey`, email settings, `Screenings__DoorOpensMinutesBefore`, seed flags).
- [ ] **Step 4: Verify** every README command on a fresh clone in a temp folder (`git clone . /tmp/seatline-check`,
  `docker compose up --build` with the documented workaround if needed) and that all image links resolve.
- [ ] **Step 5: Commit** `docs: showcase README with screenshots, GIF and deployment guide`
