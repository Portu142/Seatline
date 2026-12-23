# Best-Selling Seats Map Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Show in the Overview tab, on the plan of each hall, how often each seat sells.

**Architecture:** One admin endpoint counts the sold tickets per seat of one hall over a range, with the sale rule the overview already uses. The web draws them with the hall layout module of the seat maps, inside the frame of the other charts, and loads them apart from the rest of the page.

**Tech Stack:** ASP.NET Core .NET 10, EF Core + Npgsql, xUnit v3 + Testcontainers; React 19, TanStack Query, Vitest; Playwright.

**Spec:** `docs/superpowers/specs/2026-12-23-block-12-seat-map-design.md`

## Global Constraints

- A seat's figure is the share of the hall's Scheduled screenings in the period in which it was sold. A sale is a ticket that is not Cancelled, of a Paid order, online or at the counter: the rule of `SaleRows`, written once.
- Range rules are those of `/overview`: inclusive cinema days, at most 366, 400 otherwise. Admin only.
- Halls: those with Scheduled screenings in the period, active or not, in natural order (Hall 2 before Hall 10).
- Colour is the ink scale of the weekday and time chart, the same for every hall. A seat never sold has only its outline. Colour is never the only way to read a figure.
- Every user text in English and Spanish, in the tone of the existing ones; hall names go through `hallName()`. No new dependency, no new colour, no migration.
- Conventional Commits in English, no attribution trailers, new files mode 100644. Never push, never switch branch.
- Never `docker compose down -v` on the dev project; never rebuild it.

## Review Focus

1. A period with few or no sales in a hall: the summary must not name a "best" row out of nothing (Task 2).
2. A cancelled screening whose tickets were refunded: it counts neither as a sale nor as a screening (Task 1).
3. Changing the period while a hall is chosen that had no screenings in the new one: map, selector and summary always speak of the same hall (Tasks 1 and 2).
4. A keyboard or screen reader user in a hall of 400 seats: one tab stop, and every figure can be read (Task 2).
5. A failure of this request alone: the other charts stay and only the map offers a retry (Task 2).

---

### Task 1: Seat sales in the API

**Files:**
- Create: `api/src/Seatline.Api/Sales/{SeatSalesContracts,SeatSalesQueries}.cs`, `api/tests/Seatline.Api.Tests/SeatSalesTests.cs`
- Modify: `Sales/SaleRows.cs`, `Controllers/AdminSalesController.cs`, `Program.cs` (registration)

**Interfaces:**
- Consumes: `SalesRange.TryCreate`, `CinemaDays.StartOfDay`, `HallNames` natural order, the `Kind` text of `SeatDto`.
- Produces: `GET /api/admin/overview/seats?from&to&auditoriumId` (the last one optional), answering
  - `SeatSalesDto(DateOnly From, DateOnly To, IReadOnlyList<SeatSalesHallDto> Halls, HallSeatSalesDto? Hall)`
  - `SeatSalesHallDto(Guid Id, string Name, int Screenings)`
  - `HallSeatSalesDto(Guid Id, int Lines, int Columns, int Screenings, IReadOnlyList<SeatSalesSeatDto> Seats)`
  - `SeatSalesSeatDto(Guid Id, string Row, int Number, int Line, int Column, string Kind, int Sold)`, by line and column

- [ ] **Step 1: Failing tests** (each on dates and halls of its own):
  - two screenings, one seat sold in both, one in one, one in none → `Sold` 2, 1, 0; every seat of the hall is there.
  - these do not count: a Cancelled ticket; a ticket of an order that is not Paid; a Cancelled screening, neither its tickets nor in `Screenings`. A Used ticket and a counter sale do.
  - a screening at 00:30 cinema time on the day after `to` is out, and one at 00:30 on `from` is in.
  - the sum of `Sold` over all halls equals `totals.tickets` of `/api/admin/overview` for the same range.
  - `Halls` in natural order with their screenings, an inactive hall included, a hall without screenings in the range left out.
  - without `auditoriumId`, with an unknown one and with a hall that has no screenings in the range → `Hall` is the first of `Halls`; no screenings at all → `Halls` empty and `Hall` null.
  - anonymous 401, customer and door staff 403; reversed range, more than 366 days or a missing date → 400.
- [ ] **Step 2:** Run them and see them fail.
- [ ] **Step 3:** Implement. The filter "not Cancelled, of a Paid order" becomes one query in `SaleRows` that `SoldByScreeningAsync` and the new count both use. The count is one grouped query by seat, filtered by joining the screenings in the database, not by sending a list of ids.
- [ ] **Step 4:** Whole API suite. Commit `feat(api): count how often each seat sells`.

---

### Task 2: The map in the Overview tab

**Files:**
- Create: `web/src/lib/seatSales.ts` (+ test), `web/src/components/charts/SeatSalesChart.tsx` (+ test), `web/src/components/charts/shade.ts`
- Modify: `components/charts/{ChartFrame,SlotHeatmap}.tsx`, `components/HallDrawing.tsx`, `lib/overview.ts`, `pages/admin/OverviewPage.tsx` (+ its tests in both languages), `i18n/{en,es}.ts`

**Interfaces:**
- Consumes: Task 1's answer, `planLayout`, `nextSeat`, `SEAT_KEYS`, `seatPath`, `hallName`, `occupancy`, `formatPercent`.
- Produces:
  - `shade(ratio)` moved out of `SlotHeatmap` unchanged.
  - `overviewApi.seats(from, to, hallId?)`, `overviewKeys.seats(from, to, hallId?)`.
  - `rowSales(hall): { row: string; ratio: number }[]` (average of the row's seats, front to back) and `seatSalesSummary(hall): { kind: 'none' } | { kind: 'even'; ratio } | { kind: 'rows'; best; least }`.
  - `ChartFrame` takes an optional `controls` node, drawn under the summary.
  - `HallDrawing` exports the drawing of the screen, so both use it.
  - `SeatSalesChart({ from, to })`, which makes its own request.

- [ ] **Step 1: Failing tests for the functions:** `rowSales` with rows of different length; summary `none` when nothing sold; `even` with one row, or when all rows round to the same percentage; `rows` otherwise, and on a tie the row nearest the screen.
- [ ] **Step 2: Failing chart tests:** texts below in both languages; a never sold seat has no fill and a sold one has the opacity of `shade`; hover, focus and tap show the detail; one tab stop and the arrows follow `nextSeat`; accessible seats keep their mark and say so; the table has one line per seat; one hall → its name as text, several → a labelled select; choosing a hall asks for it; the select always shows the hall of the answer once it arrives, and the one just chosen while it loads.
- [ ] **Step 3: Failing page tests:** the chart is the last one and full width; changing the period asks again and keeps the chosen hall; an error of this request leaves the other charts, with a retry that repeats only this one; loading has its own placeholder of a fixed height; with the page's own empty state the chart is not there.
- [ ] **Step 4:** Implement. Texts:

| | English | Spanish |
|---|---|---|
| Title | Which seats sell best? | ¿Qué butacas se venden más? |
| Summary, rows | Row B sells best, in 80% of screenings, and row F least, in 14% | La fila B es la que más se vende, en el 80 % de las sesiones, y la F la que menos, en el 14 % |
| Summary, even | Every row sells about the same: 40% of screenings | Todas las filas se venden más o menos igual: en el 40 % de las sesiones |
| Summary, none | No seats sold in this hall in this period. | No se vendió ninguna butaca de esta sala en este periodo. |
| Beside the hall | 100 screenings | 100 sesiones |
| Detail | Row C, seat 5 / Sold in 81 of 100 screenings / 81% | Fila C, butaca 5 / Vendida en 81 de 100 sesiones / 81 % |
| Legend | Never sold, Less often, More often, Wheelchair space (existing text) | Nunca vendida, Menos veces, Más veces, (texto existente) |

  With one screening the texts use the singular. The drawing takes between 24 and 36 px from one seat to the next, centred, and scrolls inside its box when it does not fit, starting at its middle. The accessible mark is `--paper` from half sold and `--ink` below.
- [ ] **Step 5:** vitest, `tsc -b`, lint, format check. Commit `feat(web): map the best-selling seats of each hall`.

---

### Task 3: End to end, browser and docs

**Files:**
- Modify: `e2e/tests/overview.spec.ts`, `e2e/tests/layout.spec.ts`, `README.md`

- [ ] **Step 1:** `overview.spec.ts`: the map is there, choosing another hall changes the drawing, and the sum of the table of every hall equals the tickets sold of the headline figures. `layout.spec.ts`: Overview at 375 px does not scroll sideways with the map.
- [ ] **Step 2:** The whole e2e suite on a fresh `seatline-e2e` stack.
- [ ] **Step 3:** With a throwaway stack that has the demo data, look at the map in halls 1, 2 and 3, light and dark, 1280 and 375 px, both languages: detail near every edge of the drawing, focus ring, scrolling inside the box, the select on a phone. Note how long the request takes for 56 days of Hall 1. Save the screenshots in the scratchpad and look at each one.
- [ ] **Step 4:** README: the feature tour, the route, "three charts" → four, the roadmap line for block 12. Commit `docs: describe the best-selling seats map`.
