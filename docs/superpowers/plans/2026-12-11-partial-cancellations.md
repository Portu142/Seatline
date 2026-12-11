# Partial Cancellations (Refund Records) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The customer and the box office cancel some seats of a purchase; only those are refunded and go back on sale, and every refund is a stored, resumable refund record.

**Architecture:** A new `Refund` table (one row per refund, linked from `Tickets.RefundId` and `OutgoingEmails.RefundId`) becomes the unit of money movement: the gateway refunds a record's amount with the record's stored key, and the sweeper resumes Pending records. `PaymentEventHandler.CancelPaidAsync` stays the one locked step for every cancel, now taking a ticket selection and closing the order only when no ticket is left outside a refund record. Seat release, the cancellation email and both DTOs work per record; the web dialogs list the valid seats as checkboxes.

**Tech Stack:** .NET 10, EF Core + Npgsql (PostgreSQL 17), xUnit v3 + Testcontainers + FakeTimeProvider; React 19, TypeScript, TanStack Query, Vitest, oxlint; Playwright e2e (`e2e/`).

**Spec:** `docs/superpowers/specs/2026-12-11-partial-cancellations-design.md` (builds on `2026-12-10-block-8-cancellations-refunds-design.md` and `2026-12-11-box-office-order-cancel-design.md`). Its "Decisions settled after the builder check" section is binding.

**How to run commands:** repo in WSL `~/proyectos/seatline`, run inside Ubuntu-24.04. API: `cd api && dotnet test` (Docker running). EF: `cd api && dotnet tool restore && dotnet ef migrations add <Name> --project src/Seatline.Api --output-dir Data/Migrations`. Web: `export NVM_DIR="$HOME/.nvm"; . "$NVM_DIR/nvm.sh"; cd web && npm run lint && npm run format:check && npm test && npm run build`. E2E: `cd e2e && npx playwright test` against `docker compose up -d --build`.

## Global Constraints

- Code, comments, docs and commits in English; Conventional Commits, no trailers; no new packages; new files mode 100644.
- Lock order unchanged on every path: order row `FOR UPDATE` → `AdvisoryLocks.HoldPayment(holdId)` → (only after commit, never with the order row lock held) the reservation locks inside `SeatReservationService` on their own connection. Seat release takes the hold-payment lock without the order row lock. No gateway call and no email send under any lock.
- Every change to an order's tickets (cancel, refund link) runs under that order's row lock; two cancels of one order serialize and the second re-reads ticket states under the lock. A door scan racing a cancel keeps "update Valid tickets, then check": the conditional update must touch every selected ticket, otherwise roll back with `ticket_used`.
- Money safety: a ticket belongs to at most one refund record (`RefundId` set once, only where null). Refund per seat = the ticket's `PaidPrice`; the record that leaves no ticket outside a refund record has `Amount = Order.Amount − Σ amounts of all earlier records of the order (Pending and Refunded)`. Σ record amounts of an order never exceeds `Order.Amount`.
- The gateway is called with the record's **stored** `IdempotencyKey` and `Amount`, never a recomputed key; new records use `Refund.KeyFor(id)` = `refund-{refundId}`; backfilled records keep `refund-{orderId}`. A record already Refunded is never sent again; a record of amount 0 is marked Refunded without a gateway call.
- Order status: stays `Paid` while any ticket is outside a refund record; otherwise `Refunding` with `RefundReason` = that cancel's reason, then `Refunded` (with `ClosedAt`) once no record of the order is Pending. Coupon use and sales stay driven by order status (no change to `CouponRules` or `SalesQueries`).
- Selection rules: customer and box office select only `Valid` tickets of the order; no body, `{}` or `"ticketIds": []` = every remaining Valid ticket (backward compatible); duplicate ids count once; an id not in the order → 400 title `"Ticket not in this order."`; a selected Used ticket → 409 `ticket_used`; a selected Cancelled ticket → 409 `already_cancelled`; no Valid ticket left → `ticket_used`. Screening cancel takes every ticket not yet in a refund record (Valid → Cancelled, Used stays Used but joins the record). "No email, no charge" keeps its rule (refused if any ticket is Used, else takes every ticket).
- Seats go back on sale only for a record's Cancelled tickets, only for reasons `email_undeliverable`, `customer_cancelled`, `box_office_cancelled`, only before `StartsAt`, and never while a non-Cancelled ticket exists for that (screening, seat).
- Outbox: unique index `(OrderId, Kind, RefundId)` with `NULLS NOT DISTINCT`; each cancel queues one Cancellation row carrying its `RefundId`.
- Tests share one database: never leave a Paid order on a Cancelled screening (restore the screening in `finally`); scope fault triggers to one hold.
- Spanish is natural Spain Spanish; `es: Messages` stays type-identical to `en`.
- Copy fixed by the spec: email line en "Your other seats are still valid." / es "Tus otras butacas siguen siendo válidas.". Existing copy reused unchanged as the dialogs' refund total line, now with the **selected** amount and seats: `order.cancelDialog.refund` ("We will refund {amount} to your card." / "Te devolveremos {amount} a tu tarjeta.") and `adminOrders.confirm` ("Cancel {email}'s purchase? They will be refunded {amount} ({seats})." / "¿Anular la compra de {email}? Se le devolverán {amount} ({seats}).").
- New copy (the plan's choice; en / es):
  - `order.cancelDialog.legend`: "Seats to cancel" / "Butacas que cancelas"
  - `order.cancelDialog.seatOption(seat, price)`: `${seat} · ${price}` (both)
  - `order.cancelRefusals.already_cancelled`: "Some of those seats were already cancelled. Check your purchase and try again." / "Alguna de esas butacas ya estaba cancelada. Revisa tu compra y vuelve a intentarlo."
  - `order.refunds.heading`: "Refunds" / "Devoluciones"
  - `order.refunds.row(date, seats: string | null, amount)`: `${date} · ${seats} · ${amount}`, or `${date} · ${amount}` without seats (both)
  - `order.refunds.pending`: "refunding…" / "devolviendo…"; `order.refunds.done`: "Refunded" / "Devuelto"
  - `order.refunds.reasons`: customer_cancelled "Cancelled by you" / "Cancelada por ti"; box_office_cancelled "Cancelled by the box office" / "Anulada por la taquilla"; screening_cancelled "Screening cancelled" / "Sesión cancelada"; email_undeliverable "We couldn’t send your tickets" / "No pudimos enviarte las entradas"; seats_taken "Seats taken before your payment arrived" / "Butacas ocupadas antes de que llegara tu pago"; screening_started "The screening had started" / "La sesión ya había empezado"; duplicate_payment "Duplicate payment" / "Pago duplicado"
  - `adminOrders.legend`: "Seats to cancel" / "Butacas que se anulan"
  - `adminOrders.ticketStatus`: { Valid "Valid", Used "Used", Cancelled "Cancelled" } / { Valid "Válida", Used "Usada", Cancelled "Anulada" }; `adminOrders.seatState(seat, status)`: `${seat} (${status})` (both)
  - `adminOrders.seatsCancelled(amount)`: `Seats cancelled. ${amount} refunded.` / `Butacas anuladas. Se han devuelto ${amount}.`
  - `adminOrders.refusals.already_cancelled`: "Some of those seats were already cancelled." / "Alguna de esas butacas ya estaba anulada."
- E2E and existing tests keep their button names ("Cancel purchase", "Yes, cancel and refund").

## Review Focus

1. A seat whose coupon share brought its `PaidPrice` to €0.00 (shares are clamped to 0; only the order total has the €0.50 floor) is cancelled alone: its record must complete as Refunded without calling the gateway (Stripe rejects amount 0) — test in Task 2.
2. The same ticket id sent twice (`[t1, t1]`, a double click or a buggy client) must cancel and refund that seat once — test in Task 4.
3. A ticket id that belongs to another order of the same customer must be a 400 and change neither order — test in Task 5.
4. After cancelling one seat, the ticket PDF downloaded from the order page must leave out the cancelled seat (its QR is void at the door) — test in Task 5.
5. Reopening the customer dialog after a partial cancel must list only the seats still valid, all ticked, with the refund recomputed — not the previous selection — test in Task 6.

---

### Task 1: Refund record schema, backfill, outbox index, gateway amount

**Files:**
- Create: `api/src/Seatline.Api/Payments/Refund.cs`, `api/src/Seatline.Api/Data/Migrations/<timestamp>_AddRefunds.cs` (+ Designer, generated), `api/tests/Seatline.Api.Tests/Infrastructure/RefundRecords.cs`
- Modify: `api/src/Seatline.Api/Data/AppDbContext.cs`, `Data/Migrations/AppDbContextModelSnapshot.cs` (generated), `Tickets/Ticket.cs`, `Emails/OutgoingEmail.cs`, `Payments/IPaymentGateway.cs`, `Payments/StripePaymentGateway.cs`, `Payments/SimulatedPaymentGateway.cs`, `Payments/PaymentEventHandler.cs:573` (pass the amount)
- Test: `api/tests/Seatline.Api.Tests/SchemaTests.cs`, `StripePaymentGatewayTests.cs`, `Infrastructure/RecordingPaymentGateway.cs`, `CheckoutTests.cs:507-521` (gateway wrappers), `OrderCancellationTests.cs`

**Interfaces:**
- Produces: `enum RefundStatus { Pending, Refunded }`; `sealed class Refund { Guid Id; Guid OrderId; decimal Amount; string Reason; RefundStatus Status; string IdempotencyKey; bool ClosesOrder; DateTimeOffset CreatedAt; DateTimeOffset? CompletedAt; static string KeyFor(Guid refundId) => $"refund-{refundId}"; }`; `AppDbContext.Refunds`; `Ticket.RefundId : Guid?`; `OutgoingEmail.RefundId : Guid?`; `IPaymentGateway.RefundAsync(string paymentId, decimal amount, string idempotencyKey, CancellationToken ct)`; `StripePaymentGateway.BuildRefundOptions(string paymentId, decimal amount) -> RefundCreateOptions`; test double `RecordingPaymentGateway.RecordedRefund(string PaymentId, decimal Amount, string IdempotencyKey)`; test helper `RefundRecords.RefundsOfAsync(this SeatlineApiFactory factory, Guid orderId) -> Task<List<Refund>>` (ordered by `CreatedAt`, then `Id`).

- [ ] **Step 1: Write the failing tests**
  - `SchemaTests.Backfill_creates_one_refund_record_per_refunding_or_refunded_order` (scratch database migrated to `20261210093823_AddEmailKindAndCancellations`, as `Backfill_gives_existing_orders_the_general_type_and_their_price` does): insert a Refunded `customer_cancelled` order (2 Cancelled tickets, one Cancellation email row, `ClosedAt` set), a Refunding `screening_cancelled` order (one Used + one Cancelled ticket), a Refunded `seats_taken` order with no tickets and a Paid order; migrate to latest. Assert: 3 records; each `IdempotencyKey == $"refund-{orderId}"`, `Amount == order.Amount`, `Reason == order.RefundReason`, `ClosesOrder == true`; the Refunded ones `Status == Refunded`, `CompletedAt == ClosedAt`; the Refunding one `Pending`, `CompletedAt == null`; every ticket of the two cancelled orders has `RefundId ==` its order's record; the Cancellation row's `RefundId ==` its record; the Paid order has no record and null ticket `RefundId`s.
  - `SchemaTests.Outgoing_emails_are_unique_per_order_kind_and_refund`: a second Confirmation (both `RefundId` null) throws `DbUpdateException`; two Cancellation rows with different refund ids save; a second Cancellation with the same refund id throws.
  - `SchemaTests.Refund_keys_are_unique`: two records with the same `IdempotencyKey` throw `DbUpdateException`.
  - `StripePaymentGatewayTests.Refund_options_send_the_amount_in_cents`: `BuildRefundOptions("pi_1", 7.88m)` → `PaymentIntent == "pi_1"`, `Amount == 788`.
  - `OrderCancellationTests.Customer_cancel_refunds_and_frees_the_seats`: add `Assert.Equal(order.Amount, refund.Amount)`.
- [ ] **Step 2: Run** `cd api && dotnet test --filter "FullyQualifiedName~SchemaTests|FullyQualifiedName~StripePaymentGatewayTests"` — Expected: compile errors on `Refund`, `RefundId`, `BuildRefundOptions`.
- [ ] **Step 3: Implement the model.** `Refunds` table: `Amount numeric(8,2)`, `Reason` max 32 required, `Status` string max 16, `IdempotencyKey` max 64 required unique, index `OrderId`, index `Status` filtered `"Status" = 'Pending'`, FK to `Orders` cascade. `Tickets.RefundId` and `OutgoingEmails.RefundId`: indexed FKs to `Refunds` with `DeleteBehavior.NoAction` (checked at statement end, so an order's cascade delete still works). Replace the outbox index with `HasIndex(e => new { e.OrderId, e.Kind, e.RefundId }).IsUnique().AreNullsDistinct(false)`.
- [ ] **Step 4: Generate `AddRefunds` and add the backfill to `Up`** between creating the columns and creating the new outbox index:

```sql
INSERT INTO "Refunds" ("Id","OrderId","Amount","Reason","Status","IdempotencyKey","ClosesOrder","CreatedAt","CompletedAt")
SELECT gen_random_uuid(), o."Id", o."Amount", COALESCE(o."RefundReason", 'unknown'),
       CASE WHEN o."Status" = 'Refunded' THEN 'Refunded' ELSE 'Pending' END,
       'refund-' || o."Id"::text, TRUE, COALESCE(o."ClosedAt", o."PaidAt", o."CreatedAt"),
       CASE WHEN o."Status" = 'Refunded' THEN o."ClosedAt" END
FROM "Orders" o WHERE o."Status" IN ('Refunding', 'Refunded');
UPDATE "Tickets" t SET "RefundId" = r."Id" FROM "Refunds" r WHERE r."OrderId" = t."OrderId";
UPDATE "OutgoingEmails" e SET "RefundId" = r."Id" FROM "Refunds" r
WHERE r."OrderId" = e."OrderId" AND e."Kind" = 'Cancellation';
```

  `Down` keeps only the earliest Cancellation row per order (by `CreatedAt`, then `Id`) before recreating the `(OrderId, Kind)` index, then drops the columns and the table.
- [ ] **Step 5: Gateway amount.** Stripe sends `BuildRefundOptions(paymentId, amount)` (cents via `ToCents`) with the key; the simulated gateway logs the amount; `RecordingPaymentGateway` records it; the two wrappers in `CheckoutTests` forward it. `CompleteRefundAsync` passes `order.Amount` for now (Task 2 replaces it).
- [ ] **Step 6: Run** the filtered tests, then `cd api && dotnet test` — Expected: all pass.
- [ ] **Step 7: Commit**

```bash
git add api/src/Seatline.Api/Payments api/src/Seatline.Api/Data api/src/Seatline.Api/Tickets/Ticket.cs api/src/Seatline.Api/Emails/OutgoingEmail.cs api/tests/Seatline.Api.Tests
git commit -m "feat(api): refund records schema with backfill and refund amounts at the gateway"
```

### Task 2: Every refund runs through a refund record

**Files:**
- Modify: `api/src/Seatline.Api/Payments/PaymentEventHandler.cs` (`CancelPaidAsync`, `DecidePaidAsync`, `CompleteRefundAsync`, `ResumeRefundAsync`, `HandlePaidAsync`; remove `RefundKey`), `Payments/OrderLifecycle.cs` (`ResumeRefundsAsync`), `Data/DemoSalesSeeder.cs` (`AddCancellationEmailsAsync`, `SalePlan.Add`)
- Create: `api/tests/Seatline.Api.Tests/RefundRecordTests.cs`
- Test (update key-based assertions): `BoxOfficeOrderCancelTests.cs`, `CheckoutPricingTests.cs`, `EmailUndeliverableTests.cs`, `OrderCancelEndpointTests.cs`, `OrderCancellationTests.cs`, `OrderLifecycleTests.cs`, `PaymentConcurrencyTests.cs`, `PaymentEventTests.cs`, `ScreeningCancelRefundTests.cs`, `StripeWebhookTests.cs`, `DemoSalesSeederTests.cs`

**Interfaces:**
- Consumes: Task 1 `Refund`, `Refund.KeyFor`, `RefundAsync(paymentId, amount, key, ct)`, `RefundsOfAsync`.
- Produces: `PaymentEventHandler.CompleteRefundAsync(Guid refundId, CancellationToken ct) -> Task<OrderStatus>` (now public; the order's status afterwards); `PaymentEventHandler.ResumeRefundAsync(Guid orderId, CancellationToken ct) -> Task` (completes every Pending record of the order, oldest first); private `CancelPaidAsync(...) -> Task<CancelResult>` with `private readonly record struct CancelResult(string? Refusal, Guid RefundId)`.

- [ ] **Step 1: Write the failing tests** in `RefundRecordTests` (host/buy helpers as in `OrderCancellationTests`):
  - `Customer_cancel_creates_one_record_with_its_own_key`: one record; `Amount == order.Amount`, `Reason == "customer_cancelled"`, `Status == Refunded`, `CompletedAt != null`, `ClosesOrder`, `IdempotencyKey == Refund.KeyFor(record.Id)`; every ticket `RefundId == record.Id`; one gateway refund with `PaymentId == $"pi_{orderId:N}"`, that key and that amount; the Cancellation row `RefundId == record.Id`.
  - `Payment_time_refund_creates_a_record_without_tickets`: paid after expiry with taken seats (as `PaymentEventTests.Paid_after_expiry_with_taken_seats_refunds_once`) → one record, `Reason == "seats_taken"`, `Amount == order.Amount`, Refunded, no ticket links to it, gateway key == record key.
  - `Pending_record_is_resumed_with_the_same_key_and_amount`: `FailNextRefund` → order Refunding, record Pending; `OrderLifecycle.ResumeRefundsAsync` → record Refunded, order Refunded; two gateway calls, same key and amount.
  - `A_stored_key_is_sent_as_is`: a Refunding order whose Pending record has key `refund-{orderId}` (inserted directly, as the backfill leaves it) → `ResumeRefundAsync(orderId)` sends exactly that key.
  - `Order_closes_only_when_no_record_is_pending`: a Refunding order with two Pending records (inserted directly) → completing the first leaves the order Refunding; completing the second makes it Refunded with `ClosedAt`.
  - `Zero_amount_record_completes_without_the_gateway` (Review Focus 1): a Pending record of 0 → `CompleteRefundAsync` → Refunded, no gateway call recorded.
  - `DemoSalesSeederTests.Seeds_customer_cancelled_orders`: each seeded Refunded order has one Refunded record (`Amount == order.Amount`, `customer_cancelled`, `CompletedAt == order.ClosedAt`, `ClosesOrder`); its tickets and its Cancellation row link to it.
- [ ] **Step 2: Run** `cd api && dotnet test --filter "FullyQualifiedName~RefundRecordTests|FullyQualifiedName~DemoSalesSeederTests"` — Expected: FAIL (no records are created yet).
- [ ] **Step 3: Implement.** `CancelPaidAsync` adds a record (id `Guid.CreateVersion7(now)`, `Amount = order.Amount − Σ existing records`, `ClosesOrder = true`, Pending) and saves it before the ticket update, which now also sets `RefundId` (Valid → Cancelled; for a screening cancel the Used tickets get the `RefundId` too); the queued Cancellation row gets `RefundId`. `DecidePaidAsync` adds a record with no tickets for a payment-time refund. `CompleteRefundAsync(refundId)`: read the record and the order's payment id; already Refunded → return the order status; amount 0 skips the gateway; otherwise the gateway with the stored amount and key, outside any lock; then under the order row lock mark the record Refunded (`CompletedAt`) and, if the order is Refunding with no Pending record left, the order Refunded (`ClosedAt`). `HandlePaidAsync` and the cancel paths complete the record(s) they created or found; `ResumeRefundsAsync` iterates Pending records oldest first, one scope each, failures logged and skipped. Seeder: each cancelled seeded order gets its Refunded record and links.
- [ ] **Step 4: Update existing tests** that identify an order's refund by `PaymentEventHandler.RefundKey(orderId)` or `$"refund-{orderId}"`: match gateway calls by `PaymentId` (`pi_{orderId:N}` or the test's payment id) and, where the key itself was asserted, assert it equals the record's `IdempotencyKey` from `RefundsOfAsync`.
- [ ] **Step 5: Run** `cd api && dotnet test` — Expected: all pass.
- [ ] **Step 6: Commit**

```bash
git add api/src/Seatline.Api/Payments api/src/Seatline.Api/Data/DemoSalesSeeder.cs api/tests/Seatline.Api.Tests
git commit -m "feat(api): run every refund through a refund record"
```

### Task 3: Cancellation email per refund record

**Files:**
- Modify: `api/src/Seatline.Api/Emails/CancellationEmailRenderer.cs`, `Emails/TicketEmailComposer.cs`, `Emails/EmailOutboxSender.cs:131-150`, `Tickets/TicketDocuments.cs`, `Payments/PaymentEventHandler.cs` (queueing), `Data/DemoSalesSeeder.cs:288`
- Test: `api/tests/Seatline.Api.Tests/CancellationEmailTests.cs`, `EmailSenderTests.cs`

**Interfaces:**
- Consumes: Task 2 records (`Reason`, `Amount`, `ClosesOrder`), `OutgoingEmail.RefundId`.
- Produces: `sealed record CancellationNotice(string Reason, decimal Amount, bool SeatsRemain)`; `ICancellationEmailRenderer.Render(TicketDocument doc, CancellationNotice notice) -> RenderedEmail` (lists `doc.Tickets` as given; same reason rules and `ArgumentOutOfRangeException` as today); `TicketDocuments.LoadRefundAsync(Guid refundId, CancellationToken ct) -> Task<TicketDocument?>` (the order's document with only the tickets whose `RefundId == refundId`); `TicketEmailComposer.ComposeCancellation(TicketDocument doc, Guid refundId, CancellationNotice notice, bool sendingEnabled, DateTimeOffset now) -> OutgoingEmail` (sets `RefundId`).

- [ ] **Step 1: Write the failing tests**
  - `CancellationEmailTests`: move existing tests to the notice signature (`SeatsRemain: false`, amount = ticket sum). New `Partial_cancellation_says_the_other_seats_are_still_valid` (theory en/es): a doc with one ticket J15 → text and HTML contain exactly "Your other seats are still valid." / "Tus otras butacas siguen siendo válidas." right after the reason line, and list J15 only. `Whole_cancellation_has_no_remaining_line`: neither sentence appears. `Refunded_line_shows_the_notice_amount`: ticket price 8.50, notice amount 8.49 → "Refunded: €8.49" / "Reembolsado: 8,49 €". `Compose_cancellation_sets_kind_status_and_refund`: `Kind == Cancellation`, `RefundId ==` the given id.
  - `EmailSenderTests.Body_less_cancellation_is_rendered_from_its_refund_record`: a partial cancel's Cancellation row with its body cleared → `SendDueAsync` sends a message listing only the record's seat and amount and containing "Your other seats are still valid."; a body-less Cancellation row with `RefundId == null` is recorded as a failed attempt, not sent.
- [ ] **Step 2: Run** `cd api && dotnet test --filter "FullyQualifiedName~CancellationEmailTests|FullyQualifiedName~EmailSenderTests"` — Expected: compile errors on `CancellationNotice`.
- [ ] **Step 3: Implement.** `CancelPaidAsync` loads `LoadRefundAsync(refund.Id)` under the lock and composes with `new CancellationNotice(reason, refund.Amount, SeatsRemain: !refund.ClosesOrder)`. The sender's re-render reads the record by `email.RefundId` (throws `InvalidOperationException` when null or missing) instead of the order's `RefundReason`. The seeder passes its record.
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: all pass.
- [ ] **Step 5: Commit**

```bash
git add api/src/Seatline.Api/Emails api/src/Seatline.Api/Tickets/TicketDocuments.cs api/src/Seatline.Api/Payments/PaymentEventHandler.cs api/src/Seatline.Api/Data/DemoSalesSeeder.cs api/tests/Seatline.Api.Tests
git commit -m "feat(api): one cancellation email per refund with its own seats and amount"
```

### Task 4: Cancel some tickets of an order

**Files:**
- Modify: `api/src/Seatline.Api/Payments/PaymentEventHandler.cs`, `Payments/CancelRefusals.cs`, `Payments/OrderLifecycle.cs:207-251`, `Reservations/SeatReservationService.cs:503-550`
- Create: `api/tests/Seatline.Api.Tests/PartialCancellationTests.cs`
- Test: `OrderCancellationTests.cs` (`Customer_cancel_refusals`), `SalesTests.cs`

**Interfaces:**
- Consumes: Tasks 2–3 (`CancelResult`, records, `CancellationNotice`).
- Produces: `CancelRefusals.AlreadyCancelled = "already_cancelled"`, `CancelRefusals.UnknownTicket = "unknown_ticket"` (internal, answered 400); `PaymentEventHandler.CancelByCustomerAsync(Guid orderId, Guid userId, IReadOnlyCollection<Guid>? ticketIds, CancellationToken ct) -> Task<string?>` and `CancelByBoxOfficeAsync(Guid orderId, IReadOnlyCollection<Guid>? ticketIds, CancellationToken ct) -> Task<string?>` (null or empty = every remaining Valid ticket; the existing overloads without `ticketIds` stay and pass null); `PaymentEventHandler.ReleaseRefundSeatsAsync(Guid refundId, CancellationToken ct) -> Task` (`ReleaseCancelledSeatsAsync(Guid orderId, ct)` and `ReleaseUndeliverableSeatsAsync` stay, looping over the order's records); `SeatReservationService.ReleaseSoldSeatsAsync(Guid screeningId, Guid holdId, IReadOnlyCollection<Guid> seatIds, CancellationToken ct) -> Task<bool>` (deletes only the hold's Sold rows of those seats).

- [ ] **Step 1: Write the failing tests** in `PartialCancellationTests` (helpers as in `OrderCancellationTests`; `T(order, "J15")` = that seat's ticket id):
  - `Customer_cancels_one_of_two_seats`: buy J14+J15 with a coupon; cancel `[T(J15)]` → null; order `Paid`, `RefundReason == null`; J15 `Cancelled` with `RefundId`, J14 `Valid` with null `RefundId`; one record `Amount == J15.PaidPrice`, `customer_cancelled`, Refunded, `!ClosesOrder`; gateway amount `J15.PaidPrice` with the record key; J15 has no reservation row, J14 stays Sold; another customer's hold of J15 → `Created`, of J14 → `Conflict`; one Cancellation row with that `RefundId`; coupon active uses still 1.
  - `Second_cancel_takes_the_rest_and_closes_the_order`: then cancel with `null` → J14 Cancelled; second record `Amount == order.Amount − first.Amount`, `ClosesOrder`; order `Refunded`, `RefundReason == "customer_cancelled"`, `ClosedAt` set; `Σ records == order.Amount`; coupon uses 0; two Cancellation rows.
  - `Last_cancel_refunds_the_remainder_to_the_cent`: three seats with a 10 % coupon, cancelled one by one → `Σ gateway amounts == order.Amount` and the last `== order.Amount − Σ earlier`.
  - `Selected_ticket_refusals`: selected Used → `ticket_used`; selected Cancelled → `already_cancelled`; `Guid.NewGuid()` → `unknown_ticket`; `[valid, used]` → `ticket_used` with the valid one still `Valid`; after each, no new record and no gateway call.
  - `Used_tickets_do_not_block_cancelling_the_valid_ones` (box office): four seats, three scanned → `CancelByBoxOfficeAsync(order, null)` → null; the fourth Cancelled, record amount = its price, order `Paid`, its seat released.
  - `Duplicate_ids_count_once` (Review Focus 2): `[T(J15), T(J15)]` → one ticket in the record, amount = J15 price.
  - `Parallel_cancels_of_the_same_seat_refund_once`: ten parallel `[T(J15)]` → one null, nine `already_cancelled`; one record, one gateway call.
  - `Parallel_cancels_of_different_seats_both_refund`: `[T(J14)]` ∥ `[T(J15)]` on a 2-seat order → both null; two records, exactly one `ClosesOrder`; `Σ == order.Amount`; order Refunded.
  - `Cancel_racing_a_door_scan_on_the_selected_seat`: 20 rounds on 2-seat orders, scan A ∥ cancel `[A]`: either null + verdict "NotValid"/"cancelled" + one record, or `ticket_used` + A `Used` + no record; B always `Valid`.
  - `New_cancel_while_an_earlier_refund_is_pending`: `FailNextRefund`, cancel `[A]` → record 1 Pending, order Paid; cancel `[B]` → record 2 `Amount == order.Amount − record1.Amount`, order Refunding; `ResumeRefundsAsync` → both Refunded, order Refunded; key 1 sent twice, key 2 once.
  - `Screening_cancel_after_a_partial_cancel_refunds_the_rest`: three seats; customer cancels A; B scanned; screening Cancelled in the DB (restored in `finally`); `CancelForScreeningAsync` → record 2 holds B (still `Used`) and C (`Cancelled`), `Amount == order.Amount − record1.Amount`, `screening_cancelled`; order Refunded with that reason; A has no reservation row, B and C stay Sold.
  - `Sweeper_releases_only_the_cancelled_seats`: under `FailReleaseOfHoldAsync`, cancel `[T(J15)]` → null, J15 still Sold; after `OrderLifecycle.ReleaseCancelledSeatsAsync` J15 has no row, J14 stays Sold, order Paid.
  - `OrderCancellationTests.Customer_cancel_refusals`: the D5 (Used) + D6 order now answers null for a no-ids cancel — D6 Cancelled, D5 Used, order Paid, D6's seat released; a later `[T(D5)]` answers `ticket_used`. Its final `Assert.Empty(host.Gateway.Refunds)` becomes "no refund for the other orders of the test".
  - `SalesTests.A_partial_cancel_lowers_sales_by_the_cancelled_seats`: two seats, cancel one → tickets sold −1, revenue − that seat's `PaidPrice`.
- [ ] **Step 2: Run** `cd api && dotnet test --filter "FullyQualifiedName~PartialCancellationTests|FullyQualifiedName~OrderCancellationTests|FullyQualifiedName~SalesTests"` — Expected: compile errors on the new overloads.
- [ ] **Step 3: Implement `CancelPaidAsync(Guid orderId, string reason, Guid? ownerId, IReadOnlyCollection<Guid>? ticketIds, CancellationToken ct)`.** After the order lock and the Paid check: any distinct requested id not among the order's tickets → `unknown_ticket`. Then the existing screening/confirmation refusals, the hold-payment lock, and the selection under the lock:

```text
customer / box office: selected = distinct ids, or (null/empty) the Valid tickets; none → ticket_used
    any selected Cancelled → already_cancelled; any selected Used → ticket_used
    UPDATE Valid→Cancelled, RefundId WHERE Id IN selected AND Status = Valid; rows ≠ |selected| → rollback, ticket_used
screening cancel: every ticket with RefundId null (Valid→Cancelled, Used kept); undeliverable: as today (all; any Used → rollback)
closes = no ticket of the order left with RefundId null
amount = closes ? order.Amount − Σ records of the order : Σ selected PaidPrice
closes → order Refunding + RefundReason = reason; otherwise the order stays Paid
```

  The record (with `ClosesOrder = closes`) is saved before the ticket update; email and occupancy notification as today.
- [ ] **Step 4: Implement the release per record.** `ReleaseRefundSeatsAsync`: skip unless `ReleasesSeats(record.Reason)`; seats = the record's `Cancelled` tickets; under the hold-payment lock keep only seats with no non-Cancelled ticket for (screening, seat); call `ReleaseSoldSeatsAsync(screening, hold, seats)`. The sweeper picks records with a release reason that have a Cancelled ticket whose seat still has a Sold row in the order's hold and no live ticket, on a screening with `StartsAt > now`; one `ReleaseRefundSeatsAsync` per record. The post-commit paths release and complete the record they created.
- [ ] **Step 5: Run** `cd api && dotnet test` — Expected: all pass (including `EmailUndeliverableTests`' "another order of its hold is Paid" cases).
- [ ] **Step 6: Commit**

```bash
git add api/src/Seatline.Api/Payments api/src/Seatline.Api/Reservations/SeatReservationService.cs api/tests/Seatline.Api.Tests
git commit -m "feat(api): cancel some tickets of an order"
```

### Task 5: Endpoints and DTOs

**Files:**
- Modify: `api/src/Seatline.Api/Payments/PaymentContracts.cs`, `Payments/OrderQueries.cs`, `Controllers/OrdersController.cs` (`Cancel`, `TicketsPdf`), `Controllers/AdminOrdersController.cs`, `Controllers/AdminOrderContracts.cs`
- Test: `api/tests/Seatline.Api.Tests/OrderCancelEndpointTests.cs`, `BoxOfficeOrderCancelTests.cs`, `TicketPdfTests.cs` (make `PageCount` `internal static`)

**Interfaces:**
- Consumes: Task 4 handler overloads and refusals.
- Produces (JSON camelCase): `CancelOrderRequest(IReadOnlyList<Guid>? TicketIds)` accepted by `POST /api/orders/{id}/cancel` and `POST /api/admin/orders/{id}/cancel` (no body allowed); `OrderTicketDto(Guid Id, Guid SeatId, string Row, int Number, string Status, decimal Price)`; `RefundSeatDto(string Row, int Number)`; `OrderRefundDto(Guid Id, DateTimeOffset CreatedAt, decimal Amount, string Status, string Reason, IReadOnlyList<RefundSeatDto> Seats)`; `OrderDto` gains trailing `IReadOnlyList<OrderTicketDto>? Tickets = null, IReadOnlyList<OrderRefundDto>? Refunds = null` (tickets in seat order, refunds by `CreatedAt`); `AdminOrderTicketDto(Guid Id, string Row, int Number, string Status, decimal PaidPrice)`; `AdminOrderDto` gains trailing `IReadOnlyList<AdminOrderTicketDto> Tickets, decimal RefundedAmount` (Σ all records). `cancellableUntil` and `cancellable` additionally require at least one Valid ticket; an admin row with none answers `notCancellableReason == "ticket_used"`.

- [ ] **Step 1: Write the failing tests**
  - `OrderCancelEndpointTests.Cancel_with_ticket_ids_cancels_only_those`: body `{ ticketIds: [J15] }` → 200, `status == "Paid"`, `tickets` J14 `Valid` / J15 `Cancelled`, `refunds` one item with `seats == [{row:"J",number:15}]`, `amount`, `status == "Refunded"`, `reason == "customer_cancelled"`; `cancellableUntil` still set.
  - `Cancel_without_a_body_or_with_an_empty_list_cancels_every_valid_ticket`: `PostAsync(url, null)`, `{}` and `{"ticketIds":[]}` on three orders → 200 `Refunded`.
  - `Ticket_of_another_order_is_400_and_changes_nothing` (Review Focus 3): the same customer's second order's ticket id → 400 title "Ticket not in this order."; both orders `Paid`, all tickets `Valid`, no record.
  - `Malformed_ticket_ids_are_400`: `{"ticketIds":"x"}` → 400; nothing changes.
  - `Already_cancelled_is_409_with_reason`: `reason == "already_cancelled"`.
  - `Payment_time_refunds_are_listed_without_seats`: a `seats_taken` order's DTO has one refund with empty `seats`.
  - `Cancellable_until_is_null_without_a_valid_ticket`: only Used tickets left → `cancellableUntil == null`.
  - `Pdf_of_a_partly_cancelled_order_leaves_out_cancelled_seats` (Review Focus 4): 3 seats, cancel one → `tickets.pdf` has 2 pages.
  - `BoxOfficeOrderCancelTests.Cancel_with_ticket_ids_returns_the_row_with_ticket_states` (`tickets` states and `paidPrice`, `refundedAmount ==` the seat's price, `cancellable == true`, `status == "Paid"`), `Search_marks_an_order_with_only_used_tickets_left_as_ticket_used`, `Cancel_already_cancelled_is_409_with_reason`, `Cancel_unknown_ticket_is_400`.
- [ ] **Step 2: Run** `cd api && dotnet test --filter "FullyQualifiedName~OrderCancelEndpointTests|FullyQualifiedName~BoxOfficeOrderCancelTests"` — Expected: FAIL.
- [ ] **Step 3: Implement.** Both actions take `[FromBody] CancelOrderRequest? request` (switch to `[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)]` if a body-less POST answers 415); `unknown_ticket` → 400 `"Ticket not in this order."`, other refusals as today. `TicketsPdf` renders the document without its `Cancelled` tickets.
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: all pass.
- [ ] **Step 5: Commit**

```bash
git add api/src/Seatline.Api/Payments api/src/Seatline.Api/Controllers api/tests/Seatline.Api.Tests
git commit -m "feat(api): choose tickets in the cancel endpoints and list refunds in order DTOs"
```

### Task 6: Web — customer seat choice and refunds list

**Files:**
- Create: `web/src/lib/refunds.ts`, `web/src/lib/refunds.test.ts`, `web/src/components/RefundList.tsx`
- Modify: `web/src/lib/purchase.ts` (+ `purchase.test.ts`), `web/src/components/CancelOrderDialog.tsx`, `web/src/pages/OrderPage.tsx` (+ `OrderPage.test.tsx`), `web/src/i18n/en.ts`, `web/src/i18n/es.ts`, `web/src/i18n/index.test.ts`

**Interfaces:**
- Consumes: Task 5 JSON.
- Produces: `interface OrderTicket { id: string; seatId: string; row: string; number: number; status: TicketStatus; price: number }`; `interface OrderRefund { id: string; createdAt: string; amount: number; status: 'Pending' | 'Refunded'; reason: RefundReason; seats: { row: string; number: number }[] }`; `Order.tickets?: OrderTicket[]`, `Order.refunds?: OrderRefund[]`; `CANCEL_REFUSALS` gains `'already_cancelled'`; `purchaseApi.cancelOrder(id: string, ticketIds?: string[])` (body `{ ticketIds }` only when given); in `lib/refunds.ts` (Task 7 reuses both): `refundPreview(order: { amount: number; refunded: number; tickets: { id: string; status: TicketStatus; price: number }[] }, selected: ReadonlySet<string>): number` and `refundedTotal(refunds: { amount: number }[] | undefined): number`; `CancelOrderDialog({ order, open, onClose, onCancelled })` (the `seats` prop goes); `RefundList({ refunds }: { refunds: OrderRefund[] })`.

- [ ] **Step 1: Write the failing tests**
  - `refunds.test.ts`: `{amount: 15.75, refunded: 0, tickets: [a 7.88 Valid, b 7.87 Valid]}` with `{a}` → `7.88`, `{a,b}` → `15.75`; tickets `[a Cancelled, b Valid]`, `refunded: 7.89`, `{b}` → `7.86` (the remainder, not 7.87); `[a Used, b Valid]`, `{b}` → `7.87`; empty set → `0`; `refundedTotal([{amount: 1.1}, {amount: 2.2}]) === 3.3` (rounded to cents).
  - `purchase.test.ts`: `cancelOrder('o1', ['t1'])` posts `{"ticketIds":["t1"]}`; `cancelOrder('o1')` posts no body; `cancelRefusal` accepts `already_cancelled`.
  - `OrderPage.test.tsx`, new fixture `partlyRefunded` (amount 23.63; tickets G8 7.88 Valid, G9 7.87 Valid, G10 7.88 Cancelled; one Refunded `customer_cancelled` refund of 7.88 for G10):
    - `the dialog lists the valid seats ticked and the refund follows the selection`: a fieldset with legend `t.order.cancelDialog.legend`, checkboxes `seatOption('G8', '€7.88')` and `seatOption('G9', '€7.87')`, both checked; `refund('€15.75')`; unticking G9 → `refund('€7.88')`; unticking both disables `t.order.cancelDialog.confirm`.
    - `confirming sends the ticked seats`: `cancelOrder` called with `('o1', [G8 id])`.
    - `already_cancelled reads naturally and reloads the order`: alert `t.order.cancelRefusals.already_cancelled`.
    - `reopening after a partial cancel lists only the remaining seats` (Review Focus 5): untick G9, confirm (the mutation answers G8 Cancelled plus its refund), reopen → one checkbox G9, checked, `refund('€7.87')`.
    - `a partly refunded order lists its refunds`: heading `t.order.refunds.heading`; the row `t.order.refunds.row(<date>, 'G10', '€7.88')` with `t.order.refunds.done` and `t.order.refunds.reasons.customer_cancelled`; a Pending refund shows `t.order.refunds.pending`; a refund with no seats uses the `null`-seats form; a Refunded order shows the list too.
    - `a pending refund keeps the order refreshing`: fake timers; a Paid order with a Pending refund → `purchaseApi.order` called again after 2 s.
  - `index.test.ts`: every new en/es string of Global Constraints, literally.
- [ ] **Step 2: Run** `cd web && npx vitest run src/lib/refunds.test.ts src/lib/purchase.test.ts src/pages/OrderPage.test.tsx src/i18n/index.test.ts` — Expected: FAIL.
- [ ] **Step 3: Implement.** The dialog takes the Valid tickets from `order.tickets` and resets the selection (all ticked) and the error each time it opens; without `order.tickets` (older API) it shows the old seat line and sends no body. Seat names via `t.screening.seatName`, amounts via the page's `euro`. `RefundList` dates read `${formatShortDate(createdAt)}, ${formatTime(createdAt)}`; it renders under the tickets of a Paid order and under the reason of a Refunded one whenever `refunds` is non-empty. The order polls (inside the existing 60 s window) while any refund is Pending.
- [ ] **Step 4: Run** `cd web && npm run lint && npm run format:check && npm test && npm run build` — Expected: clean, all pass.
- [ ] **Step 5: Commit**

```bash
git add web/src/lib web/src/components web/src/pages/OrderPage.tsx web/src/pages/OrderPage.test.tsx web/src/i18n
git commit -m "feat(web): choose the seats to cancel and list refunds on the order page"
```

### Task 7: Web — box office seat choice

**Files:**
- Modify: `web/src/lib/adminOrders.ts` (+ `adminOrders.test.ts`), `web/src/pages/admin/OrdersPage.tsx` (+ `OrdersPage.test.tsx`, `OrdersPage.es.test.tsx`), `web/src/i18n/en.ts`, `web/src/i18n/es.ts`, `web/src/i18n/index.test.ts`

**Interfaces:**
- Consumes: Task 5 JSON; Task 6 `refundPreview`.
- Produces: `interface AdminOrderTicket { id: string; row: string; number: number; status: TicketStatus; paidPrice: number }`; `AdminOrder.tickets: AdminOrderTicket[]`, `AdminOrder.refundedAmount: number`; `ADMIN_CANCEL_REFUSALS` gains `'already_cancelled'`; `adminOrdersApi.cancel(id: string, ticketIds?: string[])`.

- [ ] **Step 1: Write the failing tests** (fixtures gain `tickets` J14/J15 Valid 8.50 and `refundedAmount: 0`):
  - `adminOrders.test.ts`: `cancel('o1', ['t1'])` posts `{"ticketIds":["t1"]}`; `adminCancelRefusal` accepts the six codes.
  - `OrdersPage.test.tsx`: `rows show used and cancelled seats` (`seatState('J14', ticketStatus.Used)`; a Cancelled seat struck through with `ticketStatus.Cancelled`); `the dialog lists the valid seats ticked` (legend `t.adminOrders.legend`, checkboxes J14 and J15 checked, `confirm(email, '€17.00', 'J14, J15')`; unticking J15 → `confirm(email, '€8.50', 'J14')`; none ticked disables `confirmAction`); `confirming sends the ticked seats and reports the seats cancelled` (`cancel` called with `('o1', [J14 id])`; the response row stays Paid with `refundedAmount: 8.5` → status text `seatsCancelled('€8.50')`); confirming every seat still shows `cancelled(...)` with `updated.refundedAmount − target.refundedAmount`; the `already_cancelled` refusal shows `refusals.already_cancelled` and refetches.
  - `OrdersPage.es.test.tsx`: the Spanish legend, seat state and `seatsCancelled` text.
- [ ] **Step 2: Run** `cd web && npx vitest run src/lib/adminOrders.test.ts src/pages/admin` — Expected: FAIL.
- [ ] **Step 3: Implement** in `OrdersPage`: the row's seat line comes from `tickets` (Used/Cancelled with `seatState`, Cancelled struck through); the dialog lists the target's Valid tickets as checkboxes, all ticked and reset whenever the target changes; the amount is `refundPreview({ amount: total, refunded: refundedAmount, tickets: tickets.map((t) => ({ ...t, price: t.paidPrice })) }, selected)`.
- [ ] **Step 4: Run** `cd web && npm run lint && npm run format:check && npm test && npm run build` — Expected: clean, all pass.
- [ ] **Step 5: Commit**

```bash
git add web/src/lib/adminOrders.ts web/src/lib/adminOrders.test.ts web/src/pages/admin web/src/i18n
git commit -m "feat(web): the box office chooses which seats of a purchase to cancel"
```

### Task 8: Demo data, README and e2e

**Files:**
- Modify: `api/src/Seatline.Api/Data/DemoSalesSeeder.cs`, `README.md` (feature tour at lines 62-65, "Cancellations and refunds" at 220-250), `e2e/tests/purchase.spec.ts`
- Test: `api/tests/Seatline.Api.Tests/DemoSalesSeederTests.cs`

**Interfaces:**
- Consumes: everything above. Produces: `DemoSalesSeeder.PartlyCancelledOrders = 1`.

- [ ] **Step 1: Write the failing tests**
  - `DemoSalesSeederTests.Seeds_one_partly_cancelled_order`: exactly one seeded `Paid` order of an upcoming screening (not one of the three fully cancelled ones) has one `customer_cancelled` Refunded record with `!ClosesOrder` and `Amount ==` the cancelled ticket's `PaidPrice`, exactly one `Cancelled` ticket (linked) and at least one `Valid`; the cancelled seat has no reservation row, the others are Sold; one `NotSent` Cancellation row with that `RefundId`; seeding again adds nothing.
  - `e2e/tests/purchase.spec.ts` `customer cancels one of two seats and keeps the other`: buy two seats of a screening 5 h out, wait for "Cancel purchase", untick the second seat's checkbox, "Yes, cancel and refund" → heading "Purchase confirmed" stays; "Refunds" heading and one row with that seat and "Refunded" (within 30 s); the ticket list shows one "Cancelled" and one "Valid"; cancel again (one checkbox, ticked) → "Your payment was refunded".
- [ ] **Step 2: Run** `cd api && dotnet test --filter "FullyQualifiedName~DemoSalesSeederTests"` — Expected: FAIL.
- [ ] **Step 3: Implement.** In one more upcoming screening the first group of at least two seats cancels its last seat (seat order): that ticket Cancelled and linked to its record, no reservation row for its seat, a `NotSent` Cancellation row composed with `SeatsRemain: true`; skipped when a seeded record with `!ClosesOrder` already exists. README: the tour line and the section describe choosing seats, refund records (one key per record, the remainder rule, Pending records resumed by the sweeper), the optional `ticketIds` body, `already_cancelled`, the order page's refunds list, and that `ticket_used` now concerns a selected seat.
- [ ] **Step 4: Run** `cd api && dotnet test`, then `docker compose up -d --build && cd e2e && npx playwright test` — Expected: all pass.
- [ ] **Step 5: Commit**

```bash
git add api/src/Seatline.Api/Data/DemoSalesSeeder.cs api/tests/Seatline.Api.Tests/DemoSalesSeederTests.cs README.md e2e/tests/purchase.spec.ts
git commit -m "feat: seed a partly cancelled purchase, document partial cancels and test them end to end"
```

---

## Amendments (binding; they override any task text above)

A1. **Stripe idempotency beyond 24 h (Task 1 + Task 2).** Stripe forgets idempotency keys after 24 h, so the Stripe
gateway must not rely on the key alone. `StripePaymentGateway.RefundAsync` sends the refund record id as refund
metadata (`seatline_refund_id`) and, before creating a refund, lists the payment's existing refunds and returns
without creating one if a refund with that metadata already exists (succeeded or pending). The simulated gateway keeps
its own record by key. Test (Stripe gateway tests, with the existing fake HTTP handler): a second `RefundAsync` for
the same record id after the key would have expired creates no second refund.

A2. **Email copy on a partial cancel (Task 3).** When the refund does not close the order, the heading and the reason
line speak about seats, not the purchase:
- heading: en "Some seats of your purchase have been cancelled" / es "Se han cancelado butacas de tu compra";
- reason, customer: en "You cancelled these seats." / es "Has cancelado estas butacas.";
- reason, box office: en "The box office cancelled these seats." / es "La taquilla ha anulado estas butacas.";
- then the spec line en "Your other seats are still valid." / es "Tus otras butacas siguen siendo válidas.".
When the refund closes the order the copy stays as today ("Your purchase has been cancelled" / "Tu compra se ha
cancelado" and the existing reason lines). Tests cover both, en and es.

A3. **`ticket_used` refusal copy (Task 6 + Task 7).** It now means a chosen seat was used:
customer en "One of the seats you chose has already been used at the door." / es "Una de las butacas que elegiste ya
se ha usado en la puerta."; box office en "One of those seats has already been used at the door." / es "Una de esas
butacas ya se ha usado en la puerta.". Update the literal i18n tests.
