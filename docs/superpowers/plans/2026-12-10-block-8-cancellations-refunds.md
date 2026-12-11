# Block 8 — Customer Cancellations and Refunds Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A customer cancels a whole Paid order until 2 h before the screening and gets everything back; the box office cancels a not-yet-started screening with sales and every buyer is refunded; both send a cancellation email.

**Architecture:** Generalize the existing "no email, no charge" path in `PaymentEventHandler` into one locked "cancel a Paid order with reason X" operation (tickets Cancelled + order Refunding + cancellation email queued, committed together; then seat release for customer cancels; then the existing two-phase refund). Three callers: the customer endpoint, the screening cancel (after its commit, off the request) and the sweeper. The outbox gains a `Kind` so an order can have a confirmation and a cancellation email.

**Tech Stack:** .NET 10, EF Core + Npgsql, xUnit v3 + Testcontainers, `FakeTimeProvider`; React 19 + TypeScript, TanStack Query, Vitest; Playwright.

**Spec:** `docs/superpowers/specs/2026-12-10-block-8-cancellations-refunds-design.md`

## Global Constraints

- Code, comments, docs and commits in English; Conventional Commits; no attribution trailers; new files mode 100644 (`chmod 644` anything copied from `/mnt/c`).
- Every user-visible string in English and Spanish (`web/src/i18n/en.ts`, `es.ts`; API emails by order language). The web never shows a server sentence; it translates `reason` codes.
- DTO changes are add-only (new members with defaults, appended last).
- Lock order unchanged: order row lock → `AdvisoryLocks.HoldPayment(holdId)` → reservation locks (own connection). No new lock types. No gateway call while any lock is held.
- Cancellation window: setting `Cancellations:Window` (`TimeSpan`), default `02:00:00`. A cancel is allowed while `now <= StartsAt - Window`.
- Refund in full: the gateway refund is the existing `RefundAsync(paymentId, RefundKey(orderId))` — the full payment.
- Refund reasons: new `RefundReasons.CustomerCancelled = "customer_cancelled"`; the screening path reuses the existing `RefundReasons.ScreeningCancelled = "screening_cancelled"`.
- Customer refusal: HTTP 409, title `"Order cannot be cancelled."`, problem extension `reason` ∈ `not_paid`, `confirming`, `too_late`, `ticket_used`, `screening_cancelled`. Someone else's or an unknown order: 404 `"Order not found."` (same as `GET`).
- Screening cancel after start: HTTP 409, title `"Screening has started."`, extension `reason: screening_started`.
- Used tickets are never refunded by a customer cancel or "no email, no charge"; the screening cancel refunds orders with Used tickets (Used stay Used, Valid become Cancelled).
- Seats are released for `customer_cancelled` (and `email_undeliverable`, as today), never for `screening_cancelled`.
- No new NuGet or npm packages.

## Review Focus

1. **Cancel racing a door scan** — exactly one wins: either the ticket is Used and the cancel answers `ticket_used` with nothing changed, or the order is Refunding and the scan says cancelled. Test in Task 3.
2. **Double tap / two tabs** — 10 parallel cancels of one order produce one Refunding transition, one refund call, one cancellation email; the others get `not_paid` (409) or the already-cancelled DTO, never 500. Test in Task 4.
3. **Confirmation email still in flight** — a cancel while the confirmation is Pending is refused (`confirming`); a screening cancel withdraws it so it is never sent and can never trigger "no email, no charge" later. Tests in Tasks 3 and 4.
4. **Box office cancels with many orders and a failing gateway** — the request returns promptly with the screening Cancelled; orders whose refund failed stay Refunding and the sweeper finishes them; a crash before an order was even cancelled is finished by the new sweeper step. Test in Task 5.
5. **Boundary of the 2 h window and of the start** — exactly `StartsAt - 2h` is allowed, one minute later is `too_late`; screening cancel one minute before start allowed, one minute after refused. Tests in Tasks 4 and 5.

---

### Task 1: Outbox kinds, withdrawn emails, options and reason constants

**Files:**
- Create: `api/src/Seatline.Api/Payments/CancellationOptions.cs`
- Modify: `api/src/Seatline.Api/Emails/OutgoingEmail.cs`, `api/src/Seatline.Api/Data/AppDbContext.cs` (OutgoingEmail config), `api/src/Seatline.Api/Payments/Order.cs` (`RefundReasons`), `api/src/Seatline.Api/Program.cs` (options binding), `api/src/Seatline.Api/Emails/EmailOutboxSender.cs`, `api/src/Seatline.Api/Controllers/OrdersController.cs` (`Email`), `api/src/Seatline.Api/Payments/OrderLifecycle.cs` (`CancelUndeliverableAsync` query), `api/src/Seatline.Api/Tickets/TicketBackfill.cs`
- Create: migration `AddEmailKindAndCancellations` under `api/src/Seatline.Api/Data/Migrations/`
- Test: `api/tests/Seatline.Api.Tests/SchemaTests.cs`, `EmailSenderTests.cs`

**Interfaces:**
- Produces:
  - `public enum OutgoingEmailKind { Confirmation, Cancellation }`; `OutgoingEmail.Kind` (default `Confirmation`), stored as string, max length 16.
  - `OutgoingEmailStatus.Withdrawn` — final: "the order was cancelled before this email was sent"; the sender never picks it up.
  - Unique index on `(OrderId, Kind)` replacing the unique index on `OrderId`.
  - `RefundReasons.CustomerCancelled = "customer_cancelled"`.
  - `public sealed class CancellationOptions { public const string SectionName = "Cancellations"; public TimeSpan Window { get; init; } = TimeSpan.FromHours(2); }` bound like `PricingOptions`.

- [ ] **Step 1: Write the failing tests**
  - `SchemaTests.Outgoing_emails_are_unique_per_order_and_kind`: inserting a Confirmation and a Cancellation row for one order succeeds; a second Confirmation for it throws `DbUpdateException` (unique violation).
  - `SchemaTests.Existing_email_rows_are_confirmations`: a row inserted without setting `Kind` reads back `Kind == Confirmation`.
  - `EmailSenderTests.A_failed_cancellation_email_does_not_cancel_the_order`: a Paid order with a Sent confirmation and a Pending Cancellation row whose SMTP send always fails; after `EmailRetry.MaxAttempts` attempts the cancellation row is `Failed`, the undeliverable handler was not called (recording fake), the order is still Paid.
  - `EmailSenderTests.A_withdrawn_email_is_never_sent`: a `Withdrawn` row with `NextAttemptAt` in the past is not claimed by a sender pass (the SMTP fake records zero sends).
- [ ] **Step 2: Run them and see them fail**
  Run: `cd api && dotnet test --filter "FullyQualifiedName~SchemaTests|FullyQualifiedName~EmailSenderTests"` — Expected: compile errors / failures on the new members.
- [ ] **Step 3: Implement**
  - Add the enum member, property, index change and migration. The migration backfills nothing (the column default is `'Confirmation'`).
  - In `EmailOutboxSender`, call `IEmailUndeliverableHandler.HandleEmailUndeliverableAsync` on final failure only when `email.Kind == Confirmation`; for a Cancellation row log a warning `"The cancellation email of order {OrderId} could not be delivered."` and stop.
  - Filter to `Kind == Confirmation`: `OrdersController.Email`, the `OrderLifecycle.CancelUndeliverableAsync` query, `TicketBackfill`'s `!Any` check.
  - Add `Cancellations:Window` `"02:00:00"` to `appsettings.json` and document it next to the other settings in `docs/deployment.md`.
- [ ] **Step 4: Run the whole API suite** — `cd api && dotnet test` — Expected: all pass (474 + new).
- [ ] **Step 5: Commit** — `feat(api): add email kinds, withdrawn emails and cancellation settings`

---

### Task 2: Cancellation email content

**Files:**
- Create: `api/src/Seatline.Api/Emails/CancellationEmailRenderer.cs`
- Modify: `api/src/Seatline.Api/Emails/TicketEmailComposer.cs`, DI registration in `Program.cs`
- Test: `api/tests/Seatline.Api.Tests/CancellationEmailTests.cs`

**Interfaces:**
- Consumes: `TicketDocument`, `TicketLine` (Tickets/TicketDocuments.cs), `TicketEmailRenderer.Labels(doc)` and `TicketEmailRenderer.Price(doc, amount)` for the show labels and money format, `OutgoingEmailKind` (Task 1).
- Produces:
  - `public interface ICancellationEmailRenderer { RenderedEmail Render(TicketDocument doc, string refundReason); }` and `CancellationEmailRenderer` implementing it (registered singleton).
  - `TicketEmailComposer.ComposeCancellation(TicketDocument doc, string refundReason, bool sendingEnabled, DateTimeOffset now) -> OutgoingEmail` — same Pending/NotSent rule and render-failure handling as `Compose`, `Kind = Cancellation`.

- [ ] **Step 1: Write the failing tests** (pure, no database; build a `TicketDocument` with two tickets: General 8.50 and Reduced 6.38 paid, no coupon; and one with coupon `ESTRENO10`, paid 7.65 + 5.74, discount 1.49)
  - `English_customer_cancellation`: subject `"Purchase cancelled: {movie}"`; HTML and text contain the movie, hall, local start (same format as the confirmation), each seat as `"Row {row}, seat {number} · {type}"`, the line `"You cancelled this purchase."`, `"Refunded: " + TicketEmailRenderer.Price(doc, 14.88m)` (sum of paid prices), and `"The money goes back to the card you paid with."`; no QR placeholder.
  - `Spanish_screening_cancellation`: subject `"Compra cancelada: {movie}"`; contains `"El cine ha cancelado esta sesión."`, `"Reembolsado: " + TicketEmailRenderer.Price(doc, 13.39m)` (coupon case, sum of paid prices), `"El dinero vuelve a la tarjeta con la que pagaste."`.
  - `Compose_cancellation_sets_kind_and_status`: `Kind == Cancellation`; `Pending` when sending is enabled, `NotSent` when not.
- [ ] **Step 2: Run them and see them fail** — `dotnet test --filter FullyQualifiedName~CancellationEmailTests`.
- [ ] **Step 3: Implement** the renderer (HTML-encode every interpolated value, as the confirmation renderer does) and `ComposeCancellation`. Reason line: `customer_cancelled` → "You cancelled this purchase." / "Has cancelado esta compra."; `screening_cancelled` → "The cinema cancelled this screening." / "El cine ha cancelado esta sesión."; any other reason throws `ArgumentOutOfRangeException` (only these two queue a cancellation email).
- [ ] **Step 4: Run the tests** — Expected: pass.
- [ ] **Step 5: Commit** — `feat(api): render the cancellation email`

---

### Task 3: One locked "cancel a Paid order" operation

**Files:**
- Modify: `api/src/Seatline.Api/Payments/PaymentEventHandler.cs`, `api/src/Seatline.Api/Payments/OrderLifecycle.cs`, `api/src/Seatline.Api/Reservations/ExpiredHoldsSweeper.cs`
- Create: `api/src/Seatline.Api/Payments/CancelRefusals.cs`
- Test: `api/tests/Seatline.Api.Tests/OrderCancellationTests.cs`; existing `EmailUndeliverableTests.cs` must keep passing unchanged.

**Interfaces:**
- Consumes: `CancellationOptions`, `RefundReasons.CustomerCancelled`, `OutgoingEmailStatus.Withdrawn`, `OutgoingEmailKind` (Task 1); `TicketEmailComposer.ComposeCancellation` (Task 2); `TicketDocuments.LoadAsync`.
- Produces:
  - `public static class CancelRefusals { NotFound = "not_found"; NotPaid = "not_paid"; Confirming = "confirming"; TooLate = "too_late"; TicketUsed = "ticket_used"; ScreeningCancelled = "screening_cancelled"; }` (`not_found` is internal: the controller maps it to 404).
  - `PaymentEventHandler.CancelByCustomerAsync(Guid orderId, Guid userId, CancellationToken ct) -> Task<string?>` — null when this call cancelled the order (refund attempted), else a `CancelRefusals` value.
  - `PaymentEventHandler.CancelForScreeningAsync(Guid orderId, CancellationToken ct) -> Task<bool>` — true when this call cancelled the order.
  - `HandleEmailUndeliverableAsync` keeps its contract and behaviour, now built on the same private core.
  - `OrderLifecycle.ReleaseCancelledSeatsAsync(CancellationToken ct)` (renamed from `ReleaseUndeliverableSeatsAsync`, now covering reasons `email_undeliverable` and `customer_cancelled`); `PaymentEventHandler.ReleaseCancelledSeatsAsync(Guid orderId, CancellationToken ct)` likewise renamed and widened. Update the sweeper call.

- [ ] **Step 1: Write the failing tests** (handler resolved from a host scope, like `EmailUndeliverableTests`; buy with the existing `BuyAsync` pattern; set the confirmation row to `Sent` directly in the database where a test needs it)
  - `Customer_cancel_refunds_and_frees_the_seats`: result null; order `Refunded`, `RefundReason == "customer_cancelled"`, `ClosedAt` set; all tickets `Cancelled`; one refund with key `RefundKey(orderId)`; the seats can be held again by another customer; exactly one `Cancellation` outbox row for the order; the coupon's active uses drop to 0 (order bought with a coupon).
  - `Customer_cancel_refusals`: unknown order → `not_found`; another user's order → `not_found`; Refunded order → `not_paid`; confirmation Pending → `confirming`; confirmation Failed → `confirming`; screening Cancelled → `screening_cancelled`; one ticket Used → `ticket_used` with every ticket and the order unchanged.
  - `Customer_cancel_window_boundary` (host with `FakeTimeProvider`): at exactly `StartsAt - 2h` → null (cancelled); a second order of the same screening at `StartsAt - 2h + 1min` → `too_late`.
  - `Order_without_a_confirmation_row_can_be_cancelled`: delete the order's outbox row → null.
  - `Cancel_racing_a_door_scan`: 20 rounds, each a fresh order of one ticket with a Sent confirmation; run `CancelByCustomerAsync` and the door validate of that ticket concurrently; assert exactly one of (cancel null AND scan "cancelled" AND order Refunded) or (cancel `ticket_used` AND scan accepted AND order Paid AND ticket Used).
  - `Screening_cancel_refunds_an_order_with_a_used_ticket`: order of 2 tickets, one Used; screening status set Cancelled in the database; `CancelForScreeningAsync` → true; order Refunded `screening_cancelled`; the Used ticket stays Used, the other is Cancelled; seats stay Sold.
  - `Screening_cancel_withdraws_a_pending_confirmation`: confirmation Pending → after the cancel it is `Withdrawn`; a sender pass sends nothing for the order; a Cancellation row exists.
  - `Refund_failure_is_resumed`: `gateway.FailNextRefund = true`; customer cancel returns null with order `Refunding`; `OrderLifecycle.ResumeRefundsAsync` → `Refunded`, two refund calls with the same key.
  - `Release_failure_is_resumed_by_the_sweeper`: after a customer cancel, put the seat reservations back to Sold in the database (simulating a crash before release); `ReleaseCancelledSeatsAsync` sweep frees them.
- [ ] **Step 2: Run them and see them fail** — `dotnet test --filter FullyQualifiedName~OrderCancellationTests`.
- [ ] **Step 3: Implement** a private core `CancelPaidAsync(Guid orderId, string reason, Guid? ownerId, CancellationToken ct) -> Task<string?>` that, in one transaction:
  1. locks the order row (absent, or `ownerId` given and not the owner → `not_found`);
  2. not Paid → commit, `not_paid`;
  3. for `customer_cancelled` only, in this order: screening Cancelled → `screening_cancelled`; `now > StartsAt - Window` → `too_late`; a Confirmation row in `Pending` or `Failed` → `confirming` (no row is fine);
  4. takes the hold-payment lock; flips `Valid` tickets to `Cancelled` (`ExecuteUpdate`), then, unless the reason is `screening_cancelled`, rolls back with `ticket_used` if any ticket is Used (the existing "ask after the update" order);
  5. sets `Refunding` + reason; sets the order's Confirmation row to `Withdrawn` if it is `Pending` or `Failed` (`screening_cancelled` path; for the customer path step 3 already excluded it); for `customer_cancelled`/`screening_cancelled` adds `ComposeCancellation(document, reason, emailOptions.Value.Enabled, now)` (document loaded under the lock);
  6. commits; notifies occupancy.
  After the core succeeds the public methods release seats (`customer_cancelled` and `email_undeliverable` only; a release failure is logged and left to the sweeper, as today) and call `CompleteRefundAsync`. Keep the existing log lines for the undeliverable path; add `"Order {OrderId} cancelled ({Reason}); refunding."`.
- [ ] **Step 4: Run the whole API suite** — Expected: all pass, `EmailUndeliverableTests` untouched.
- [ ] **Step 5: Commit** — `feat(api): cancel paid orders by customer or screening through one locked path`

---

### Task 4: Customer cancel endpoint and `cancellableUntil`

**Files:**
- Modify: `api/src/Seatline.Api/Controllers/OrdersController.cs`, `api/src/Seatline.Api/Payments/PaymentContracts.cs` (`OrderDto`), `api/src/Seatline.Api/Payments/OrderQueries.cs`
- Test: `api/tests/Seatline.Api.Tests/OrderCancelEndpointTests.cs`

**Interfaces:**
- Consumes: `PaymentEventHandler.CancelByCustomerAsync`, `CancelRefusals` (Task 3), `CancellationOptions`.
- Produces:
  - `POST /api/orders/{id}/cancel` (authorized, `[EnableRateLimiting(HoldOptions.RateLimitPolicy)]`) → 200 `OrderDto` (re-read after the call), 404 `"Order not found."`, 409 per Global Constraints.
  - `OrderDto` gains `DateTimeOffset? CancellableUntil = null` (appended last): `StartsAt - Window` when the order is Paid, the screening is not Cancelled, no Confirmation row is Pending/Failed and `now <= StartsAt - Window`; else null.

- [ ] **Step 1: Write the failing tests**
  - `Cancel_returns_the_refunded_order`: 200, `status == "Refunded"`, `refundReason == "customer_cancelled"`, `cancellableUntil == null`.
  - `Refusals_are_409_with_a_reason`: Pending confirmation → 409 `reason == "confirming"`; second cancel of the same order → 409 `not_paid`; another user's order → 404; anonymous → 401.
  - `Parallel_cancels_refund_once`: 10 concurrent POSTs for one order (host limit raised) → exactly one 200, the rest 409 `not_paid`; one refund recorded; one Cancellation row.
  - `Cancellable_until_follows_the_rules`: Paid + Sent → equals `StartsAt - 2h`; confirmation Pending → null; past the window (FakeTimeProvider) → null; Refunded → null.
  - `Cancel_is_rate_limited` (host limit 3): calls 1–3 are not 429, call 4 is 429.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement** the action (map `not_found` → 404; other refusals → `ProblemDetails` 409 with `Extensions["reason"]`, same helper shape as `CouponNotAccepted`) and the DTO field in both `OrderQueries` projections.
- [ ] **Step 4: Run the whole API suite.**
- [ ] **Step 5: Commit** — `feat(api): let customers cancel a paid order`

---

### Task 5: Box office cancels a screening with sales

**Files:**
- Modify: `api/src/Seatline.Api/Controllers/AdminScreeningsController.cs`, `api/src/Seatline.Api/Payments/OrderLifecycle.cs`, `api/src/Seatline.Api/Reservations/ExpiredHoldsSweeper.cs`, `api/src/Seatline.Api/Catalog/CatalogContracts.cs` (`AdminScreeningDto`) and its query
- Test: `api/tests/Seatline.Api.Tests/ScreeningCancelRefundTests.cs`; update `ScreeningTests` where it asserted the old 409.

**Interfaces:**
- Consumes: `PaymentEventHandler.CancelForScreeningAsync` (Task 3).
- Produces:
  - `OrderLifecycle.CancelPaidOrdersOfScreeningAsync(Guid screeningId, CancellationToken ct)` — each Paid order of the screening, oldest first, one at a time, its own scope, failures logged and skipped.
  - `OrderLifecycle.CancelPaidOrdersOfCancelledScreeningsAsync(CancellationToken ct)` — sweeper step for every Cancelled screening with a Paid order; added to the sweeper after `CancelUndeliverableAsync`.
  - `AdminScreeningDto` gains `int PaidOrders = 0` (appended): count of Paid orders of the screening.

- [ ] **Step 1: Write the failing tests**
  - `Cancelling_a_screening_with_sales_refunds_every_order`: 3 customers buy (confirmations Sent, one Pending); POST cancel → 200 `Cancelled` promptly; after awaiting `CancelPaidOrdersOfCancelledScreeningsAsync` (or polling up to 10 s) every order is Refunded `screening_cancelled`, 3 refunds, 3 Cancellation rows, the Pending confirmation is Withdrawn, the seats are still Sold (not on sale; the screening refuses holds anyway).
  - `A_started_screening_cannot_be_cancelled` (FakeTimeProvider): one minute after `StartsAt` → 409 `reason == "screening_started"`, status unchanged; a fresh screening one minute before its start → 200.
  - `The_sweeper_finishes_a_missed_screening`: set a screening Cancelled directly in the database with a Paid order; sweep → order Refunded `screening_cancelled`.
  - `Gateway_outage_leaves_orders_refunding_for_the_sweeper`: `FailNextRefund` on the first refund; after the cancel one order is Refunding, then `ResumeRefundsAsync` → all Refunded.
  - `Admin_list_shows_paid_orders`: `GET /api/admin/screenings` row has `paidOrders == 2` for two buyers.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement**: inside the locked transaction, after the row lock and reload, after the existing "already Cancelled → 200" check, refuse when `clock.GetUtcNow() >= screening.StartsAt`; remove the sold-seats 409; after commit, keep the existing notifications and `ExpirePendingForScreeningAsync`, then start `CancelPaidOrdersOfScreeningAsync` on a new DI scope with `CancellationToken.None` without awaiting it (`_ = Task.Run(...)`, exceptions caught and logged inside); the sweeper is the backstop.
- [ ] **Step 4: Run the whole API suite.**
- [ ] **Step 5: Commit** — `feat(api): cancel screenings with sales and refund every buyer`

---

### Task 6: Web — cancel a purchase

**Files:**
- Modify: `web/src/lib/purchase.ts` (`Order` type, `cancelOrder`, `cancelRefusal`), `web/src/pages/OrderPage.tsx`, `web/src/components/TicketRow.tsx`, `web/src/i18n/en.ts`, `web/src/i18n/es.ts`
- Create: `web/src/components/CancelOrderDialog.tsx`
- Test: `web/src/pages/OrderPage.test.tsx` (create), `web/src/lib/purchase.test.ts`, `web/src/components/TicketRow.test.tsx`

**Interfaces:**
- Consumes: `POST /api/orders/{id}/cancel`, `OrderDto.cancellableUntil` (Task 4).
- Produces: `purchaseApi.cancelOrder(id: string): Promise<Order>`; `cancelRefusal(error: unknown): 'not_paid' | 'confirming' | 'too_late' | 'ticket_used' | 'screening_cancelled' | null`.

- [ ] **Step 1: Write the failing tests**
  - OrderPage: Paid order with `cancellableUntil` in the future shows "You can cancel until {date, time}" and a "Cancel purchase" button; with `cancellableUntil: null` neither appears.
  - Clicking it opens a dialog with the amount (`€15.75`), the seats, and "Seats go back on sale. This cannot be undone."; confirming calls `cancelOrder` once and the page then shows the Refunded state with "You cancelled this purchase. We refunded your money."
  - A 409 `too_late` shows "It is too late to cancel: cancellations close 2 hours before the screening." inside the dialog; each other reason has its own translated line (en and es).
  - `cancelRefusal` maps a problem with `reason` to the code and anything else to null.
  - TicketRow links to `/orders/{orderId}` ("View purchase").
- [ ] **Step 2: Run them and see them fail** — `cd web && npx vitest run`.
- [ ] **Step 3: Implement** using the existing `Dialog` component and the admin dialogs' button styles; on success `setQueryData` with the returned order and invalidate the tickets query. Refund reasons: add `customer_cancelled`; change `screening_cancelled` to "The cinema cancelled this screening. We refunded your money." / "El cine ha cancelado esta sesión. Te hemos devuelto el dinero."; `customer_cancelled` is "You cancelled this purchase. We refunded your money." / "Has cancelado esta compra. Te hemos devuelto el dinero.". Dates through the existing `lib/dates.ts` helpers in the cinema time zone.
- [ ] **Step 4: Run** `npx vitest run`, `npx tsc -b`, `npm run -s lint` — all clean.
- [ ] **Step 5: Commit** — `feat(web): cancel a purchase from the order page`

---

### Task 7: Web — box office cancel with sales

**Files:**
- Modify: `web/src/pages/admin/ScreeningsPage.tsx`, `web/src/lib/catalog.ts` (`AdminScreening.paidOrders`), i18n files
- Test: `web/src/pages/admin/ScreeningsPage.test.tsx` (create, using `adminTestKit`)

**Interfaces:**
- Consumes: `AdminScreeningDto.paidOrders`, 409 `screening_started` (Task 5).

- [ ] **Step 1: Write the failing tests**
  - A screening with `paidOrders: 2, soldSeats: 5` asks "Cancel {title} at {time}? 2 purchases (5 seats) will be refunded in full and the buyers emailed." (es equivalent); with 0 the existing confirm text.
  - A screening whose `startsAt` is in the past has Cancel disabled with the hint "Already started".
  - A 409 `screening_started` shows "This screening has already started, so it can't be cancelled."; the old "has sold seats" message is gone.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** vitest, tsc, lint.
- [ ] **Step 5: Commit** — `feat(web): cancel screenings with sales from the box office`

---

### Task 8: Demo data, sales check, README and end-to-end

**Files:**
- Modify: `api/src/Seatline.Api/Data/DemoSalesSeeder.cs`, `api/tests/Seatline.Api.Tests/DemoSalesSeederTests.cs`, `api/tests/Seatline.Api.Tests/SalesTests.cs`, `README.md`, `e2e/tests/purchase.spec.ts`, `e2e/tests/support.ts`

- [ ] **Step 1: Write the failing tests**
  - `DemoSalesSeederTests.Seeds_customer_cancelled_orders`: exactly 3 orders `Refunded` with `customer_cancelled`, their tickets all `Cancelled`, no `Sold` reservation for their holds, each with a NotSent Confirmation and a NotSent Cancellation row; reseeding is still idempotent.
  - `SalesTests.A_cancelled_order_leaves_the_revenue`: revenue and tickets for the day drop by the cancelled order's amount and seat count after a customer cancel.
  - e2e `purchase.spec.ts` "customer cancels a purchase": buy 1 seat, open the order, wait for "Cancel purchase", confirm, see the refunded message, open My tickets and see the ticket as cancelled.
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement** the seeder change (deterministic choice, same style as the seeder's reduced-ticket picks) and README: feature tour line, a "Cancellations and refunds" subsection under purchase/refunds (window, full refund, used tickets, screening cancel before start, cancellation email, sweeper backstop), the endpoint table (`POST /api/orders/{id}/cancel`), roadmap/Next list update. Remove "cannot cancel tickets" wording.
- [ ] **Step 4: Run** the full API suite, web suite, and the e2e suite on a fresh e2e stack (image tags `seatline-e2e-api`/`seatline-e2e-web`, `docker compose -f docker-compose.e2e.yml`, builds with `--network host`).
- [ ] **Step 5: Commit** — `feat: demo cancellations, sales check, docs and e2e for block 8`
