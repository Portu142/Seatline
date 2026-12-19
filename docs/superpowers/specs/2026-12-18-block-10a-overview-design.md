# Block 10a: Overview tab with charts and CSV export — design

Status: draft for approval (18/12/2026).

## Intent

Block 10 turns the admin console into a panel a cinema manager would take seriously. Portu wants the portfolio to
feel professional, and the manager to see the information they need, with real charts, not tables standing in for
them. Block 10 has four parts, done in this order, each with its own spec, plan and branch:

1. **10a Overview and CSV** (this document).
2. 10b Activity log and failed emails.
3. 10c Editing screenings.
4. 10d Users and roles.

10a answers the questions a manager asks when opening the panel: how much did we take, is it going up or down, which
films fill the hall, and which days and times sell. They can also take the figures away as a spreadsheet.

## Today

- The Sales tab (`SalesPage`, `GET /api/admin/sales?date=`, `SalesQueries.DayAsync`) shows one cinema day.
  - It has totals and a table per screening, with the counter share since block 9.
  - It counts Valid and Used tickets of Paid orders of Scheduled screenings, at the price actually paid.
  - Refunded orders, Cancelled tickets, live holds and cancelled screenings are not sales.
- There is no chart, no chart library and no CSV anywhere.
- There is one hall. Several halls are out of scope ("Next" in the README).
- The demo has one past week (`DemoCatalogSeeder.DaysBack = 7`). There are 4 slots a day (16:00, 18:30, 21:00,
  23:15). `DemoSalesSeeder.TargetFill` already varies fill by time band and weekend.

## Goals

- **A new Overview tab** ("Resumen" / "Overview") with a period selector of last 7 days, last 30 days or last 8
  weeks.
  - Every period is made of whole cinema days and ends **yesterday**, in cinema time.
  - Today is left out on purpose: its later screenings are still selling, and counting them would lower occupancy
    and skew the deltas. Today stays in the Sales tab. The selector says so, for example "Last 7 days (to
    yesterday)". (Call made after the builder check.)
- **Four headline figures for the period:**
  - revenue;
  - tickets sold;
  - average occupancy, weighted: tickets sold ÷ seats offered over the period's Scheduled screenings;
  - counter share, as a percentage of revenue.
  - Each figure carries its change against the previous period of the same length, which ends the day before this
    one starts.
- **Three charts.** Each chart title is the question it answers:
  - **Revenue per day, web and counter.** One stacked bar per cinema day: web on the bottom, counter on top.
  - **Occupancy by film.** One horizontal bar per film, sorted fullest first, labelled with % and "sold / seats".
  - **Occupancy by weekday and time.** A 7 × 4 grid, Monday to Sunday by four time bands. The cell shade is the
    occupancy, and the cell shows the % as text.
- **An Export CSV button.** It downloads the period's sales, one row per screening. The server builds the file.
- **Sixteen weeks of demo history,** so that every view, the 8-week one included, has a fully covered previous
  period to compare with.

## Non-goals

- Charts for anything other than these sales figures: refunds, coupons and ticket types.
- Custom date ranges in the UI. The API takes any range so a later block can add one.
- Comparing with the same period last year.
- Real-time updates. The tab reads on load and when the period changes.
- Per-hall views.
- PDF or Excel export.
- The other parts of block 10.

## Anti-goals (a failure even if it works)

- **Invented or decorative numbers.** No delta without a real previous period. The delta shows "no data for the
  previous period" instead of a number in these cases:
  - **Revenue and tickets:** when the previous value is 0, because a relative change from 0 is meaningless.
  - **Occupancy and counter share:** when the previous period offered no seats. These are differences in percentage
    points, so a previous counter share of 0 % is a valid base.
- **Tables wearing a chart costume, or charts nobody can read without a mouse.** Every chart has a text
  alternative.
- **A chart that disagrees with the Sales tab** for the same day. Both must use the same sale rule.
- **A new dependency.** The charts are hand-written SVG (Portu's choice).
- **A heavier public bundle.** The tab is lazy-loaded like the other admin pages.

## Approaches considered

- **A. Hand-written SVG charts, aggregated by the server.** Chosen by Portu. No dependency, the site's own look in
  light and dark, no weight. It costs more code: tooltips, keyboard focus and text alternatives are ours to build and
  test.
- **B. A chart library such as Recharts.** Axes, legends and tooltips come ready. It adds about 100 KB, has a default
  look to fight, and is a new dependency. Rejected.
- **C. Send raw sales to the browser and aggregate there.** Too much data for 8 weeks, and the CSV would have to
  come from the browser. Rejected.

## Decided design

### Sale rule

Exactly the rule of `SalesQueries.DayAsync`:
- Tickets with status Valid or Used, of Paid orders, of Scheduled screenings.
- Revenue is the price paid, after ticket types and coupons.
- "Counter" means `Order.Provider == "counter"`.
- A screening belongs to the cinema day of its `StartsAt` in `ScreeningOptions.TimeZone` (`CinemaDays`).
- Capacity is the hall's `Rows × SeatsPerRow` per Scheduled screening.
- Extract the shared part instead of copying it, so the Sales tab and the Overview cannot drift apart.

### API

`GET /api/admin/overview?from=YYYY-MM-DD&to=YYYY-MM-DD` (admin role)
- Both dates are cinema days and both are inclusive.
- 400 unless `from ≤ to` and the range is at most 366 days.
- Returns:
  - `from`, `to`;
  - `totals` and `previous`. Each holds `revenue`, `tickets`, `capacity`, `screenings`, `counterRevenue` and
    `counterTickets`. The previous range is the same length and ends the day before `from`;
  - `days[]`: one entry per day of the range, including days without screenings, each with `date`, `webRevenue`,
    `counterRevenue`, `tickets` and `capacity`;
  - `movies[]`: `movieId`, `title` (localised like the Sales tab), `tickets`, `capacity`, `revenue`;
  - `slots[]`: `weekday` (1 = Monday … 7 = Sunday), `band` (0–3), `tickets`, `capacity`, `screenings`. A cell with
    no screenings is absent.
- Time bands use local start time and match the demo fill model:
  - band 0 is before 17:00;
  - band 1 is 17:00–19:59;
  - band 2 is 20:00–22:29;
  - band 3 is 22:30 or later.
  - A screening created at any other time still falls into one of them.

`GET /api/admin/sales.csv?from=&to=` (admin role)
- Same range rules and same sale rule.
- One row per Scheduled screening in the range, oldest first.
- Columns: date, start time, film, seats, tickets sold, occupancy %, revenue, counter tickets, counter revenue.
- **The language follows the request language** (the existing `RequestLanguage`). The web sends its UI
  language as `Accept-Language` (`lib/api.ts`), so the file matches the language on screen, not the browser's:
  - Spanish uses Spanish headers, `;` as separator and a decimal comma, so Spanish Excel opens it directly;
  - English uses `,` and a decimal point.
  - Both are UTF-8 with a BOM and RFC 4180 quoting.
- **Cells that start with `=`, `+`, `-` or `@` get a leading `'`**, so a film title cannot become a spreadsheet
  formula.
- `Content-Disposition: attachment; filename="seatline-sales-<from>_<to>.csv"`.
- The web downloads it with the bearer token through a blob, like `openTicketsPdf`.

### Web

- **The new tab** "Resumen" / "Overview" at `/admin/overview`.
  - It is the first tab and the `/admin` landing.
  - It is lazy-loaded.
  - The period selector is three buttons acting as a segmented control (`aria-pressed`). The default is last 30
    days.
  - Builder's call, marked: placing it before Sell. The landing becomes the manager's view, and the till is one click
    away.
- **Headline figures.**
  - The figures are a row of four. Each has the value, the label and the delta line, for example "▲ 12 % vs previous
    30 days".
  - Each delta line is coloured with the existing verdict tokens and also carries the sign, never colour alone.
  - Occupancy and counter share change in percentage points.
- **Charts.**
  - Each chart is an `<svg viewBox>` that scales to its container. The charts use only the existing colour tokens,
    in light and dark: `ink`, `ticket`, `stub`, `rule` and `paper`. Web and counter need two colours that meet 3:1
    against each other and against the background.
  - Bars and cells are focusable (`tabindex`, arrow keys move along the series). Hover or focus shows a small
    tooltip with the exact figures.
  - Each chart has a one-line visible summary under its title, for example "Saturday was the best day: 1.240 €".
  - Each chart has a "View data" disclosure (`<details>`) with the same figures as a table.
  - The SVG has `role="img"` and an `aria-label` equal to the summary.
  - **Revenue per day:** the axis labels thin out when 30 or 56 bars do not fit.
  - **Occupancy by film:** films with no screenings in the period are left out.
  - **Weekday × time:** empty cells show "—" instead of 0 %.
- **States.**
  - **Loading:** a skeleton shaped like the four figures and the three chart frames.
  - **Error:** the existing `LoadError` pattern with a retry.
  - **Empty period** (no Scheduled screenings): "No screenings in this period. Create them in Screenings." with a
    link, and the charts hidden.
  - **Export:** the button shows progress while it downloads and an error line if it fails.
- **Both languages:** Spanish and English strings in `i18n`. Numbers, money and dates are formatted with the
  existing locale helpers.
- **Mobile:**
  - the figures wrap 2 × 2;
  - the charts keep their aspect;
  - the 56-bar chart may scroll sideways inside its own frame;
  - the page never scrolls sideways.

### Demo history

- **The demo gains 15 more past weeks** before the existing past week, so it holds 16 weeks (112 days) of history
  ending yesterday. That gives the 8-week view a full previous period too.
  - The past weeks get screenings in the same 4 slots and the same films. That is about 420 more screenings,
    seeded once; later starts find them filled and skip them.
  - Their seats are sold with the same `TargetFill` model and the same row shapes as the rest of the seeded sales,
    so the weekend and evening pattern shows in the charts.
  - Pricing follows the existing seeder: the screening's own price, the current Reduced ticket type and the demo
    coupon mix that `PricingPlan` already applies. Prices of the past are not reconstructed.
  - Those tickets are Used, the screenings being in the past.
  - **About 15 % of the history's tickets are counter sales:**
    - sold by `admin@`, in whole orders;
    - Paid with provider "counter", alternating cash and card;
    - with no customer and no address, so there is never an email row;
    - tickets Used.
    - This is a second path next to the current web-order path. The existing four upcoming counter orders stay as
      they are.
- **The existing demo fortnight and its seeding rules stay as they are,** so that existing tests and e2e offsets keep
  their data. How the extra history is seeded (a widened window or a separate step) is the builder's call. It must
  be idempotent and safe on every start, like the other seeders. Seeding must stay quick enough not to delay
  startup noticeably.
- **Past screenings never appear in the public listings,** which only show upcoming screenings. The admin Screenings
  tab already pages by day.

## Left to the builder

- Component split, file names, hook names and query keys.
- The exact delta wording.
- The thinning rule for axis labels.
- The skeleton shape.
- The tooltip placement.
- How the shared sale rule is extracted.
- The seeding mechanism within the rules above.
- Test layout, following the project's habits: xUnit with Testcontainers for the API, and Vitest with the
  `adminTestKit` harness for the web.
- One e2e test that opens the Overview and downloads the CSV.

## README

- Add the Overview to the feature list and the admin section, and the two endpoints to the API table.
- Move "CSV export of sales" out of "Next".
- Add a roadmap line once 10a is done: item 10 stays open until 10d.
