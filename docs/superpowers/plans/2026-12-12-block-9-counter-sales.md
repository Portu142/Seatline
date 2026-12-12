# Block 9: Counter Sales Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Box office staff sell seats at the counter on the live seat map, take cash or card outside any gateway, print
the tickets PDF, optionally email them, and later find and cancel those sales like any other order.

**Architecture:** A counter order is an ordinary `Order` with no customer (`UserId` null), the seller in `SoldById`,
provider `counter` and a payment method. Staff hold seats through the existing hold endpoint (the hold is theirs);
`CounterSaleService` opens the order under the same coupon lock as checkout and then runs a counter variant of the
locked Paid decision (`ConfirmHoldAsync`, tickets, optional email row) with no gateway. Refunds of counter orders skip
the gateway and complete at once; "no email, no charge" and the "confirming" refusal ignore counter orders.

**Tech Stack:** .NET 10, EF Core + Npgsql, xUnit v3 + Testcontainers; React 19 + TypeScript, TanStack Query, Vitest;
Playwright.

**Spec:** `docs/superpowers/specs/2026-12-12-block-9-counter-sales-design.md`

## Global Constraints

- Code, docs and commits in English; Conventional Commits, no attribution trailers; new files mode 100644.
- Every user-facing string in English and Spanish (`web/src/i18n/en.ts`, `es.ts`; server copy follows `Order.Language`).
- Admin policy only (`AuthPolicies.Admin`) for every counter endpoint; validators and customers get 403.
- Provider constant `PaymentProviders.Counter = "counter"`; payment methods `PaymentMethods.Cash = "cash"`,
  `PaymentMethods.Card = "card"`.
- Selling allowed while the screening is Scheduled and `now < StartsAt`; no other cutoff.
- Lock order stays: order row → `AdvisoryLocks.HoldPayment(holdId)` → reservation locks on their own connection; no
  gateway call while a lock is held.
- **Purchase code ruling (deviates from the spec's "first 8 characters"):** order ids are `Guid.CreateVersion7`, whose
  first 8 hex digits are a timestamp shared by every order created in the same ~65 s. The purchase code is therefore
  the **last** 8 hex digits of the id, upper case (`OrderCode.For(Guid)`), and the existing order number on the PDF,
  the email and the PDF file name switches to the same value so customers and staff see one code everywhere.
- Counter copy (exact):
  - Tab: en "Sell" / es "Vender" (first tab in `AdminLayout`, route `/admin/sell`; `/admin` index still redirects to
    movies).
  - Pay buttons: en "Paid in cash" / es "Cobrado en efectivo"; en "Paid by card" / es "Cobrado con tarjeta".
  - Success: en "Sale complete. Purchase code {code}." / es "Venta completada. Código de compra {code}."; buttons en
    "Print tickets" / es "Imprimir entradas", en "New sale" / es "Nueva venta".
  - Refund message after a counter cancel: en "Seats cancelled. Give back {amount} in cash." / "Seats cancelled. Give
    back {amount} by card." — es "Butacas anuladas. Devuelve {amount} en efectivo." / "Butacas anuladas. Devuelve
    {amount} con tarjeta."
  - Channel label in Purchases: en "Counter · cash" / "Counter · card" — es "Taquilla · efectivo" / "Taquilla ·
    tarjeta"; online rows show en "Online" / es "Web".

## Review Focus

1. **A seat held online while staff sell it** — the counter sale gets the usual 409 seats-not-available and nothing is
   sold or recorded. Test in Task 2.
2. **Counter confirmation email ends Failed** — the order stays Paid, no refund record, seats stay sold. Test in Task 3.
3. **A counter order refunded while the gateway would fail** — the refund completes anyway (no gateway call at all).
   Test in Task 3 with `RecordingPaymentGateway` set to throw.
4. **The email given at the counter belongs to a customer account** — that customer's "My tickets", order page and
   cancel never see the counter order (404). Test in Task 3.
5. **Selling 5 minutes before the screening starts** — succeeds; at `StartsAt` it is refused with 409
   `screening_started`. Test in Task 2.

---

### Task 1: Counter order data and the purchase code

**Files:**
- Modify: `api/src/Seatline.Api/Payments/Order.cs` (nullable `UserId`, new properties, constants)
- Create: `api/src/Seatline.Api/Payments/OrderCode.cs`
- Modify: `api/src/Seatline.Api/Data/AppDbContext.cs`, new migration `AddCounterSales`
- Modify: `api/src/Seatline.Api/Tickets/TicketDocuments.cs`, `Tickets/TicketPdf.cs`, `Emails/TicketEmailRenderer.cs`
- Modify: every compile site that reads `Order.UserId` as non-null (simulated payments, customer cancel, seeders,
  admin order search, coupon rules, `PaymentEventHandler.DecidePaidAsync`)
- Modify: `web/src/lib/tickets.ts` (PDF file name)
- Test: `api/tests/Seatline.Api.Tests/SchemaTests.cs`, `TicketPdfTests.cs`, `EmailSenderTests.cs` (or the renderer
  test that asserts the order number), `web/src/lib/tickets.test.ts`

**Interfaces:**
- Produces: `Order.UserId : Guid?`; `Order.SoldById : Guid?`; `Order.PaymentMethod : string?`;
  `Order.CustomerEmail : string?` (max 256); `PaymentProviders.Counter`; `static class PaymentMethods { Cash, Card,
  bool IsValid(string?) }`; `static class OrderCode { string For(Guid orderId); bool TryNormalize(string? input, out
  string code) }` (8 hex digits, case-insensitive, trimmed); `Order.IsCounter => Provider == PaymentProviders.Counter`.
- `TicketDocument.CustomerEmail` becomes `string?`: the order's `CustomerEmail` when the order is a counter order, the
  account email otherwise.

- [ ] **Step 1: Failing tests**
  - `SchemaTests.Orders_user_is_optional_and_counter_columns_exist`: insert an order with `UserId = null`,
    `Provider = "counter"`, `PaymentMethod = "cash"`, `SoldById = <admin id>`, `CustomerEmail = null`; it round-trips.
  - `SchemaTests.Counter_orders_need_a_seller_and_a_method`: a check constraint refuses `Provider = 'counter'` with
    `SoldById` or `PaymentMethod` null, and refuses `PaymentMethod` not in (`cash`,`card`); an online order with
    `UserId` null is refused (`Provider <> 'counter'` ⇒ `UserId` not null).
  - `OrderCodeTests`: `OrderCode.For(Guid.Parse("0193b1c2-0000-7000-8000-00000a1b2c3d"))` == `"0A1B2C3D"`; `TryNormalize(" 0a1b2c3d ")` → `"0A1B2C3D"`; `TryNormalize("0A1B2C3")` and `"ZZZZZZZZ"` → false.
  - `TicketPdfTests` / renderer test: the order number printed is `OrderCode.For(orderId)`; file name is
    `seatline-tickets-{last 8 hex, lower}.pdf`.
  - `TicketDocuments` test: a counter order with `CustomerEmail = "walkin@example.com"` yields that address; with none
    it yields null and the PDF still renders.
  - `tickets.test.ts`: the web file name helper uses the last 8 hex digits.
- [ ] **Step 2: Run them, expect failures**
  Run: `cd api && dotnet test --filter "SchemaTests|OrderCodeTests|TicketPdfTests|TicketDocument"` and
  `cd web && npx vitest run src/lib/tickets.test.ts`. Expected: FAIL (missing members / wrong code).
- [ ] **Step 3: Implement** the entity changes, check constraints, migration (existing rows keep their `UserId`),
  `OrderCode`, the document/PDF/email changes, and null handling at every `Order.UserId` read (`dotnet build` lists
  them). `TicketEmailRenderer.OrderNumber` delegates to `OrderCode.For`.
- [ ] **Step 4: Run the full API and web suites.** Expected: all pass.
- [ ] **Step 5: Commit** `feat(api): store counter orders and print one purchase code`

### Task 2: Sell at the counter (API)

**Files:**
- Create: `api/src/Seatline.Api/Payments/CounterSaleService.cs`, `Controllers/CounterSalesController.cs`,
  `Payments/CounterSaleContracts.cs`
- Modify: `Pricing/CouponRules.cs`, `Payments/CheckoutService.cs` (share order opening and pricing),
  `Payments/PaymentEventHandler.cs` (counter Paid decision), `Program.cs`
- Test: `api/tests/Seatline.Api.Tests/CounterSaleTests.cs`

**Interfaces:**
- Consumes: Task 1 members.
- Produces:
  - `CouponRules.CheckAsync(string code, Guid? customerId, Guid holdId, CancellationToken ct)` — `customerId` null
    skips the per-customer "already used" rule; the global limit, expiry and active checks stay.
  - `record CounterSaleRequest(Guid HoldId, IReadOnlyList<SeatTypeChoiceDto>? Seats, string? CouponCode, string
    PaymentMethod, string? Email, string? Language)` (`Seats` is the same per-seat type choice the checkout body uses).
  - `record CounterQuoteRequest(Guid HoldId, IReadOnlyList<SeatTypeChoiceDto>? Seats, string? CouponCode)` → same
    response shape as the existing hold quote.
  - `record CounterSaleDto(Guid OrderId, string Code, decimal Total, IReadOnlyList<AdminOrderSeatDto> Seats)`.
  - `POST /api/admin/counter-sales/quote` → 200 quote / 404 hold not found / 409 closed.
  - `POST /api/admin/counter-sales` → 201 `CounterSaleDto`; 400 bad method or invalid email (`EmailAddressAttribute`);
    404 hold not found (not the caller's or expired-and-empty); 409 problem titles reused from checkout: "Seats not
    available." (seats taken), "Coupon not accepted." with the rejection code, and `screening_started` /
    `screening_cancelled` codes when closed.
  - `CounterSaleService.SellAsync(Guid staffId, CounterSaleRequest request, CancellationToken ct) ->
    Task<CounterSaleResult>` (sealed records: `Sold(Order)`, `NotFound`, `Closed(string Code)`, `SeatsTaken`,
    `CouponRejected(string Reason)`, `Invalid(string Field)`).
  - `PaymentEventHandler.DecideCounterPaidAsync(Guid orderId, CancellationToken ct) -> Task<bool>` — true when Paid.

- [ ] **Step 1: Failing tests** in `CounterSaleTests` (admin signs in via `TestUsers`; holds via the public hold
  endpoint):
  - `Admin_sells_held_seats_for_cash`: 201; order Paid, `UserId` null, `SoldById` = admin, `Provider` "counter",
    `PaymentMethod` "cash", `PaidAt` set, `ProviderPaymentId` null; tickets Valid for each seat; reservations Sold;
    `Total` equals the quote.
  - `Sale_with_email_queues_the_confirmation_in_the_chosen_language`: email "walkin@example.com", language "es" → one
    Confirmation row to that address, `Language` "es".
  - `Sale_without_email_writes_no_email_row`.
  - `Seat_taken_online_is_refused` (Review Focus 1): a customer holds seat X first; staff hold fails or staff's hold
    lost X after expiry and a customer sold it → 409 "Seats not available.", no Paid order, no tickets.
  - `Five_minutes_before_start_is_allowed_and_start_is_refused` (Review Focus 5).
  - `Coupon_counts_against_its_limit_but_not_per_customer`: a coupon with limit 2 used once online by the admin's
    own account still applies at the counter; after two active uses the third sale gets "Coupon not accepted."
    `exhausted`.
  - `Validator_and_customer_get_403`.
  - `Invalid_method_or_email_is_400`.
  - `Quote_matches_sale_total` for General + Reduced + percent coupon.
- [ ] **Step 2: Run** `cd api && dotnet test --filter CounterSaleTests`. Expected: FAIL (404 route).
- [ ] **Step 3: Implement.** `SellAsync` validates, prices through the shared pricing path with `customerId: null`,
  opens a Pending counter order under the coupon lock exactly as checkout does (re-pricing under the lock), then calls
  `DecideCounterPaidAsync`. That method follows `DecidePaidAsync`'s locked steps but: a sale that cannot complete
  (seats taken, screening cancelled or started) sets the order Expired with no refund record and returns false; the
  direct-sale fallback passes the hold owner (`SoldById`) as the user; the email row is written only when
  `CustomerEmail` is set. Release nothing on failure beyond what `DecidePaidAsync`'s failure path already leaves to the
  hold expiry.
- [ ] **Step 4: Run** `dotnet test --filter "CounterSaleTests|CheckoutTests|CheckoutPricingTests|Coupon"`, then the
  full API suite. Expected: all pass.
- [ ] **Step 5: Commit** `feat(api): sell held seats at the counter`

### Task 3: Counter orders in refunds, emails and customer views (API)

**Files:**
- Modify: `Payments/PaymentEventHandler.cs` (`CompleteRefundAsync`, `CancelRefusalAsync`,
  `HandleEmailUndeliverableAsync`), `Controllers/AdminScreeningsController.cs` (cancel response),
  `Payments/OrderLifecycle.cs` if the sweeper's resume path needs it
- Test: `api/tests/Seatline.Api.Tests/CounterRefundTests.cs`

**Interfaces:**
- Produces: the screening cancel response keeps every existing field and adds
  `counterRefunds: { purchases: int, cash: decimal, card: decimal }` — the counter orders of that screening still Paid
  at cancel time and the not-yet-refunded amount of each, split by method (zeros when none).

- [ ] **Step 1: Failing tests** in `CounterRefundTests`:
  - `Box_office_cancel_of_a_counter_order_refunds_without_the_gateway` (Review Focus 3): gateway set to throw; cancel
    one of two seats → refund record Refunded with `CompletedAt`, no gateway call recorded, order still Paid; cancel
    the rest → order Refunded.
  - `Counter_order_is_never_confirming`: with its confirmation row Pending, the box office cancel succeeds.
  - `Failed_confirmation_does_not_refund_a_counter_order` (Review Focus 2): `HandleEmailUndeliverableAsync` on a
    counter order → still Paid, no refund record, seats Sold.
  - `Cancellation_email_only_when_the_order_has_an_email`.
  - `Screening_cancel_refunds_counter_orders_and_reports_amounts`: one cash (17.00) and one card (8.50) counter order
    plus one online order → response `counterRefunds` = `{ purchases: 2, cash: 17.00, card: 8.50 }`; after the
    background refund both counter orders end Refunded with no gateway call; the online one goes through the gateway.
  - `Customer_endpoints_never_show_counter_orders` (Review Focus 4): counter order with the customer's own email →
    customer `GET /api/orders/{id}`, `/tickets.pdf`, `/email`, `POST /cancel` → 404; `GET /api/tickets` excludes it.
- [ ] **Step 2: Run** `dotnet test --filter CounterRefundTests`. Expected: FAIL.
- [ ] **Step 3: Implement**: `CompleteRefundAsync` skips the gateway (and the missing-payment-id error) when the order
  is a counter order; `CancelRefusalAsync` skips the confirming check for counter orders;
  `HandleEmailUndeliverableAsync` returns without cancelling a counter order (log at information); the screening
  cancel computes `counterRefunds` before starting the background refunds.
- [ ] **Step 4: Run** the full API suite. Expected: all pass.
- [ ] **Step 5: Commit** `feat(api): refund counter sales at the counter`

### Task 4: Find counter sales, print their PDF, split sales (API)

**Files:**
- Modify: `Controllers/AdminOrdersController.cs`, `Controllers/AdminOrderContracts.cs`, `Sales/SalesQueries.cs`,
  `Sales/SalesContracts.cs`
- Test: `api/tests/Seatline.Api.Tests/AdminOrderSearchTests.cs` (create, or extend the existing admin orders tests),
  `SalesTests.cs`

**Interfaces:**
- Produces:
  - `GET /api/admin/orders?email=` | `?code=` — exactly one; neither or both → 400 "Email or code is required.";
    a malformed code → 400. Email search: the account's online orders plus counter orders whose `CustomerEmail`
    matches (trimmed, case-insensitive). Code search: orders whose id ends with the code (any channel, any of the
    listed statuses).
  - `AdminOrderDto` gains `string Code`, `string Channel` (`"online"` | `"counter"`), `string? PaymentMethod`,
    `string? Email` (the account email online, the `CustomerEmail` at the counter). `AdminOrderSearchDto.Customer`
    stays null for code searches.
  - `GET /api/admin/orders/{id}/tickets.pdf` → the PDF of any Paid order (file name from Task 1), 404 otherwise.
  - `ScreeningSalesDto` and `DaySalesDto` gain `int CounterTicketsSold`, `decimal CounterRevenue` (subsets of the
    existing totals, same counting rule: Paid orders, tickets not Cancelled, by screening day; revenue at paid price
    as the existing query computes it).

- [ ] **Step 1: Failing tests**: code search finds a counter order without email and an online order, case-insensitive;
  email search returns both channels for an address used online and at the counter; neither/both params → 400;
  admin PDF 200 for a counter order and 404 for a Refunded one; validator 403; sales day with 3 online and 2 counter
  tickets → totals 5, counter 2, counter revenue matches.
- [ ] **Step 2: Run** `dotnet test --filter "AdminOrder|SalesTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the full API suite. Expected: all pass.
- [ ] **Step 5: Commit** `feat(api): search counter sales by code and split sales by channel`

### Task 5: Sell tab (web)

**Files:**
- Create: `web/src/pages/admin/SellPage.tsx`, `web/src/pages/admin/SellPage.test.tsx`, `web/src/lib/counter.ts`,
  `web/src/lib/counter.test.ts`
- Modify: `web/src/App.tsx`, `web/src/pages/admin/AdminLayout.tsx`, `web/src/i18n/en.ts`, `es.ts`

**Interfaces:**
- Consumes: Task 2 endpoints; existing `SeatMap`, `SeatLegend`, `useSeatUpdates`, `purchaseApi` hold calls, the
  per-seat type choice and `PriceBreakdown` used by `ScreeningPage`.
- Produces: `counterApi.quote(body)`, `counterApi.sell(body) -> CounterSale`, `counterApi.ticketsPdfUrl(orderId)`;
  `type PaymentMethod = 'cash' | 'card'`.

- [ ] **Step 1: Failing tests** (`SellPage.test.tsx`, mocked fetch like `OrdersPage.test.tsx`):
  - lists today's and upcoming Scheduled screenings; choosing one shows the seat map;
  - selecting seats holds them and shows the server total;
  - "Paid in cash" posts `paymentMethod: 'cash'` with the hold id, chosen types, coupon and the optional email and
    language; on 201 shows "Sale complete. Purchase code {code}.", the seats and the total, with "Print tickets" (opens the admin PDF URL in a
    new tab) and "New sale" (back to an empty selection on the same screening);
  - 409 seats taken shows the existing seats-not-available message and refreshes the map; coupon rejection shows the
    existing coupon messages;
  - an invalid email blocks the pay buttons with an inline message; Spanish copy renders.
- [ ] **Step 2: Run** `cd web && npx vitest run src/pages/admin/SellPage.test.tsx src/lib/counter.test.ts`.
  Expected: FAIL.
- [ ] **Step 3: Implement** reusing the screening page's hold, map and pricing pieces (extract a shared hook or
  component where both pages need the same logic instead of copying it).
- [ ] **Step 4: Run** `npx vitest run`, `npx tsc -b`, `npm run lint`. Expected: all clean.
- [ ] **Step 5: Commit** `feat(web): sell seats at the counter`

### Task 6: Purchases, Sales and screening cancel for counter sales (web)

**Files:**
- Modify: `web/src/pages/admin/OrdersPage.tsx` (+ tests), `web/src/lib/adminOrders.ts`, `web/src/pages/admin/SalesPage.tsx`,
  `web/src/lib/sales.ts` (+ test), `web/src/pages/admin/ScreeningsPage.tsx` (+ test), i18n files

- [ ] **Step 1: Failing tests**:
  - Purchases: a "Code" search mode sends `?code=`; rows show the code and the channel label from Global Constraints
    and the email when present; after cancelling seats of a counter order the success message is the counter refund
    message with the right method and amount; the cancel dialog's refund line for a counter order says the money is
    given back at the counter (en "Give back {amount} at the counter." / es "Devuelve {amount} en taquilla.").
  - Sales: the day figures and each screening row show online and counter counts (en "Online {n} · Counter {m}" /
    es "Web {n} · Taquilla {m}") and counter revenue.
  - Screening cancel with counter sales: the confirmation result lists en "Give back at the counter: {cash} in cash,
    {card} by card ({n} purchases)." / es "Devuelve en taquilla: {cash} en efectivo y {card} con tarjeta ({n}
    compras)."; nothing extra when `purchases` is 0.
- [ ] **Step 2: Run** the three test files. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `npx vitest run`, `npx tsc -b`, `npm run lint`. Expected: all clean.
- [ ] **Step 5: Commit** `feat(web): show counter sales in purchases, sales and screening cancels`

### Task 7: Demo data, README and end-to-end

**Files:**
- Modify: `api/src/Seatline.Api/Data/DemoSalesSeeder.cs` (+ `DemoSalesSeederTests.cs`), `README.md`,
  `e2e/tests/purchase.spec.ts` (or a new `e2e/tests/counter.spec.ts`)

- [ ] **Step 1: Failing seeder test**: a fresh database gets 4 counter orders — cash with email, cash without, card
  with email, card without — Paid, `SoldById` = the admin, tickets Valid, counted in sales.
- [ ] **Step 2: Run** `dotnet test --filter DemoSalesSeederTests`. Expected: FAIL.
- [ ] **Step 3: Implement** the seeder; README: a "Sell at the counter" feature paragraph, the new endpoints in the API
  table, the roadmap line `- [x] **9. Counter sales** (done {date}): …` and remove "Counter sales at the box office"
  from the Next list (keep the CSV item for block 10).
- [ ] **Step 4: E2E spec** `admin sells two seats at the counter and finds the sale by its code`: admin signs in, Sell tab,
  picks a screening at least 420 minutes out that no other spec uses, two seats, cash, no email → purchase code shown;
  the PDF link responds 200 `application/pdf`; Purchases code search finds it. Run the full API and web suites and the
  e2e suite against the e2e stack. Expected: all pass.
- [ ] **Step 5: Commit** `feat: seed counter sales and document them`
