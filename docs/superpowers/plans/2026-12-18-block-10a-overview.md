# Block 10a Overview Tab Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An admin Overview tab with four headline figures, three hand-written SVG charts and a server-built CSV
export, backed by 16 weeks of seeded demo history.

**Architecture:**
- The API gets one shared sale rule, which `SalesQueries.DayAsync` and a new `OverviewQueries` both use. The
  overview endpoint returns period and previous totals plus per-day, per-film and per-slot aggregates. A CSV
  endpoint writes one row per screening.
- The web gets a lazy `OverviewPage` built from small chart components with no chart library.
- `DemoSalesSeeder` gains a history path.

**Tech Stack:** .NET 10, EF Core and Npgsql, xUnit v3 with Testcontainers; React 19, TypeScript, TanStack Query,
Vitest with `adminTestKit`; Playwright.

**Spec:** `docs/superpowers/specs/2026-12-18-block-10a-overview-design.md`

## Global Constraints

- **No new NuGet or npm dependency.** The charts are hand-written SVG.
- **Sale rule:**
  - Tickets not Cancelled, of Paid orders, of Scheduled screenings.
  - Revenue is the sum of `PaidPrice`.
  - Counter means `Order.Provider == PaymentProviders.Counter`.
  - The day is the cinema day of `StartsAt` in `ScreeningOptions.TimeZone`, via `CinemaDays`.
  - Capacity is `Rows × SeatsPerRow` per Scheduled screening.
- **Ranges:** `from` and `to` are inclusive cinema days. The request is a 400 unless `from ≤ to` and the range is at
  most 366 days. The previous range has the same length and ends the day before `from`.
- **Time bands** by local start time:
  - 0 is before 17:00;
  - 1 is 17:00–19:59;
  - 2 is 20:00–22:29;
  - 3 is 22:30 or later.
  - Weekday 1 is Monday and 7 is Sunday.
- **Web periods:** last 7, 30 or 56 days, ending yesterday. The default is 30. The labels say "(to yesterday)".
- **Deltas:**
  - Revenue and tickets: relative change, `null` (shown as "no data for the previous period") when the previous
    value is 0.
  - Occupancy and counter share: percentage points, `null` when the previous capacity is 0.
  - The sign is always shown as text (▲ or ▼), never colour alone.
- **CSV:**
  - UTF-8 with a BOM, RFC 4180 quoting.
  - Spanish (`RequestLanguage.Spanish`): `;` separator, decimal comma, Spanish headers. English: `,` separator,
    decimal point.
  - A cell starting with `=`, `+`, `-` or `@` gets a leading `'`.
  - Filename `seatline-sales-<from>_<to>.csv`.
- **Admin only:** `[Authorize(Policy = AuthPolicies.Admin)]`.
- **The tab** "Resumen" / "Overview" at `/admin/overview` is the first tab and the `/admin` index. It is lazy-loaded.
- **Charts:**
  - only existing colour tokens (`ink`, `ticket`, `stub`, `rule`, `paper`);
  - `role="img"` with an `aria-label` equal to the visible summary;
  - a `<details>` "View data" table;
  - focusable marks, arrow keys move along the series, and a tooltip on hover or focus.
- **Demo history:** 16 weeks ending yesterday. It does not change the existing demo fortnight's seeding.
  - Counter orders in the history: about 15 % of the history's tickets, sold by `admin@`, Paid with provider
    "counter", alternating cash and card, no customer, no address, never an email row, tickets Used.
- **Process:** code, docs and commits in English; Conventional Commits with no trailers; new files mode 100644.

## Review Focus

1. A range crossing the October DST change (2026-10-25, Europe/Madrid) still yields exactly one `days[]` entry per
   cinema day, and bands use local time. Pinned in Task 1.
2. Band boundaries: screenings at exactly 17:00, 20:00 and 22:30 local fall into bands 1, 2 and 3. Pinned in
   Task 1.
3. Cancelled screenings, Refunded orders and Cancelled tickets inside the range never count, in the overview or the
   CSV. Pinned in Tasks 1 and 2.
4. Film titles with `;`, `,`, `"`, a newline, or a leading `=` stay in one cell and are not formulas. Pinned in
   Task 2.
5. A period with no screenings gives zero totals, a full zero-filled `days[]`, and the web empty state instead of
   charts. Pinned in Tasks 1 and 5.

---

### Task 1: Shared sale rule and the overview endpoint

**Files:**
- Create: `api/src/Seatline.Api/Sales/SaleRows.cs`, `api/src/Seatline.Api/Sales/OverviewQueries.cs`,
  `api/src/Seatline.Api/Sales/OverviewContracts.cs`, `api/src/Seatline.Api/Sales/SalesRange.cs`
- Modify: `api/src/Seatline.Api/Sales/SalesQueries.cs`, `api/src/Seatline.Api/Controllers/AdminSalesController.cs`,
  `api/src/Seatline.Api/Program.cs` (register `OverviewQueries`)
- Test: `api/tests/Seatline.Api.Tests/OverviewTests.cs`

**Interfaces:**
- Produces:
  - `SaleRows.ScreeningsBetween(AppDbContext db, DateTimeOffset from, DateTimeOffset to, bool spanish)`. It returns
    an `IQueryable` of Scheduled screenings with `Id`, `MovieId`, `MovieTitle`, `StartsAt` and `Capacity`.
  - `SaleRows.SoldByScreeningAsync(AppDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)`. It
    returns `Dictionary<Guid, SoldCount>`, with
    `SoldCount(Guid ScreeningId, int Sold, decimal Revenue, int CounterSold, decimal CounterRevenue)`.
  - `DayAsync` keeps its output and uses both of these.
- `SalesRange.TryCreate(DateOnly from, DateOnly to, out string? error)` holds the range rules. It is reused in
  Task 2.
- `OverviewQueries.RangeAsync(DateOnly from, DateOnly to, CancellationToken ct) -> OverviewDto`.
- Contracts (camelCase JSON):
  - `OverviewDto(DateOnly From, DateOnly To, PeriodTotalsDto Totals, PeriodTotalsDto Previous, IReadOnlyList<OverviewDayDto> Days, IReadOnlyList<OverviewMovieDto> Movies, IReadOnlyList<OverviewSlotDto> Slots)`
  - `PeriodTotalsDto(decimal Revenue, int Tickets, int Capacity, int Screenings, decimal CounterRevenue, int CounterTickets)`
  - `OverviewDayDto(DateOnly Date, decimal WebRevenue, decimal CounterRevenue, int Tickets, int Capacity)`
  - `OverviewMovieDto(Guid MovieId, string Title, int Tickets, int Capacity, decimal Revenue)`, sorted by
    occupancy descending, then title
  - `OverviewSlotDto(int Weekday, int Band, int Tickets, int Capacity, int Screenings)`
  - `public static int OverviewQueries.Band(TimeSpan localStart)`
- Endpoint: `GET /api/admin/overview?from=&to=` returns 200 `OverviewDto`, or 400 ProblemDetails from
  `SalesRange`.

- [ ] **Step 1: Write failing tests** in `OverviewTests`. Each test owns a distinct far-future range, like
  `SalesTests`.
  - `Totals_and_previous_follow_the_sale_rule`: web and counter sales inside the range and in the previous range.
    A Refunded order, a Cancelled ticket and a Cancelled screening inside the range are excluded. Assert exact
    `Totals`, `Previous`, and that `Revenue` equals `DayAsync` summed over the days.
  - `Days_cover_every_day_of_the_range_including_empty_ones`: a 7-day range with screenings on 2 days gives 7
    entries, in order, and the others are zero.
  - `Days_are_cinema_days_across_the_DST_change`: the range 2026-10-24..2026-10-26 gives 3 entries, and a 23:15
    local screening on 2026-10-25 is counted on that day.
  - `Band_boundaries`: `Band(16:59)=0`, `Band(17:00)=1`, `Band(19:59)=1`, `Band(20:00)=2`, `Band(22:29)=2`,
    `Band(22:30)=3`. Also a slot entry for a Saturday 22:30 screening with `Weekday == 6` and `Band == 3`.
  - `Movies_are_sorted_fullest_first_and_films_without_screenings_are_absent`.
  - `Empty_range_gives_zero_totals`.
  - `Invalid_ranges_are_400`: `from > to`, and 367 days.
  - `Overview_requires_admin`: a customer gets 403.
- [ ] **Step 2: Run them and see them fail.** Run:
  `cd api && dotnet test --filter "FullyQualifiedName~OverviewTests"`. Expected: compile failure or FAIL.
- [ ] **Step 3: Implement.**
  - Extract `SaleRows` from `DayAsync`, then add `SalesRange`, `OverviewQueries` and the endpoint on
    `AdminSalesController`.
  - The previous range is `[from - n, from - 1]` with `n = to - from + 1`.
  - Aggregate in memory over the per-screening rows: there are at most 366 days of screenings.
- [ ] **Step 4: Run** `OverviewTests` and `SalesTests`, then the full API suite. Expected: all PASS.
- [ ] **Step 5: Commit** `feat(api): overview figures per day, film and time band`.

### Task 2: CSV export of sales

**Files:**
- Create: `api/src/Seatline.Api/Sales/SalesCsv.cs`
- Modify: `api/src/Seatline.Api/Controllers/AdminSalesController.cs`
- Test: `api/tests/Seatline.Api.Tests/SalesCsvTests.cs`

**Interfaces:**
- Consumes: `SaleRows`, `SalesRange` (Task 1), and `RequestLanguage`.
- Produces:
  - `SalesCsv.Write(IEnumerable<ScreeningSalesDto> rows, bool spanish, TimeZoneInfo zone) -> byte[]`, which
    includes the BOM;
  - `OverviewQueries.ScreeningsAsync(DateOnly from, DateOnly to, CancellationToken ct) -> IReadOnlyList<ScreeningSalesDto>`,
    oldest first;
  - `GET /api/admin/sales.csv?from=&to=`, which returns `text/csv; charset=utf-8` with
    `Content-Disposition: attachment; filename="seatline-sales-<from>_<to>.csv"`.
- Columns, in order:
  - English: `Date,Start,Film,Seats,Tickets sold,Occupancy %,Revenue,Counter tickets,Counter revenue`.
  - Spanish: `Fecha;Hora;Película;Butacas;Entradas vendidas;Ocupación %;Ingresos;Entradas taquilla;Ingresos taquilla`.
  - Date is `yyyy-MM-dd` and Start is `HH:mm`, both local.
  - Occupancy has 1 decimal and money has 2 decimals, in the language's decimal separator.

- [ ] **Step 1: Write failing tests.**
  - `SalesCsv` unit tests:
    - `English_uses_commas_and_points`: exact header line and one row.
    - `Spanish_uses_semicolons_and_decimal_commas`: the row `8,50` money and `12,5` occupancy.
    - `Starts_with_a_bom`.
    - `Quotes_separators_quotes_and_newlines`: the title `Say "hi"; then, leave\nnow` round-trips as one quoted
      cell.
    - `Neutralises_formula_cells`: `=HYPERLINK(1)` → `'=HYPERLINK(1)`; also `+`, `-` and `@`.
  - HTTP tests:
    - `Csv_lists_screenings_of_the_range_oldest_first_and_skips_cancelled`: a Cancelled screening and a Refunded
      order are excluded.
    - `Csv_language_follows_Accept_Language`.
    - `Csv_has_attachment_filename`.
    - `Csv_invalid_range_is_400`.
    - `Csv_requires_admin`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~SalesCsv"`. Expected: FAIL.
- [ ] **Step 3: Implement** `SalesCsv`, `ScreeningsAsync` and the endpoint, which returns
  `File(bytes, "text/csv; charset=utf-8", name)`.
- [ ] **Step 4: Run** the filter, then the full API suite. Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): export a period's sales as CSV`.

### Task 3: Sixteen weeks of demo history

**Files:**
- Modify: `api/src/Seatline.Api/Data/DemoCatalogSeeder.cs` and/or `api/src/Seatline.Api/Data/DemoSalesSeeder.cs`.
  Add a new `DemoHistorySeeder.cs` if that is cleaner; it is the implementer's call.
- Modify: `api/src/Seatline.Api/Data/DatabaseInitializer.cs` (wire the step if it is separate)
- Test: `api/tests/Seatline.Api.Tests/DemoHistoryTests.cs`, extending `DemoSalesSeederTests` if that fits better

**Interfaces:**
- Produces: `public const int HistoryWeeks = 16;`. Past screenings run from `today - 112` to `today - 1`; the
  existing last 7 days keep their current seeding.

- [ ] **Step 1: Write failing tests.** Run the seeders against an isolated database with a fixed `TimeProvider`,
  like the existing seeder tests.
  - `History_has_screenings_every_day_of_the_last_16_weeks`: all 4 slots for each day from `today-112` to
    `today-8`.
  - `History_tickets_are_used_and_follow_the_fill_model`: every history ticket is Used, and the weekend average
    fill is above the weekday average.
  - `About_15_percent_of_history_tickets_are_counter_sales`: between 10 % and 20 %. All of them have provider
    "counter", `SoldById` = admin, `UserId` null, `CustomerEmail` null, and no `OutgoingEmail` row. Cash and card
    both appear.
  - `Seeding_history_twice_adds_nothing`.
  - `The_existing_demo_fortnight_is_unchanged`: the counts the existing seeder tests assert still hold.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement.**
  - Fill only screenings with no order and no reservation, like the existing seeder.
  - Use one transaction per screening and the existing `PricingPlan`.
  - Counter orders are whole orders, roughly every 7th order.
- [ ] **Step 4: Run** the full API suite, then the e2e suite on a fresh `seatline-e2e` stack. Note the API startup
  time before and after in the report. Expected: all PASS.
- [ ] **Step 5: Commit** `feat(api): seed sixteen weeks of demo sales history`.

### Task 4: Web data layer and chart components

**Files:**
- Create:
  - `web/src/lib/overview.ts`
  - `web/src/components/charts/RevenueByDayChart.tsx`
  - `web/src/components/charts/FilmOccupancyChart.tsx`
  - `web/src/components/charts/SlotHeatmap.tsx`
  - `web/src/components/charts/ChartFrame.tsx` (title, summary, the `<details>` table and the tooltip)
  - `web/src/components/charts/useSeriesFocus.ts` (arrow-key roving focus)
- Modify: `web/src/i18n/en.ts`, `web/src/i18n/es.ts` (an `overview` section)
- Test: `web/src/lib/overview.test.ts`, `web/src/components/charts/charts.test.tsx`

**Interfaces:**
- Consumes: the Task 1 JSON and the Task 2 URL.
- Produces in `lib/overview.ts`:
  - The types `Overview`, `PeriodTotals`, `OverviewDay`, `OverviewMovie` and `OverviewSlot`, mirroring the DTOs.
  - `overviewApi.range(from: string, to: string): Promise<Overview>`.
  - `overviewKeys.range(from, to)`.
  - `periodRange(days: 7 | 30 | 56, today?: Date): { from: string; to: string }`, which ends yesterday.
  - `relativeDelta(current: number, previous: number): number | null`.
  - `pointsDelta(current: number, currentBase: number, previous: number, previousBase: number): number | null`.
    It returns the difference of the two ratios in points, and `null` when `previousBase <= 0`.
  - `downloadSalesCsv(from: string, to: string): Promise<void>`, which uses `apiFetchBlob`, an `<a download>`
    blob link and the revoke pattern of `openTicketsPdf`.
- Component props:
  - `RevenueByDayChart({ days: OverviewDay[] })`
  - `FilmOccupancyChart({ movies: OverviewMovie[] })`
  - `SlotHeatmap({ slots: OverviewSlot[] })`

- [ ] **Step 1: Write failing tests.**
  - `overview.test.ts`:
    - `periodRange(7, 2026-12-18)` gives `{from:'2026-12-11', to:'2026-12-17'}`;
    - `relativeDelta(120,100)` is 0.2 and `relativeDelta(5,0)` is null;
    - `pointsDelta(30,100,20,100)` is 10 and `pointsDelta(1,10,0,0)` is null;
    - `downloadSalesCsv` requests `/api/admin/sales.csv?from=…&to=…` with the bearer token.
  - `charts.test.tsx`:
    - each chart renders `role="img"` with the summary as `aria-label`;
    - `RevenueByDayChart` draws 2 stacked rects per day and the summary names the best day;
    - `FilmOccupancyChart` keeps the given order and labels `%` and `sold / seats`;
    - `SlotHeatmap` renders 28 cells with "—" for absent ones and the % text for present ones;
    - ArrowRight and ArrowLeft move focus between marks, and focus shows the tooltip text;
    - the "View data" table has one row per day, film or cell.
- [ ] **Step 2: Run** `cd web && npx vitest run src/lib/overview.test.ts src/components/charts`. Expected: FAIL.
- [ ] **Step 3: Implement.**
  - Use `viewBox` scaling and the existing colour tokens through Tailwind classes or `currentColor`.
  - The axis labels on the 56-day chart thin out to keep at most about 10 labels.
- [ ] **Step 4: Run** the tests, then `npx vitest run`, `npx tsc -b` and `npm run lint`. Expected: all clean.
- [ ] **Step 5: Commit** `feat(web): hand-drawn overview charts`.

### Task 5: Overview page and tab

**Files:**
- Create: `web/src/pages/admin/OverviewPage.tsx`
- Modify: `web/src/App.tsx` (lazy route, and the index redirect to `overview`),
  `web/src/pages/admin/AdminLayout.tsx` (first tab), i18n
- Test: `web/src/pages/admin/OverviewPage.test.tsx`, `web/src/pages/admin/OverviewPage.es.test.tsx`

**Interfaces:**
- Consumes: everything in Task 4.

- [ ] **Step 1: Write failing tests** with `mountAdmin` and a spied `overviewApi.range`.
  - The default period is 30 days; clicking "7 days" refetches with `periodRange(7)`. The buttons use
    `aria-pressed`.
  - The four figures show revenue, tickets, occupancy and counter share with "▲ 20 %"-style deltas, and "no data
    for the previous period" when the delta is null.
  - Loading shows the skeleton, and an error shows `LoadError` with a working retry.
  - An empty period shows the empty message with a link to `/admin/screenings` and no charts.
  - Export calls `downloadSalesCsv(from, to)`, disables itself while running, and shows an error line on failure.
  - The Spanish test renders "Resumen", "Exportar CSV" and a Spanish delta.
  - `AdminLayout` lists Overview first, and `/admin` redirects to `/admin/overview`.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement the page:**
  - the selector;
  - the figures, 2 × 2 on small screens and a row of 4 from `sm`;
  - the three charts in their frames;
  - the export button;
  - all strings in both languages.
- [ ] **Step 4: Run** the full vitest suite, `tsc` and lint. Check by hand in the dev stack with the browser at
  375 px and at desktop width, in light and dark, keyboard only. Expected: clean, no sideways page scroll.
- [ ] **Step 5: Commit** `feat(web): overview tab with figures, charts and CSV export`.

### Task 6: README and end-to-end test

**Files:**
- Modify: `README.md`
- Create: `e2e/tests/overview.spec.ts`

- [ ] **Step 1: Write the e2e test.** An admin opens `/admin`, lands on Overview, sees the four figures and three
  charts with non-zero data from the seeded history, switches to "8 weeks", and clicks Export CSV. The test
  asserts the download filename pattern and the header line.
- [ ] **Step 2: Run the e2e suite** on a fresh `seatline-e2e` stack, then remove that project. Expected: all PASS.
- [ ] **Step 3: Update the README.**
  - Add the Overview to the feature list and the admin section, with the two endpoints in the API table.
  - Remove "CSV export of sales" from "Next".
  - Add the roadmap item "10. Admin panel" as in progress, with 10a done on its date.
- [ ] **Step 4: Commit** `docs: overview tab and CSV export in the README` and
  `test(e2e): open the overview and export CSV`.
