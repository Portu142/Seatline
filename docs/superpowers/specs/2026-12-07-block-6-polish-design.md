# Block 6 — Polish: ready to show

Status: draft for approval · 2026-12-07

## Intent

Seatline is Portu's portfolio project. Blocks 1–5 built a working cinema: billboard, live seat map, holds,
payment, signed QR tickets with email and PDF, door validation and live occupancy. Block 6 makes it look like a
finished product, not a training project, to anyone who opens it: a recruiter skimming the README and clicking
around for two minutes, and an engineer reading the code and the tests. Portu's words: "lo más profesional
posible".

The work comes from an audit on 2026-12-07 (15 screens on desktop 1366 px, mobile 375 px and light theme, plus
Lighthouse). Portu chose to fix **every** finding, low priority included, plus the items already agreed: a sales and
revenue view, an end-to-end purchase test, a showcase README and a prepared (not performed) deployment.

Block 6 ends when the demo runs locally from one command with a cinema that looks alive, every audit finding is
fixed, Lighthouse is ≥ 90 in all four categories on the measured pages, and the README sells the project with
screenshots and a GIF.

## Goals

1. Every audit finding fixed (listed below with what "fixed" means).
2. Box office **Sales** view: tickets sold and revenue per screening and per day.
3. Demo data that makes the cinema look in use: sold seats, past screenings with used tickets.
4. Lighthouse ≥ 90 for performance, accessibility, best practices and SEO, mobile and desktop, on home, login and a
   screening page, measured against the production build served by the web container.
5. A Playwright end-to-end test of the purchase (and the door scan of the bought ticket), running in CI against the
   Docker Compose stack.
6. README rewritten as a showcase; deployment documented and ready for the day Portu deploys.

## Non-goals

- **No deployment and no external accounts** (Render, Neon, Vercel, Stripe). Portu will not create them; anything
  that needs an account stays as documented-but-not-done. Payments stay simulated in the demo.
- No push to GitHub unless Portu asks (CI therefore only proves itself on the first push).
- Phase 2/3 features: ticket types, coupons, refunds by customers, counter sales, CSV export, multiple halls,
  offline door.
- No new visual identity: palette (paper/ink, yellow accent), Archivo type and logo stay. This block applies them
  better; it does not replace them.

## Anti-goals

- Third-party film art, stock photos or real film titles (copyright, and the catalog is fictional on purpose).
- A "demo" that only works on this machine: whatever the README promises must work on a clean clone.
- Polishing by adding decoration: no gratuitous animation, no gradients, no card-everything. Fixes should remove
  friction, not add ornament.
- Weakening tests or the concurrency guarantees to make demo data or E2E easier.

## Constraints

- Stack as today: .NET 10 API (EF Core + Npgsql, SignalR), React 19 + TS + Vite + Tailwind 4 + TanStack Query,
  custom i18n (`es` typed against `en`; every new string in both), Vitest, xUnit v3 + Testcontainers.
- Code, docs and commits in English (Conventional Commits, no attribution trailers).
- Keep accessibility at 100 while changing layouts (keyboard, focus, labels, reduced motion).
- Docker builds in this WSL machine need `--network host` for package restore; CI runs on GitHub's Ubuntu runner.

## Approaches

Considered for the block as a whole:

- **A. Audit first, then a design from the findings** — chosen by Portu. "Professional" is a matter of taste, so he
  decides on real problems he has seen (screenshots) rather than on a list invented up front.
- B. A fixed checklist (sales view, screen review, Lighthouse, E2E, README) implemented directly — faster, but "screen
  review" stays vague and he would see the changes only at the end.

## What changes, by finding

Numbers match the audit (`auditoria.md` in the session notes). Each item says what done looks like.

### High priority

**1. Posters.** Each of the six demo movies gets its own poster, drawn for Seatline as an SVG illustration
(2:3, title set in the poster), stored as static files in the web app (`web/public/posters/<slug>.svg`). The demo
seeder sets `PosterUrl` to them for movies it creates, and also fills `PosterUrl` for existing seeded movies that
still have none (matched by title), so an existing local database gets posters without a reset. Posters must read
as one series (shared grid, type and palette family) yet differ clearly per film, and work on both themes. The
initials placeholder stays for movies created in the admin without a poster URL. Images get explicit width/height
(no layout shift) and `alt` = "Poster: <title>".
*Builder's call:* the illustration of each poster, guided by its synopsis.

**2. Synopsis and film facts.** Billboard rows show poster, title, rating, duration and the synopsis (clamped to
two lines on mobile, three on desktop) next to the session times. The screening page gets a film header: poster,
synopsis, rating, duration, date/time, hall and price, above the seat map (compact on mobile so the map is still
reached quickly).

**3. A cinema in use.** The demo seeder also sells seats, through the same tables real purchases use (Paid orders
with simulated payment ids, Valid tickets with real signed codes), so every screen agrees: seat map, occupancy,
sales, "My tickets", door.
- Fill per screening between about 15 % and 85 %, higher in the evening and at weekends, deterministic per
  screening id (stable across restarts), seats in realistic groups of 1–4 mostly in the middle rows.
- Past screenings (the seeder seeds the last 7 days too, so Sales has history): most tickets Used at plausible times
  before the start; a few unused.
- Buyers are a handful of seeded "audience" accounts that cannot sign in from the demo panel. `customer@` gets a
  small, tidy history: one upcoming order and one past order with used tickets.
- Seeding sales never enqueues ticket emails, never touches screenings that already have real sales, and leaves
  room in every upcoming screening (the 23:15 tonight must still be buyable).
- Runs with the catalog seeding (`Seed:DemoCatalog`), idempotent on every start like the rest of the seeder.
- *How (settled after the builder check):* the seeder writes rows directly, like it already does for screenings,
  one transaction per screening, producing exactly the rows a confirmed purchase produces (sold seat reservations,
  Paid order, tickets with signed codes); the unique indexes still apply, so nothing bypasses the double-booking
  guarantee. Past screenings (last 7 days) are inserted directly too, as the seeder already bypasses admin
  validation. `UsedAt`/`UsedByUserId` for past tickets are written by the seeder (validator account), not through
  the door endpoint.
- *Which screenings:* a screening gets seeded sales only if it has no orders at all (any status) and no live holds.
  Orders of the audience accounts mark a screening as seeded, so no schema change is needed and a restart never
  seeds twice or touches real sales.
- *Audience accounts:* `audience-N@seatline.invalid`, customer role, a random password generated at seed time and
  never stored or shown, not listed in the login panel.

**4. Mobile layout.**
- Header: on narrow screens the logo (with the word "Seatline") and a menu button; navigation, sign-out and theme
  toggle move into a disclosure menu. Desktop unchanged (at most a tidier spacing). Keyboard and screen reader friendly (button with
  `aria-expanded`, closes on Escape and on navigation).
- Box office tables (movies, screenings, occupancy, the new sales view) never overflow the viewport at 375 px:
  rows become stacked blocks on small screens, every action still visible.

**5. Sales and revenue.** A fourth box office tab, **Ventas / Sales**, with the same day picker as the other tabs
(also allowing the past 7 days):
- Day totals: tickets sold, revenue, average occupancy.
- Per screening: time, film, tickets sold / capacity, occupancy %, revenue.
- Revenue counts Paid orders only (refunded or cancelled orders excluded); amounts in euros in the user's locale.
  Sold = tickets of Paid orders that are not Cancelled (Valid + Used); live holds are not sales. Revenue = the
  price paid for those tickets. Day average occupancy = total sold ÷ total capacity of the day's scheduled
  screenings (weighted, not a mean of percentages).
- New admin endpoint (Admin policy) returning the day's figures; covered by integration tests including a refunded
  order and a cancelled ticket.
- Updates live like Occupancy when a sale happens: on the existing `OccupancyChanged` message the tab refetches;
  the message payload does not change.
*Builder's call:* chart or no chart. A plain bar per screening (like Occupancy) is enough; no chart library.

**6. README.** Covered under "README and repository" below.

### Medium priority

**7. Performance (mobile 70–78 → ≥ 90).**
- nginx serves gzip for text assets (JS, CSS, SVG, JSON, HTML).
- Route-level code splitting: admin, door (with the QR reader and its WASM), tickets/QR dialog and PDF/email viewer
  load only when visited.
- The billboard reserves its space while loading (skeleton matching the final rows) so nothing shifts; CLS < 0.1.
- `robots.txt` served (allow all), so SEO stops failing on it.
- Fonts: preload the display face if Lighthouse flags it.

**8. Footer.** States the truth for a demo: "Demo project: no real money is charged." (and Spanish), independent of
payment mode.

**9. My tickets.**
- A ticket of a screening that has ended and was never used shows "Not used" (not "Valid"); used shows "Used".
  Display only; door rules unchanged.
- Past screenings: QR button becomes secondary; the past list shows the 3 most recent screenings and a "Show older"
  button.
- Several orders for one screening: one PDF button per order labelled by purchase time ("PDF · bought 2 Dec,
  18:04"), never an internal id.

**10. Human error messages.** Network failures, server errors and rate limits show a sentence for people
("Couldn't reach Seatline. Check your connection and try again.") with a retry button where the screen can retry;
technical text goes to the console only. Applies to every place that currently interpolates a raw error message.

**11. Buying on mobile.** Below the desktop breakpoint, once at least one seat is selected, a bar fixed to the
bottom shows the chosen seats, total, countdown (when held) and the main button (Continue / Pay). The seat map opens
scrolled to its centre, and the "scroll sideways" hint stays.

**12. Countdown.** Never shows more than the hold length: compute from the server's expiry corrected by the
server/client clock offset, clamped to 10:00.

### Low priority

**13. Age rating labels** come from one place, same text everywhere (billboard, screening, admin): e.g. "All ages"
/ "Todos los públicos" and "12+", "16+"… with the admin form showing the same labels. The set is closed to the
Spanish ratings already used (TP, 7, 12, 16, 18); the admin form becomes a select; any other stored string is shown
as-is (no data migration).

**14. Demo accounts** get person names that read well in both languages (e.g. customer "Lucía Ortega", admin "Daniel
Ruiz", validator "Sara Núñez"). The login panel keeps role labels (Customer / Box office / Door staff). Existing
databases are updated on start.

**15. Door page** gets a visible page title like every other page, without pushing the scanner below the fold on
mobile.

**16. My account** gains useful content: next screening with a link to its tickets, number of upcoming tickets, and
role shortcuts (box office / door) for staff.

## Testing

- Unit/component tests (Vitest) for new web logic: countdown clamp, ticket display status, error message mapping,
  sales formatting.
- API integration tests for the sales endpoint and for the demo sales seeder (deterministic fill, no emails, leaves
  free seats, skips screenings with real sales, idempotent).
- **E2E (Playwright, Chromium):** customer signs in, picks two seats, pays (simulated), sees the confirmation and
  "My tickets"; then a validator scans one of those tickets via the manual field and gets **Valid**, and a second
  scan gets **Already used**. Runs headless in a new CI job against the Docker Compose stack built from the repo
  (which also proves the clean-clone `docker compose up --build`). Locally runnable with one npm script.
  The E2E stack starts with demo users but **without** the demo catalog (fresh database); the test creates its own
  movie and a screening starting in ~10 minutes through the admin API, so it is independent of the time of day,
  the door opening window and the seeded fill.
- Lighthouse: a local script (not a CI gate) runs the three pages on mobile and desktop against the web container;
  the pass criterion is every category ≥ 90 on all six runs, and the scores are recorded in the README.
- Existing local databases: demo account names are updated only while they still hold the old default names;
  posters are filled only where `PosterUrl` is empty and the title matches a seeded title.

## README and repository

- Top of README: one-line pitch, hero screenshot, the GIF (choosing seats → paying → ticket), "Run it in one
  command", demo accounts. Remove the "Work in progress" banner.
- A short feature tour with 3–4 screenshots (billboard, seat map, door verdict, box office), light and dark where it
  helps.
- Keep the technical sections (hard problems, diagrams, ADRs) after the tour.
- Screenshots and GIF generated by a script (Playwright) so they can be regenerated after UI changes; stored in
  `docs/media/`.
- Deployment: `docs/deployment.md`, `render.yaml` and `vercel.json` brought up to date with every setting added in
  blocks 4–6, and a README "Deploy your own" section. Nothing is deployed.
- Verify `docker compose up --build` from a clean clone; if the in-container package restore problem seen on this
  machine is environmental, document the workaround; if it's in the repo, fix it.
- Roadmap: block 6 ticked.

## Decided by Portu

- Audit first, then fix everything found, low priority included (2026-12-07).
- No external accounts; deployment prepared only; demo stays local with simulated payments.
- Sales and revenue view in this block (MVP gap).

## Calls made for this design (Portu can overrule)

- Posters as original SVG illustrations in the repo; placeholder kept for admin-created movies.
- Sales as a fourth box office tab, not merged into Occupancy; no chart library.
- Seeded sales through real orders/tickets, bought by hidden audience accounts; the seeder also covers the last 7
  days.
- Neutral footer text instead of mode-dependent text.
- Mobile header as a disclosure menu; mobile purchase as a fixed bottom bar.

## Left to the builder

Poster artwork; exact copy within the voice already used; skeleton design; stacked-row layouts; how the E2E job
starts the stack; how the GIF is produced; Lighthouse tooling.
