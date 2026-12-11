# Box Office Single-Order Cancel Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Box office staff find a customer's purchases by email and cancel one with a full refund, before the screening starts.

**Architecture:** A new refund reason `box_office_cancelled` goes through the existing locked `PaymentEventHandler.CancelPaidAsync` (owner check off) and behaves like `customer_cancelled` after the decision. A new `AdminOrdersController` searches by email and cancels. A new admin "Purchases" tab in the web uses them.

**Tech Stack:** .NET 10, EF Core + Npgsql, xUnit v3 + Testcontainers + FakeTimeProvider; React 19, TypeScript, TanStack Query, Vitest, oxlint.

**Spec:** `docs/superpowers/specs/2026-12-11-box-office-order-cancel-design.md` (adds to `docs/superpowers/specs/2026-12-10-block-8-cancellations-refunds-design.md`)

## Global Constraints

- Code, comments, docs, commits in English; Conventional Commits; no attribution trailers; new files mode 100644; no new packages.
- Refund reason string: `box_office_cancelled` (`RefundReasons.BoxOfficeCancelled`).
- Allowed while the screening is not Cancelled and `now < StartsAt`; no 2-hour window. Refused if any ticket is Used, or the confirmation is in flight (`CancelRules.ConfirmationInFlight`).
- Refusal codes: `not_paid`, `confirming`, `ticket_used`, `screening_cancelled`, `screening_started`. 409 title "Order cannot be cancelled." with `reason`.
- Lock order unchanged: order row → `AdvisoryLocks.HoldPayment` → (after commit) reservation locks on their own connection; no gateway call under a lock.
- Search: full email, trimmed, case-insensitive exact match; Paid/Refunding/Refunded orders only; newest first (CreatedAt desc); at most 50.
- Copy (exact): email reason en "The box office cancelled this purchase." / es "La taquilla ha anulado esta compra."; order page en "The box office cancelled this purchase. We refunded your money." / es "La taquilla ha anulado esta compra. Te hemos devuelto el dinero."; email heading for every reason en "Your purchase has been cancelled" / es "Tu compra se ha cancelado"; admin confirm en "Cancel {email}'s purchase? They will be refunded {amount} ({seats})." / es "¿Anular la compra de {email}? Se le devolverán {amount} ({seats})."; tab label en "Purchases" / es "Compras"; action en "Cancel" / es "Anular".
- Spanish is natural Spain Spanish; en/es stay type-identical (`es: Messages`).
- Test DB is shared: never leave a Paid order on a Cancelled screening; restore what you change in `finally`.

## Review Focus

1. Email typed with different case or surrounding spaces ("  Customer@Seatline.DEV ") must find the same customer — test in Task 1.
2. Box office cancel racing a customer cancel of the same order: exactly one refund, the loser gets `not_paid` — test in Task 1.
3. A non-admin (customer or validator) calling either admin endpoint gets 403 — test in Task 1.
4. The sweeper must release seats and resume refunds of `box_office_cancelled` orders exactly like customer cancels (a crash after commit must not strand seats) — test in Task 1.
5. After a successful cancel in the tab, the row updates in place to Refunding/Refunded and the button disappears; a 409 shows the translated reason and the list refetches — test in Task 2.

---

### Task 1: API — reason, cancel path, admin endpoints

**Files:**
- Modify: `api/src/Seatline.Api/Payments/Order.cs` (RefundReasons), `api/src/Seatline.Api/Payments/CancelRefusals.cs`, `api/src/Seatline.Api/Payments/CancelRules.cs`, `api/src/Seatline.Api/Payments/PaymentEventHandler.cs`, `api/src/Seatline.Api/Payments/OrderLifecycle.cs`, `api/src/Seatline.Api/Emails/CancellationEmailRenderer.cs`
- Create: `api/src/Seatline.Api/Controllers/AdminOrdersController.cs`, admin order DTOs next to it (follow how other admin controllers place contracts)
- Test: create `api/tests/Seatline.Api.Tests/BoxOfficeOrderCancelTests.cs`; extend `CancellationEmailTests.cs`, `RoleAccessTests.cs`

**Interfaces:**
- Produces: `RefundReasons.BoxOfficeCancelled = "box_office_cancelled"`; `CancelRefusals.ScreeningStarted = "screening_started"`; `PaymentEventHandler.CancelByBoxOfficeAsync(Guid orderId, CancellationToken ct) -> Task<string?>` (null = cancelled, else a refusal code; `not_found` for unknown); a shared pure rule `CancelRules.BoxOfficeRefusal(ScreeningStatus status, DateTimeOffset startsAt, DateTimeOffset now) -> string?` (`screening_cancelled` / `screening_started` / null).
- HTTP: `GET /api/admin/orders?email=` → `AdminOrderSearchDto(AdminCustomerDto? Customer, IReadOnlyList<AdminOrderDto> Orders)`; `AdminCustomerDto(string Name, string Email)`; `AdminOrderDto(Guid Id, string MovieTitle, DateTimeOffset StartsAt, string Auditorium, IReadOnlyList<AdminOrderSeatDto> Seats, decimal Total, string Status, string? RefundReason, bool Cancellable, string? NotCancellableReason, string Language)`; `AdminOrderSeatDto(string Row, int Number)`. `POST /api/admin/orders/{id}/cancel` → 200 `AdminOrderDto`, 404 "Order not found.", 409 "Order cannot be cancelled." + `reason`. Both `[Authorize(Policy = AuthPolicies.Admin)]`. JSON camelCase as elsewhere.

- [ ] **Step 1: Write failing tests** in `BoxOfficeOrderCancelTests` (follow `OrderCancellationTests` / `OrderCancelEndpointTests` setup):
  - `Box_office_cancels_a_paid_order_inside_two_hours`: screening starts in 30 min, confirmation Sent → `CancelByBoxOfficeAsync` returns null; order Refunded with `RefundReason == "box_office_cancelled"`; tickets Cancelled; seats released (no Sold reservation for the hold); exactly one gateway refund; one Cancellation outbox row.
  - `Box_office_cannot_cancel_after_the_start` → `"screening_started"` at `now == StartsAt`; allowed at `StartsAt - 1s`.
  - `Box_office_cannot_cancel_a_used_ticket` → `"ticket_used"`, order stays Paid, tickets unchanged.
  - `Box_office_waits_for_the_confirmation` (Pending row) → `"confirming"`.
  - `Box_office_and_customer_cancel_race_refunds_once`: run both in parallel 10 times on fresh orders; exactly one returns null, the other `not_paid`; exactly one refund each order.
  - `Sweeper_releases_seats_of_a_box_office_cancel`: an order committed Refunding/`box_office_cancelled` with seats still Sold and the gateway down → after the sweeper tick seats released and refund completed.
  - Endpoint tests: `Search_matches_email_case_insensitively_and_trimmed` (query `"  Customer@Seatline.DEV "`), `Search_lists_newest_first_and_marks_cancellable` (a started order has `cancellable == false`, `notCancellableReason == "screening_started"`), `Search_blank_email_is_400`, `Search_unknown_email_is_empty`, `Cancel_returns_the_updated_row`, `Cancel_refusal_is_409_with_reason`, `Cancel_unknown_is_404`.
  - `RoleAccessTests`: customer and validator get 403 on both endpoints.
  - `CancellationEmailTests`: box_office reason line in en/es (exact copy above); heading is the neutral one for all three reasons in en/es.
- [ ] **Step 2: Run** `cd api && dotnet test --filter "BoxOfficeOrderCancelTests|RoleAccessTests|CancellationEmailTests"` — expected FAIL (types missing).
- [ ] **Step 3: Implement.** `CancelByBoxOfficeAsync` calls `CancelPaidAsync(orderId, RefundReasons.BoxOfficeCancelled, ownerId: null, ct)` and on success runs the same after-commit release + refund as the customer path. In `CancelPaidAsync`, the box office reason refuses with `CancelRules.BoxOfficeRefusal(...)` then the confirmation-in-flight check (reuse what `CustomerRefusalAsync` does for confirming); the Used check already applies (reason ≠ ScreeningCancelled). `ReleasesSeats` and `OrderLifecycle.ReleaseCancelledSeatsAsync` filter include the new reason. The search's `Cancellable` uses the same rules (BoxOfficeRefusal, any Used ticket, confirmation in flight; status Paid). Email renderer: add `BoxOfficeReason` copy and the neutral heading.
- [ ] **Step 4: Run** the filtered tests, then the full `cd api && dotnet test` — expected all pass (≥515 + new).
- [ ] **Step 5: Commit** `feat(api): the box office cancels a single order`.

### Task 2: Web — Purchases tab, reason texts, order-page link

**Files:**
- Create: `web/src/lib/adminOrders.ts` (+ `.test.ts`), `web/src/pages/admin/OrdersPage.tsx` (+ `.test.tsx`)
- Modify: `web/src/pages/admin/AdminLayout.tsx` (tab between Sales and Tariffs → `/admin/orders`), `web/src/App.tsx` (lazy route), `web/src/i18n/en.ts`, `web/src/i18n/es.ts`, `web/src/i18n/index.test.ts`, `web/src/lib/purchase.ts` (`RefundReason` union gets `'box_office_cancelled'`), `web/src/components/TicketRow.tsx` + `web/src/pages/OrderPage.tsx` (hide "View purchase" on the order page; keep in My tickets)

**Interfaces:**
- Consumes: Task 1 HTTP contracts.
- Produces: `adminOrdersApi.search(email: string): Promise<AdminOrderSearch>`, `adminOrdersApi.cancel(id: string): Promise<AdminOrder>`; `adminCancelRefusal(error: unknown): AdminCancelRefusal | null` where `AdminCancelRefusal = 'not_paid' | 'confirming' | 'ticket_used' | 'screening_cancelled' | 'screening_started'`.

- [ ] **Step 1: Write failing tests:**
  - `adminOrders.test.ts`: search calls `GET /api/admin/orders?email=<encoded>`; cancel `POST /api/admin/orders/{id}/cancel`; `adminCancelRefusal` accepts the five codes and nothing else.
  - `OrdersPage.test.tsx`: typing an email + Search lists rows (film, date, seats "J14, J15", total "17,00 €" in es, status); a non-cancellable row shows its translated reason and no button; clicking Cancel opens the dialog with the exact confirm copy (en and es); confirming calls cancel and the row shows Refunding/Refunded without the button; a 409 `ticket_used` shows the translated reason and refetches; empty result shows a "no purchases for this email" message; blank email does not search.
  - `index.test.ts`: literal tests for the admin confirm text in en/es and the box office order-page text.
  - `OrderPage.test.tsx`: ticket rows on the order page have no "View purchase" link; `TicketsPage`/TicketRow test keeps it in My tickets.
- [ ] **Step 2: Run** `cd web && npx vitest run src/lib/adminOrders.test.ts src/pages/admin/OrdersPage.test.tsx` — expected FAIL.
- [ ] **Step 3: Implement** following `ScreeningsPage`/`CouponsPage` patterns (TanStack Query, existing Dialog component with its `locked` prop while cancelling, euro formatter already used elsewhere). Order-page text for `box_office_cancelled` uses the exact copy.
- [ ] **Step 4: Run** full `npx vitest run` (3 times), `npx tsc -b`, `npm run -s lint` — all clean.
- [ ] **Step 5: Commit** `feat(web): purchases tab for the box office to cancel an order`.

### Task 3: Docs

**Files:** `README.md`, `docs/deployment.md` only if it lists endpoints.

- [ ] **Step 1:** README: in "Cancellations and refunds" add the box office single-order cancel (search by email, until the start, no used tickets, reason `box_office_cancelled`); add both endpoints to the endpoint table; admin tab list includes Purchases; Next/roadmap untouched otherwise.
- [ ] **Step 2:** Check every README claim against the code from Tasks 1–2.
- [ ] **Step 3: Commit** `docs: box office order cancel in the README`.
