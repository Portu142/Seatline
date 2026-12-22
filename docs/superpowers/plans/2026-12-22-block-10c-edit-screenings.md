# Block 10c Editing Screenings Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An admin can edit a Scheduled screening (time, price, and the film when nothing is sold or held); moving a
screening with buyers emails each buyer the new time and keeps their normal right to cancel.

**Architecture:**
- The API gets `PUT /api/admin/screenings/{id}`. It decides every rule under the hall advisory lock and the screening
  row lock, writes a `screening.updated` activity entry and one `Rescheduled` outbox row per buyer in the same
  transaction.
- The outbox gets a third kind, `Rescheduled`, whose body is rendered when written; the 10b Emails tab lists and
  retries it.
- The web reuses `ScreeningForm` in an edit mode from the Screenings tab, with a confirmation that states who will be
  told.

**Tech Stack:** .NET 10, EF Core and Npgsql, xUnit v3 with Testcontainers; React 19, TypeScript, TanStack Query,
Vitest with `adminTestKit`; Playwright.

**Spec:** `docs/superpowers/specs/2026-12-22-block-10c-edit-screenings-design.md`

## Global Constraints

- **No new NuGet or npm dependency.** One EF migration (`AddRescheduledNotices`): narrows the `OutgoingEmails` unique
  index on (OrderId, Kind, RefundId) to Confirmation and Cancellation rows, and adds nullable `PreviousStartsAt`
  (timestamptz) to `OutgoingEmails`.
- **What can be edited:**
  - Scheduled, not started, nothing sold or held: movie, time (new start in the future), price.
  - Scheduled, not started, with buyers: time only if neither the current nor the new start is too late by
    `CancelRules.IsTooLate(start, now, Cancellation:Window)` (exactly `start − window` is allowed); price yes; movie
    no.
  - Started (`now >= StartsAt`) or Cancelled: nothing.
- **Buyer (one canonical query):** a Paid order of the screening with at least one ticket not Cancelled, online or
  counter. Refunding and Refunded orders are not buyers. `has_sales`, `paidOrders`, the form's counts and the notices
  all use it.
- **Movie change refused** when the screening has any Sold or Held seat reservation (409 `has_sales`).
- **API:** `PUT /api/admin/screenings/{id}` body `{ movieId, startsAt, price }` (create's validation: price
  0.50–50.00, start in the future). 200 with the updated screening; 404; 400 ValidationProblem; 409 with a `reason`
  extension: `screening_started`, `screening_cancelled`, `has_sales`, `too_close`, `overlap` (create's message naming
  the clash). An edit that changes nothing is a 200 with no entry and no email.
- **Locks:** hall advisory lock (`AdvisoryLocks.AuditoriumSchedule`) first, then the screening row `FOR UPDATE`;
  every rule is decided after both, against the injected clock. `EndsAt` = start + movie duration +
  `CleaningMinutes`. The overlap check excludes the screening itself.
- **Notice:** outbox kind `Rescheduled`, one row per buyer with an address (online: the address the confirmation
  uses; counter: `CustomerEmail`, none when null), written in the move's transaction, body rendered at write time in
  the order's language, `PreviousStartsAt` = the time the customer last heard of. A move first withdraws the order's
  still-Pending `Rescheduled` rows and takes the earliest withdrawn row's `PreviousStartsAt` as its own. A failed
  notice never cancels or refunds anything.
- **Notice copy:** subject en "Your screening of {film} has a new time", es "Tu sesión de {película} cambia de hora";
  before and after date/time in cinema time, the hall, the live tickets with QR codes; online: "You can cancel online
  for a full refund until {new start − window}" / "Puedes anular la compra en línea y recuperar todo el dinero hasta
  el {fecha}" with a link to `{Web:BaseUrl}/orders/{orderId}` (use the route the confirmation's "my tickets" link
  uses if it differs); counter: "Ask at the box office if this time does not suit you" / "Si la nueva hora no te
  viene bien, pregunta en taquilla".
- **Pending confirmation at move time:** re-rendered with the new time in the move's transaction; the notice is still
  written. A Failed confirmation is left alone.
- **Whole-order cancels withdraw** the order's Pending `Rescheduled` rows (in `CancelPaidAsync`, where the order
  closes). Partial cancels do not.
- **Activity:** action `screening.updated`, category screenings, label = film title (the new one), `Data`:
  `{ "changes": [ { "field", "before", "after" } ], "notified": int }`; fields `movie` (titles), `startsAt` (ISO
  instants), `price` (numbers); only changed fields listed.
- **Emails tab:** kind value `rescheduled` (label "Time change notice" / "Aviso de cambio de hora"), outcome
  `notToldTime` for a Failed one ("The customer has not been told the new time." / "El cliente no sabe la nueva
  hora."), retry accepts `Cancellation` and `Rescheduled` (409 `not_a_cancellation` stays the code for a
  confirmation), the tab count counts Failed `Cancellation` and `Rescheduled` rows.
- **Admin list:** `AdminScreeningDto` gains `BuyersWithoutEmail` (int; buyers that are counter orders with no
  `CustomerEmail`); `PaidOrders` uses the canonical buyer query.
- **Admin only:** the controller's existing `[Authorize(Policy = AuthPolicies.Admin)]`; `RoleAccessTests` covers the
  PUT.
- **Copy:** Spanish and English in `web/src/i18n/{es,en}.ts`; Spanish says "sesión"; money via the existing euro
  formatter; times in cinema time (Europe/Madrid), as the Screenings tab already shows them.
- **Tests share one database** (`ApiCollection`): each API test creates its own screenings at a unique future time
  and filters every assertion by its ids.
- **Conventional Commits, English, no trailers; new files mode 100644.**

## Review Focus

- **Double submit:** two identical PUTs in a row (a double click) → the second is a no-change 200: one entry, one set
  of notices. Test in Task 2.
- **Cinema time in the form:** an admin whose device is not in Europe/Madrid edits a screening → the form is filled
  with the cinema-time date and time, and saving unchanged sends the same instant. Test in Task 5.
- **DST:** moving a screening across the October/March change → `EndsAt`, the notice's before/after and the 2 h rule
  use real instants and show cinema-local times. Test in Task 3.
- **Partially cancelled order:** its notice lists only its live tickets, and an order whose every ticket was cancelled
  gets none. Test in Task 3.
- **Sale during the form:** the admin opened the form when nothing was sold; a sale commits before Save → a movie
  change is refused (`has_sales`) and a time change follows the buyer rule. Test in Task 2.

---

### Task 1: Rescheduled notices in the outbox and the Emails tab API

**Files:**
- Modify: `api/src/Seatline.Api/Emails/OutgoingEmail.cs` (kind `Rescheduled`, `PreviousStartsAt`),
  `Data/AppDbContext.cs` (filtered index), `Emails/TicketEmailComposer.cs`, `Emails/EmailOutboxSender.cs`,
  `Emails/AdminEmailQueries.cs`, `Emails/EmailViewer.cs` if it branches on kind
- Create: `Emails/RescheduleEmailRenderer.cs`, migration `AddRescheduledNotices`
- Test: `api/tests/Seatline.Api.Tests/RescheduleEmailTests.cs`, extend `AdminEmailsTests.cs`, `SchemaTests` if it
  checks indexes

**Interfaces:**
- Produces: `OutgoingEmailKind.Rescheduled`; `OutgoingEmail.PreviousStartsAt` (`DateTimeOffset?`);
  `TicketEmailComposer.ComposeRescheduled(TicketDocument doc, DateTimeOffset previousStartsAt, bool sendingEnabled,
  DateTimeOffset now) : OutgoingEmail` (Kind Rescheduled, rendered Subject/HtmlBody/TextBody, `PreviousStartsAt`
  set, `To` and `Language` from the document, Status as `Compose` sets it).

- [ ] **Step 1: Write failing tests.** `RescheduleEmailTests`: English and Spanish subjects exactly as in Global
  Constraints; the body shows the previous and the new cinema-local time, the hall and one QR per live ticket; the
  online body has the cancel-until line with the date `newStart − 2 h` and the order link; a counter order's body
  has the box-office line and no link; values are HTML-encoded. `AdminEmailsTests`: a Failed `Rescheduled` row is
  listed with kind `rescheduled` and outcome `notToldTime`, counts in `failedNotices`, can be viewed, and its retry
  returns 204 and writes `email.retried`; a retry of a Failed confirmation still returns 409 `not_a_cancellation`;
  two `Rescheduled` rows for the same order can both be inserted.
- [ ] **Step 2: Run** `dotnet test --filter "RescheduleEmailTests|AdminEmailsTests"` → fails to compile.
- [ ] **Step 3: Implement** the kind, column, filtered index and migration; the renderer in the style of
  `CancellationEmailRenderer`/`TicketEmailRenderer`; `ComposeRescheduled`; the sender sends a `Rescheduled` row's
  stored body as it does a confirmation's (no "no email, no charge" handling for it); the admin queries' kind,
  outcome, count and retry rules.
- [ ] **Step 4: Run** the filtered tests plus `EmailSenderTests`, `CancellationEmailTests`, `TicketEmailTests` →
  pass; full API suite green.
- [ ] **Step 5: Commit** `feat(api): add time change notices to the email outbox`.

### Task 2: Edit endpoint, rules and activity entry

**Files:**
- Modify: `api/src/Seatline.Api/Controllers/AdminScreeningsController.cs`, `Catalog/CatalogContracts.cs`
  (`UpdateScreeningRequest`, `AdminScreeningDto.BuyersWithoutEmail`), `Activity/ActivityActions.cs`
- Create: `Catalog/ScreeningBuyers.cs`
- Test: `api/tests/Seatline.Api.Tests/ScreeningEditTests.cs`, extend `RoleAccessTests.cs`, `ActivityCatalogTests` or
  `ActivityOrderTests` only if they enumerate codes

**Interfaces:**
- Produces: `PUT /api/admin/screenings/{id}`; `UpdateScreeningRequest(Guid MovieId, DateTimeOffset StartsAt, [Range
  0.50–50.00] decimal Price)`; `ScreeningBuyers.Of(AppDbContext db, Guid screeningId) : IQueryable<Order>` (the
  canonical buyer query); `ActivityActions.ScreeningUpdated = "screening.updated"`; response = the same DTO create
  returns.
- This task writes no notices: `notified` is 0 here; Task 3 fills it.

- [ ] **Step 1: Write failing tests** in `ScreeningEditTests`, one per row of the edit table and per 409 reason:
  unsold screening changes movie, time and price (200, `EndsAt` recomputed from the new film); with a Paid order:
  movie change → 409 `has_sales`, price change → 200, move with both starts > 2 h away → 200, move whose new start
  is within 2 h → 409 `too_close`, move of a screening starting within 2 h → 409 `too_close`, a move to exactly
  `now + 2 h` → 200 (fake clock); a live hold and no sale: movie change → 409 `has_sales`; started → 409
  `screening_started`; cancelled → 409 `screening_cancelled`; overlap with another screening → 409 `overlap` with
  the clash in the message; moving into its own old slot shifted by 10 min → 200 (self excluded); unknown id → 404;
  price 0.49 → 400; past start → 400; no-change PUT → 200, no entry; two identical PUTs → one entry; a refused edit
  writes no entry; the entry's `Data.changes` lists only changed fields with titles, ISO instants and numbers, and
  `notified` 0; a Refunded order does not count as a buyer (movie change allowed); a sale committed after the test
  read the list but before the PUT makes a movie change 409 `has_sales`; `BuyersWithoutEmail` counts counter buyers
  without an address. `RoleAccessTests`: customer, validator, anonymous get 403/403/401 on the PUT.
- [ ] **Step 2: Run** `dotnet test --filter ScreeningEditTests` → fails (405/404).
- [ ] **Step 3: Implement.** Lock order and its comment as in Global Constraints; validation as create; rules in the
  table's order: 404, cancelled, started, no-change, movie with reservations, time with buyers, overlap; the entry
  added before the single save; `PaidOrders` and `BuyersWithoutEmail` in the list from `ScreeningBuyers`.
- [ ] **Step 4: Run** the new tests plus `ScreeningTests`, `ScreeningCancelRefundTests`, `ActivityOrderTests` →
  pass; full API suite green.
- [ ] **Step 5: Commit** `feat(api): edit screenings`.

### Task 3: Notify buyers when a screening moves

**Files:**
- Modify: `api/src/Seatline.Api/Controllers/AdminScreeningsController.cs` (or a new
  `Catalog/ScreeningReschedule.cs` it calls), `Payments/PaymentEventHandler.cs` (`CancelPaidAsync` withdraws)
- Test: `api/tests/Seatline.Api.Tests/ScreeningRescheduleTests.cs`

**Interfaces:**
- Consumes: `ComposeRescheduled` (Task 1), `ScreeningBuyers.Of` and the PUT (Task 2), `TicketDocuments.LoadAsync`.

- [ ] **Step 1: Write failing tests:** a move writes one Pending `Rescheduled` row per buyer with an address: an
  online buyer (to the confirmation's address, in the order's language), a counter buyer with `CustomerEmail`, none
  for a counter buyer without one, none for a Refunded order, none for an order whose tickets are all cancelled; a
  partially cancelled order's notice lists only its live tickets; `PreviousStartsAt` is the old start; the entry's
  `notified` equals the rows written; a price-only edit writes none; a second move before the first is sent withdraws
  the first and keeps the original `PreviousStartsAt`; a second move after the first was sent writes a new row whose
  `PreviousStartsAt` is the first move's new time; a still-Pending confirmation is re-rendered with the new time and
  the notice is still written; a Failed confirmation is unchanged; a customer whole-order cancel withdraws the
  Pending notice, a partial cancel does not; cancelling the screening withdraws all Pending notices; a move across
  the last Sunday of March keeps `EndsAt` and the notice times right; a refused move writes no rows.
- [ ] **Step 2: Run** `dotnet test --filter ScreeningRescheduleTests` → fails.
- [ ] **Step 3: Implement** inside the edit's transaction after the rules pass: withdraw Pending `Rescheduled` rows of
  the buyers, compose and add the new rows, re-render Pending confirmations, set `notified`; in `CancelPaidAsync`,
  where the order closes, withdraw its Pending `Rescheduled` rows next to the existing confirmation withdraw.
- [ ] **Step 4: Run** the new tests plus `ScreeningEditTests`, `BoxOfficeOrderCancelTests`,
  `PartialCancellationTests`, `EmailUndeliverableTests`, `ScreeningCancelRefundTests` → pass; full API suite green.
- [ ] **Step 5: Commit** `feat(api): tell buyers when a screening moves`.

### Task 4: Activity sentence and Emails tab texts (web)

**Files:**
- Modify: `web/src/lib/activity.ts`, `web/src/lib/adminEmails.ts`, `web/src/i18n/{en,es}.ts`, their tests
  (`activity.test.ts`, `EmailsPage*.test.tsx`, `adminEmails.test.ts`)

**Interfaces:**
- Consumes: `screening.updated` Data (Task 2/3), kind `rescheduled` and outcome `notToldTime` (Task 1).

- [ ] **Step 1: Write failing tests:** `describeEntry` for `screening.updated` gives en "{who} changed the screening
  of {film} on {date}" and es "{who} cambió la sesión de {película} del {fecha}", with " and notified {n} buyers" /
  " y avisó a {n} compradores" when `notified > 0` (singular for 1: "buyer" / "comprador"); the change rows show
  `startsAt` as cinema-local date and time, `price` in euros, `movie` as titles, with labels Time/Price/Film and
  Hora/Precio/Película; the Emails page shows kind "Time change notice" / "Aviso de cambio de hora", the
  `notToldTime` text, and a Retry button on a Failed rescheduled row.
- [ ] **Step 2: Run** `npx vitest run src/lib/activity.test.ts src/pages/admin/EmailsPage` → fails.
- [ ] **Step 3: Implement** the sentence, field labels and value formatting, the email kind and outcome texts, and
  Retry for `rescheduled`.
- [ ] **Step 4: Run** full vitest, `npx tsc -b`, `npx oxlint` → green.
- [ ] **Step 5: Commit** `feat(web): show screening edits and time change notices`.

### Task 5: Edit a screening from the Screenings tab

**Files:**
- Modify: `web/src/pages/admin/ScreeningsPage.tsx`, `ScreeningForm.tsx`, `web/src/lib/catalog.ts`
  (`updateScreening`, `AdminScreening.buyersWithoutEmail`), `web/src/i18n/{en,es}.ts`
- Test: `ScreeningsPage.test.tsx`, a new `ScreeningForm.test.tsx` (and `.es.test.tsx` for the Spanish copy)

**Interfaces:**
- Consumes: PUT and 409 reasons (Task 2), `paidOrders`, `soldSeats`, `buyersWithoutEmail` in the list.
- Produces: `catalogApi.updateScreening(id: string, input: CreateScreeningInput) : Promise<Screening>`;
  `ScreeningForm` prop `screening?: AdminScreening` (edit mode when present).

- [ ] **Step 1: Write failing tests:** a Scheduled, not started row has "Edit"/"Editar" next to Cancel; started and
  cancelled rows have neither; Edit opens the form titled "Edit screening" / "Editar sesión", filled with the film,
  the cinema-local date and time (test with a device time zone other than Europe/Madrid) and the price; with buyers
  the film select is disabled with "It has sales; to change the film, cancel it and create a new one." / "Tiene
  ventas; para cambiar la película, cancélala y crea otra."; a time change with buyers asks for confirmation with
  "{n} seats are sold to {m} buyers. {k} will get an email with the new time." / "{n} butacas vendidas a {m}
  compradores. {k} recibirán un correo con la nueva hora." plus, when `buyersWithoutEmail > 0`, "{j} counter
  purchases have no email: tell them at the box office." / "{j} compras de taquilla no tienen correo: avísales en
  taquilla."; a time within 2 h of now or of the current start, with buyers, shows "With sales, a screening can only
  be moved more than 2 hours before it starts." / "Con ventas, solo se puede mover una sesión a más de 2 horas de su
  inicio." and disables Save; a price change with buyers shows "The new price applies to new sales only." / "El nuevo
  precio solo se aplica a las ventas nuevas."; after a save the list refreshes and a status says "Saved." /
  "Guardado." or "Saved. {k} buyers will be told." / "Guardado. Se avisará a {k} compradores."; each 409 reason maps
  to a message in both languages and `overlap` shows the server's message; saving unchanged sends the same instant.
- [ ] **Step 2: Run** `npx vitest run src/pages/admin/Screening` → fails.
- [ ] **Step 3: Implement** edit mode in `ScreeningForm` (same fields and schema; the "in the future" check stays;
  the 2 h check only with buyers), the Edit button and status in `ScreeningsPage`, `updateScreening`.
- [ ] **Step 4: Run** full vitest, tsc, lint → green. Take desktop and 375 px screenshots of the form in edit mode
  with sales, light and dark, against the dev stack.
- [ ] **Step 5: Commit** `feat(web): edit screenings from the screenings tab`.

### Task 6: README and end-to-end test

**Files:**
- Modify: `README.md` (a "Editing screenings" section and the roadmap line "10c: editing screenings (done
  DD/MM/2026)")
- Create: `e2e/tests/edit-screening.spec.ts`

- [ ] **Step 1: Write** the e2e: an admin creates a screening for a future day, edits its price and time, sees the
  row updated, and sees "changed the screening of" in the Activity tab. It must work on a stack without demo data.
- [ ] **Step 2: Write** the README section: what can be edited and when (the table), the 2 h rule and why, the time
  change notice (who gets it, withdrawals, retry in Emails), that a price change applies to new sales only, and how to
  try a move against the demo (pick a sold screening more than 2 h away, then see Mailpit and Emails).
- [ ] **Step 3: Run** the full e2e suite on a fresh `seatline-e2e` stack (procedure in the environment notes) →
  green; restart the dev stack afterwards.
- [ ] **Step 4: Commit** `docs: describe editing screenings` and `test(e2e): cover editing a screening`.
