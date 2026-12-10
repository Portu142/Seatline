# Block 7 — Ticket Types and Coupons Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Customers pick a ticket type per seat and may apply a coupon; the server prices every order, stores the
type and paid price of each ticket, and never lets a coupon exceed its uses; the box office manages tariffs and
coupons.

**Architecture:** A new `Pricing/` feature folder in the API holds the entities, one pure price calculator, the
coupon rules and the admin/public controllers. Checkout (`Payments/CheckoutService`) calls the calculator and
reserves coupon uses under a new advisory lock; downstream reads (orders, tickets, door, documents, sales) gain
fields only. The web adds `lib/pricing.ts`, a `PriceBreakdown` component shared by the desktop panel and the
mobile bar, and two admin tabs.

**Tech Stack:** .NET 10, EF Core 10 + Npgsql, xUnit v3 + Testcontainers; React 19, TypeScript, Vite, Tailwind 4,
TanStack Query, React Hook Form + zod, Vitest; Playwright.

**Spec:** `docs/superpowers/specs/2026-12-09-block-7-ticket-types-coupons-design.md`

## Global Constraints

- Price rules (spec): type price = screening price × (1 − % / 100), rounded to cents half away from zero, never
  below 0.50 € a seat; coupon on the subtotal (Percent rounded to cents, Amount as is), capped so the total is at
  least 0.50 €; discount spread over seats by list price, remainder on the last seat in seat order;
  `Amount = Σ ListPrice − Discount = Σ PaidPrice`.
- Seeded types: **General** / **General** (0 %, `IsDefault`, no proof), **Reduced** / **Reducida** (25 %, proof).
  Demo coupon `ESTRENO10`: Percent 10, 500 uses, no expiry, demo catalog only.
- Limits: type names ≤ 40; `DiscountPercent` 0–90 (the default type is fixed at 0 and cannot be deactivated);
  coupon code 3–20 of `A-Z 0-9 -`, stored upper case, unique; Percent value int 1–90; Amount 0.50–50.00 €;
  `MaxUses` 1–100 000; expiry date inclusive, cinema time zone.
- Coupon rejection codes, exactly: `unknown`, `expired`, `exhausted`, `already_used`, `inactive`.
- Active coupon use = an order with that coupon in `Pending`, `Paid` or `Refunding`. One use per account; orders of
  the same hold are excluded from that count. Late payments are honoured past the limits (logged).
- The coupon advisory lock is taken after the hold-owner lock and never while an order row is locked.
- API responses only gain fields; nothing renamed or removed. Server sentences never reach the UI: new problems
  are translated on the web by title or reason code.
- Every new UI string exists in `web/src/i18n/en.ts` and `es.ts`; type names come from the API in the request
  language (`Accept-Language`, `RequestLanguage`).
- Palette, Archivo type, accessibility (keyboard, labels, focus) unchanged; mobile works at 375 px.
- No push to GitHub, no external accounts; merge only when Portu asks. English code/docs/commits, Conventional
  Commits, no attribution trailers, new files mode 100644. Edits under WSL go through the shell; Docker builds need
  `--network host`.

## Review Focus

1. A stale quote in another tab: checkout prices from the server and charges that figure — Task 6 test
   `Checkout_prices_from_current_tariffs_not_from_an_earlier_quote`.
2. A coupon deactivated or expired between quote and checkout: 409 with the reason, nothing created — Task 6 test
   `Checkout_refuses_a_coupon_deactivated_after_the_quote`.
3. The last use held by a pending order that expires: the next customer can use it — Task 6 test
   `An_expired_order_releases_its_coupon_use`.
4. A coupon bringing the order under 0.50 €: total is 0.50 € and the split sums exactly — Task 2 test
   `Coupon_is_capped_at_the_minimum_charge`.
5. Type selectors and coupon field at 375 px without horizontal scroll — Task 11 Playwright layout check.

## File Structure

API (`api/src/Seatline.Api/`):
- `Pricing/TicketType.cs`, `Pricing/Coupon.cs` — entities (+ `CouponKind`).
- `Pricing/PriceCalculator.cs` — the one pure pricing function and its records.
- `Pricing/CouponRules.cs` — evaluates a code for a customer and hold (rejection codes, active-use queries).
- `Pricing/PricingContracts.cs` — DTOs and requests; `Pricing/PricingOptions.cs` — `Pricing:SpectatorDay`.
- `Controllers/TicketTypesController.cs`, `Controllers/AdminTicketTypesController.cs`,
  `Controllers/AdminCouponsController.cs`; quote action in `Controllers/OrdersController.cs`.
- Changed: `Payments/{Order,OrderSeat,CheckoutService,OrderLifecycle,PaymentContracts,OrderQueries,PaymentEventHandler}.cs`,
  `Tickets/{Ticket,TicketContracts,TicketDocuments,TicketPdf}.cs`, `Emails/TicketEmailRenderer.cs`,
  `Door/{DoorContracts,DoorValidation}.cs`, `Sales/SalesQueries.cs`, `Controllers/ScreeningsController.cs`,
  `Catalog/CatalogContracts.cs`, `Reservations/AdvisoryLocks.cs`, `Data/{AppDbContext,DatabaseInitializer,DemoCatalogSeeder,DemoSalesSeeder}.cs`,
  `Program.cs`, a migration.

Web (`web/src/`): `lib/pricing.ts`, `lib/tariffs.ts`, `components/PriceBreakdown.tsx`,
`pages/admin/{TariffsPage,TariffForm,CouponsPage,CouponForm}.tsx`; changed `lib/purchase.ts`, `lib/tickets.ts`,
`lib/door.ts`, `pages/ScreeningPage.tsx`, `components/{HoldPanel,MobileBuyBar,TicketRow,VerdictOverlay}.tsx`,
`pages/{OrderPage,SimulatedPaymentPage,HomePage}.tsx`, `pages/admin/AdminLayout.tsx`, `App.tsx`, i18n.

E2E: `e2e/tests/{support.ts,purchase.spec.ts,layout.spec.ts}`. Docs: `README.md`.

---

### Task 1: Pricing data, migration and default tariffs

**Files:**
- Create: `Pricing/TicketType.cs`, `Pricing/Coupon.cs`, `Pricing/DefaultTicketTypes.cs`, migration `AddTicketTypesAndCoupons`
- Modify: `Payments/Order.cs`, `Payments/OrderSeat.cs`, `Tickets/Ticket.cs`, `Data/AppDbContext.cs`
- Test: `api/tests/Seatline.Api.Tests/SchemaTests.cs`

**Interfaces:**
- Produces: `TicketType { Guid Id; string Name; string NameEs; int DiscountPercent; bool RequiresProof; bool IsDefault; bool Active; int SortOrder; DateTimeOffset CreatedAt; string NameIn(bool spanish) }`;
  `enum CouponKind { Percent, Amount }`; `Coupon { Guid Id; string Code; CouponKind Kind; decimal Value; int MaxUses; DateOnly? ExpiresOn; bool Active; DateTimeOffset CreatedAt }`;
  `OrderSeat.TicketTypeId`, `OrderSeat.ListPrice`, `OrderSeat.PaidPrice`; `Order.CouponId`, `Order.Discount`;
  `Ticket.TicketTypeId`, `Ticket.PaidPrice`; `DefaultTicketTypes.GeneralId = 00000000-0000-0000-0000-00000000a001`,
  `DefaultTicketTypes.ReducedId = 00000000-0000-0000-0000-00000000a002`. `Ticket.IssueFor` copies type and paid
  price from the order seat. The spec's `ExpiresAt` is stored as `ExpiresOn` (a cinema date, inclusive): same
  rule, simpler to compare.

- [ ] **Step 1: Write the failing tests**
  - `Default_ticket_types_exist_after_migration`: exactly General (`IsDefault`, 0 %, no proof, `NameEs ==
    "General"`, `SortOrder` 0) and Reduced (25 %, proof, `Name == "Reduced"`, `NameEs == "Reducida"`, `SortOrder` 1),
    both active, with the fixed ids; exactly one `IsDefault`.
  - `Backfill_gives_existing_orders_the_general_type_and_their_price` (SchemaTests style, against a database
    migrated to the previous migration with one 3-seat order of 25.50 € and its tickets, then migrated up): every
    seat and ticket has the General id and 8.50 €; a 3-seat order of 10.00 € gets 3.33, 3.33, 3.34.
  - `Coupon_codes_are_unique` (inserting two `ESTRENO10` rows throws `DbUpdateException`).
- [ ] **Step 2: Run `dotnet test --filter Schema` — FAIL (types missing).**
- [ ] **Step 3: Implement entities, `AppDbContext` mapping (tables `TicketTypes`, `Coupons`; unique index on
  `Coupons.Code`; FKs `OrderSeats.TicketTypeId`, `Tickets.TicketTypeId` restrict; `Orders.CouponId` nullable FK
  restrict; index `Orders(CouponId, Status)`; money columns `numeric(10,2)` like `Order.Amount`) and the
  migration.** The migration inserts both default types with their fixed ids (so every database has them, demo
  catalog or not, including the E2E stack), adds the new columns nullable, backfills
  (`TicketTypeId = GeneralId`, `ListPrice = PaidPrice = round(Amount / count, 2)`, remainder on the last seat by
  `Row, Number`; tickets copy from their order seat), then makes them non-null.
- [ ] **Step 4: Run the filter again — PASS; run the whole API suite — PASS.**
- [ ] **Step 5: Commit** `feat: add ticket types and coupons to the schema with a price per seat`

### Task 2: Price calculator

**Files:**
- Create: `Pricing/PriceCalculator.cs`
- Test: `api/tests/Seatline.Api.Tests/PriceCalculatorTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record PricedSeatInput(Guid SeatId, string Row, int Number, Guid TicketTypeId, int DiscountPercent);
  public sealed record CouponTerms(CouponKind Kind, decimal Value);
  public sealed record PricedSeat(Guid SeatId, string Row, int Number, Guid TicketTypeId, decimal ListPrice, decimal PaidPrice);
  public sealed record PriceBreakdown(IReadOnlyList<PricedSeat> Seats, decimal Subtotal, decimal Discount, decimal Total);
  public static class PriceCalculator
  {
      public const decimal MinimumCharge = 0.50m;
      public static decimal TypePrice(decimal screeningPrice, int discountPercent);
      public static PriceBreakdown Quote(decimal screeningPrice, IReadOnlyList<PricedSeatInput> seats, CouponTerms? coupon);
  }
  ```
  Seats come back in input order; the remainder goes to the last seat by `(Row ordinal, Number)`.

- [ ] **Step 1: Write the failing tests** (`[Theory]` where natural):
  - `Reduced_price_rounds_half_away_from_zero`: `TypePrice(8.50m, 25) == 6.38m`; `TypePrice(6.00m, 25) == 4.50m`.
  - `Type_price_never_goes_below_the_minimum_charge`: `TypePrice(0.50m, 90) == 0.50m`.
  - `Percent_coupon_is_split_by_list_price`: G8 General + G9 Reduced at 8.50 €, Percent 10 → subtotal 14.88,
    discount 1.49, total 13.39, paid prices sum to 13.39 and the remainder sits on G9.
  - `Amount_coupon_larger_than_the_subtotal_is_capped`: one seat 8.50 €, Amount 50 → total 0.50, discount 8.00.
  - `Coupon_is_capped_at_the_minimum_charge`: two seats 0.50 €, Percent 90 → total 0.50, Σ paid = 0.50.
  - `No_coupon_means_paid_equals_list`.
- [ ] **Step 2: Run `dotnet test --filter PriceCalculator` — FAIL.**
- [ ] **Step 3: Implement with `Math.Round(x, 2, MidpointRounding.AwayFromZero)`.**
- [ ] **Step 4: Run the filter — PASS.**
- [ ] **Step 5: Commit** `feat: add the price calculator for ticket types and coupons`

### Task 3: Tariffs API (admin and public)

**Files:**
- Create: `Pricing/PricingContracts.cs`, `Controllers/AdminTicketTypesController.cs`, `Controllers/TicketTypesController.cs`
- Test: `api/tests/Seatline.Api.Tests/TicketTypeTests.cs`

**Interfaces:**
- Produces: `TicketTypeDto(Guid Id, string Name, int DiscountPercent, bool RequiresProof, bool IsDefault)` (name in
  request language) from `GET /api/ticket-types` (anonymous, active only, by `SortOrder` then name);
  `AdminTicketTypeDto(Guid Id, string Name, string NameEs, int DiscountPercent, bool RequiresProof, bool IsDefault, bool Active, int SortOrder)`;
  `TicketTypeRequest(string Name, string NameEs, int DiscountPercent, bool RequiresProof, int SortOrder)`;
  admin routes `GET/POST /api/admin/ticket-types`, `PUT /api/admin/ticket-types/{id}`,
  `POST /api/admin/ticket-types/{id}/deactivate`, `POST .../activate` (policy `AuthPolicies.Admin`).
  Problem titles: `"Ticket type not found."` (404), `"Default ticket type is fixed."` (409, deactivating the
  default or giving it a discount ≠ 0).

- [ ] **Step 1: Write the failing tests:** admin creates, edits and deactivates a type; deactivated types vanish
  from `GET /api/ticket-types` and reappear when activated; Spanish names with `Accept-Language: es`;
  `Default_type_cannot_be_deactivated_or_discounted` (409 ×2); invalid requests (name 41 chars, discount 91,
  negative sort) → 400; non-admins get 403/401.
- [ ] **Step 2: Run `dotnet test --filter TicketType` — FAIL.**
- [ ] **Step 3: Implement** (data annotations for limits; trim names).
- [ ] **Step 4: Run — PASS.**
- [ ] **Step 5: Commit** `feat: add the tariffs API for ticket types`

### Task 4: Coupons API and coupon rules

**Files:**
- Create: `Pricing/CouponRules.cs`, `Controllers/AdminCouponsController.cs`; extend `Pricing/PricingContracts.cs`
- Test: `api/tests/Seatline.Api.Tests/CouponAdminTests.cs`, `CouponRulesTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public static class CouponRejections { Unknown = "unknown"; Expired = "expired"; Exhausted = "exhausted"; AlreadyUsed = "already_used"; Inactive = "inactive"; }
  public sealed record CouponCheck(Coupon? Coupon, string? Rejection);   // exactly one is set
  public sealed class CouponRules(AppDbContext db, TimeProvider clock, IOptions<ScreeningOptions> options)  // scoped
  {
      public static string Normalize(string code);                       // trim + upper invariant
      public IQueryable<Order> ActiveUses(Guid couponId);                // Pending, Paid, Refunding
      public Task<CouponCheck> CheckAsync(string code, Guid userId, Guid holdId, CancellationToken ct);
  }
  ```
  Order of checks: unknown → inactive → expired (`ExpiresOn` < today in cinema time) → already_used (an active use
  by this user on another hold) → exhausted (active uses ≥ `MaxUses`).
  `AdminCouponDto(Guid Id, string Code, string Kind, decimal Value, int MaxUses, int Uses, DateOnly? ExpiresOn, bool Active)`;
  `CouponRequest(string Code, string Kind, decimal Value, int MaxUses, DateOnly? ExpiresOn)`; routes
  `GET/POST /api/admin/coupons`, `PUT /api/admin/coupons/{id}`, `POST .../deactivate`, `POST .../activate`.
  Problem titles: `"Coupon not found."` (404), `"Coupon code already exists."` (409), `"Coupon terms are locked."`
  (409, changing code, kind or value once `Uses > 0`).

- [ ] **Step 1: Write the failing tests:** create (code stored upper case, `estreno10` → `ESTRENO10`), duplicate
  → 409, invalid code/value/max per Global Constraints → 400, Percent 12.5 → 400; `Uses` counts Pending + Paid +
  Refunding but not Expired/Refunded; locked terms after a use (409) while `MaxUses` and `ExpiresOn` still update;
  `CheckAsync` returns each rejection code in the order above, including `Expiry_date_is_inclusive` (expires today
  at 23:59 Madrid still valid; tomorrow at 00:00 `expired`) and `Same_hold_does_not_count_as_already_used`.
- [ ] **Step 2: Run `dotnet test --filter Coupon` — FAIL.**
- [ ] **Step 3: Implement; register `CouponRules` scoped in `Program.cs`.**
- [ ] **Step 4: Run — PASS.**
- [ ] **Step 5: Commit** `feat: add the coupons API and coupon rules`

### Task 5: Quote endpoint

**Files:**
- Modify: `Controllers/OrdersController.cs`, `Payments/CheckoutService.cs` (shared pricing step), `Pricing/PricingContracts.cs`
- Test: `api/tests/Seatline.Api.Tests/QuoteTests.cs`

**Interfaces:**
- Produces: `SeatTypeChoice(Guid SeatId, Guid TicketTypeId)`; `PricingRequest(IReadOnlyList<SeatTypeChoice>? Seats, string? CouponCode)`;
  `QuoteLineDto(Guid SeatId, string Row, int Number, Guid TicketTypeId, string TicketTypeName, decimal ListPrice, decimal PaidPrice)`;
  `QuoteDto(IReadOnlyList<QuoteLineDto> Lines, decimal Subtotal, decimal Discount, decimal Total, string? CouponCode, string? CouponRejection)`;
  `POST /api/holds/{holdId}/quote` (authorized, `[EnableRateLimiting(HoldOptions.RateLimitPolicy)]`).
  In `CheckoutService`: `Task<PricingResult> PriceAsync(Guid holdId, Guid userId, PricingRequest request, CancellationToken ct)`
  where `PricingResult` is `Priced(PriceBreakdown Breakdown, Coupon? Coupon, string? CouponRejection, IReadOnlyDictionary<Guid,TicketType> Types)`,
  `NotFound`, `Closed(string Detail)`, `SeatNotInHold`, `TypeUnavailable`. A missing seat in the request gets the
  default type. The quote reports a coupon rejection in the body (200) and prices without the coupon.
  Problem titles used by the web: `"Seat not in hold."` (400), `"Ticket type not available."` (409).

- [ ] **Step 1: Write the failing tests:** two held seats, one Reduced, quote at 8.50 € → lines 8.50 and 6.38;
  `ESTRENO`-style coupon applied → discount and total as Task 2; unknown coupon → `CouponRejection == "unknown"`
  and no discount; seat not in hold → 400; inactive type → 409; someone else's hold → 404; the quote creates no
  order and reserves no use (`ActiveUses` unchanged).
- [ ] **Step 2: Run `dotnet test --filter Quote` — FAIL.**
- [ ] **Step 3: Implement `PriceAsync` (reads held seats, screening, types, `CouponRules.CheckAsync`, then
  `PriceCalculator.Quote`) and the endpoint.**
- [ ] **Step 4: Run — PASS.**
- [ ] **Step 5: Commit** `feat: add the price quote for a hold`

### Task 6: Checkout with types and coupons

**Files:**
- Modify: `Payments/CheckoutService.cs`, `Payments/PaymentContracts.cs` (`CheckoutRequest`),
  `Payments/OrderLifecycle.cs`, `Payments/PaymentEventHandler.cs`, `Reservations/AdvisoryLocks.cs`,
  `Controllers/OrdersController.cs`
- Test: `api/tests/Seatline.Api.Tests/CheckoutPricingTests.cs`, `CouponConcurrencyTests.cs`

**Interfaces:**
- Consumes: Task 5 `PriceAsync`, Task 4 `CouponRules`, Task 2 `PriceBreakdown`.
- Produces: `CheckoutRequest(string? Language, IReadOnlyList<SeatTypeChoice>? Seats = null, string? CouponCode = null)`;
  `CheckoutService.StartAsync(Guid holdId, Guid userId, CheckoutRequest request, CancellationToken ct)`;
  new results `CheckoutResult.CouponRejected(string Reason)`, `SeatNotInHold`, `TypeUnavailable` mapped to
  409 `"Coupon not accepted."` with extension `reason`, 400 `"Seat not in hold."`, 409 `"Ticket type not available."`;
  `AdvisoryLocks.Coupon(Guid couponId)`; `OrderLifecycle.ExpirePendingOrderAsync(Guid orderId, CancellationToken ct)`.
- Flow: price first (Task 5). If a Pending order of the hold has the same seat types, coupon and amount, reuse it
  (current behaviour, language update kept). Otherwise expire that order via `ExpirePendingOrderAsync` **before**
  the locked transaction, then in the transaction take the hold-owner lock, then (with a coupon) the coupon lock,
  re-run `CouponRules.CheckAsync` under it, and insert the order with `CouponId`, `Discount`, `Amount = Total` and
  per-seat `TicketTypeId`, `ListPrice`, `PaidPrice`. Late Paid decisions on expired orders keep their coupon and
  log `"Coupon {Code} used past its limits by late payment of order {OrderId}"` when uses exceed `MaxUses` or the
  customer has another active use.

- [ ] **Step 1: Write the failing tests:**
  - `Checkout_charges_the_server_price_per_type`: one General + one Reduced at 8.50 € → order amount 14.88, seats
    store list/paid prices, tickets after paying carry type and paid price.
  - `Checkout_without_seats_uses_the_default_type` (old body `{ language }` still works, 2 × 8.50).
  - `Checkout_prices_from_current_tariffs_not_from_an_earlier_quote`: quote, then the admin changes Reduced to 50 %,
    checkout → amount uses 50 %.
  - `Checkout_refuses_a_coupon_deactivated_after_the_quote`: 409 `reason == "inactive"`, no order.
  - `Changing_a_type_replaces_the_pending_order`: checkout, change a seat to Reduced, checkout again → new order id,
    old order `Expired`, payment page of the old one expired; same selection twice → same order id and URL.
  - `An_expired_order_releases_its_coupon_use`: coupon with 1 use; customer A checks out (use held), A's hold
    expires and the sweeper runs → customer B's checkout gets the coupon.
  - `A_refunded_order_releases_its_coupon_use`.
  - `One_use_per_customer_across_holds`: same customer, second screening → `already_used`.
  - `Late_payment_with_a_coupon_is_honoured_past_its_limit` (uses the existing late-payment test helpers).
- [ ] **Step 2: Write `CouponConcurrencyTests.Twenty_customers_share_five_uses`:** 20 distinct customers each hold
  a different seat and check out in parallel with a coupon of `MaxUses = 5` → exactly 5 orders have the coupon,
  15 results are `CouponRejected("exhausted")`, `ActiveUses == 5`. Use the existing concurrency test patterns
  (`ConcurrencyTests.cs`).
- [ ] **Step 3: Run `dotnet test --filter "CheckoutPricing|CouponConcurrency"` — FAIL.**
- [ ] **Step 4: Implement.** Update existing callers and tests of `StartAsync` to pass a `CheckoutRequest`.
- [ ] **Step 5: Run the filter, then the whole API suite — PASS.**
- [ ] **Step 6: Commit** `feat: price checkout by ticket type and reserve coupon uses`

### Task 7: Types and prices in every read, spectator day, sales revenue

**Files:**
- Modify: `Payments/{PaymentContracts,OrderQueries}.cs`, `Tickets/{TicketContracts,TicketDocuments,TicketPdf}.cs`,
  `Controllers/TicketsController.cs`, `Emails/TicketEmailRenderer.cs`, `Door/{DoorContracts,DoorValidation}.cs`,
  `Sales/SalesQueries.cs`, `Catalog/CatalogContracts.cs`, `Controllers/ScreeningsController.cs`;
  create `Pricing/PricingOptions.cs`
- Test: extend `TicketEndpointTests.cs`, `TicketEmailTests.cs`, `TicketPdfTests.cs`, `DoorValidationTests.cs`,
  `SalesTests.cs`, `ScreeningTests.cs`

**Interfaces:**
- Produces (fields appended at the end of each record):
  `OrderDto(... , decimal Discount = 0, string? CouponCode = null, IReadOnlyList<OrderLineDto>? Lines = null)` with
  `OrderLineDto(Guid SeatId, string Row, int Number, string TicketTypeName, decimal Price)`;
  `TicketDto(..., string TicketTypeName = "", decimal Price = 0)`;
  `TicketVerdictDto(..., VerdictTicketTypeDto? TicketType = null)` with `VerdictTicketTypeDto(string Name, bool RequiresProof)` (Valid only);
  `TicketLine(..., string TicketTypeName, decimal Price)`; `TicketDocument(..., decimal Discount, string? CouponCode)`;
  `ScreeningDto(..., bool IsSpectatorDay = false)` and `ScreeningDetailDto(..., bool IsSpectatorDay = false)`;
  `PricingOptions { const SectionName = "Pricing"; DayOfWeek SpectatorDay = DayOfWeek.Wednesday }`.
  Names in the request language (API reads) or the order language (email, PDF).

- [ ] **Step 1: Write the failing tests:** My tickets and the order show type name (`"Reducida"` with
  `Accept-Language: es`) and paid price; email HTML and text contain the type and, with a coupon, a discount line
  with the code; the PDF text contains the type; a Valid door verdict for a Reduced ticket has
  `TicketType.RequiresProof == true`, General `false`; `Revenue_is_the_sum_of_paid_prices` (one General, one
  Reduced and a coupon on one screening → revenue = Σ PaidPrice); a Wednesday screening (Madrid) has
  `IsSpectatorDay == true`, a Thursday one `false`.
- [ ] **Step 2: Run the touched test classes — FAIL.**
- [ ] **Step 3: Implement.** Email/PDF copy in both languages: "Type"/"Tipo", "Discount (CODE)"/"Descuento (CODE)".
- [ ] **Step 4: Run — PASS; whole API suite — PASS.**
- [ ] **Step 5: Commit** `feat: show ticket types and paid prices in tickets, door, documents and sales`

### Task 8: Demo data

**Files:**
- Modify: `Data/DemoCatalogSeeder.cs`, `Data/DemoSalesSeeder.cs`
- Test: extend `DemoCatalogSeederTests.cs`, `DemoSalesSeederTests.cs`

**Interfaces:**
- Produces: `DemoCatalogSeeder.DemoCouponCode = "ESTRENO10"`.

- [ ] **Step 1: Write the failing tests:** the catalog seeder creates `ESTRENO10` (Percent 10, 500, no expiry)
  only when there are no coupons; seeded sales contain Reduced tickets (between 10 % and 30 % of seeded tickets)
  and some orders with `ESTRENO10`, the same on a second run (deterministic); every seeded order still satisfies
  `Amount == Σ PaidPrice`; seeded orders still start with `sim_seed_`.
- [ ] **Step 2: Run — FAIL. Step 3: implement using `PriceCalculator`. Step 4: run — PASS.**
- [ ] **Step 5: Commit** `feat: seed reduced tickets and a demo coupon`

### Task 9: Web purchase panel with types, coupon and quote

**Files:**
- Create: `web/src/lib/pricing.ts`, `web/src/lib/pricing.test.ts`, `web/src/components/PriceBreakdown.tsx`,
  `web/src/components/PriceBreakdown.test.tsx`
- Modify: `lib/purchase.ts`, `pages/ScreeningPage.tsx`, `components/HoldPanel.tsx`, `components/MobileBuyBar.tsx`,
  `pages/HomePage.tsx` (spectator label), `lib/errors.ts`, i18n

**Interfaces:**
- Produces (`lib/pricing.ts`): `TicketTypeOption { id; name; discountPercent; requiresProof; isDefault }`,
  `SeatTypeChoice { seatId; ticketTypeId }`, `QuoteLine`, `Quote` (mirrors `QuoteDto`),
  `CouponRejection = 'unknown' | 'expired' | 'exhausted' | 'already_used' | 'inactive'`,
  `pricingApi.ticketTypes()`, `pricingApi.quote(holdId, { seats, couponCode })`, `couponRejectionMessage(reason)`;
  `purchaseApi.checkout(holdId, language, { seats, couponCode })`; `PublicScreening.isSpectatorDay`,
  `ScreeningDetail.isSpectatorDay`.
  `PriceBreakdown` props: `{ seats: SeatRef[]; types: TicketTypeOption[]; choices: Record<string,string>; onChoose(seatId, typeId); quote: Quote | undefined; couponCode: string | null; onApplyCoupon(code); onRemoveCoupon() }`.
- Checkout errors: 409 `"Coupon not accepted."` shows `couponRejectionMessage(body.reason)`;
  `"Ticket type not available."` and `"Seat not in hold."` map to translated messages in `KNOWN_TITLES`.

- [ ] **Step 1: Write the failing tests:** `PriceBreakdown` renders one labelled select per seat (label
  "Ticket type for Row G, seat 8"), General selected by default, proof hint for Reduced, totals from the quote
  formatted in the locale; applying a coupon calls `onApplyCoupon` with the trimmed upper-case code; a rejected
  coupon shows the translated reason for each of the five codes (`couponRejectionMessage` table test); remove
  button clears it.
- [ ] **Step 2: Run `npx vitest run src/components/PriceBreakdown.test.tsx src/lib/pricing.test.ts` — FAIL.**
- [ ] **Step 3: Implement.** `ScreeningPage` keeps choices and coupon in state, queries the quote (key
  `['quote', holdId, choices, couponCode]`) once a hold exists, shows the quote total in the pay button and sends
  the selection with checkout. Before a hold exists the total stays seats × price. `MobileBuyBar` shows the same
  `PriceBreakdown` in its expanded sheet. Billboard and screening page show "Spectator day"/"Día del espectador"
  next to the price when `isSpectatorDay`.
- [ ] **Step 4: Run all web tests, `npx tsc -b`, `npm run lint` — PASS.**
- [ ] **Step 5: Commit** `feat: choose ticket types and apply coupons before paying`

### Task 10: Web tickets, order, payment page and door

**Files:**
- Modify: `lib/tickets.ts`, `components/TicketRow.tsx`, `pages/OrderPage.tsx`, `pages/SimulatedPaymentPage.tsx`,
  `lib/door.ts`, `components/VerdictOverlay.tsx`, i18n; tests next to each

- [ ] **Step 1: Write the failing tests:** a ticket row shows type and price; the order and simulated payment
  pages list each line and the discount with its code; a Valid verdict with `requiresProof` shows
  "Reduced: ask for proof" / "Reducida: pide la acreditación" (type name from the API), and nothing for General.
- [ ] **Step 2: Run — FAIL. Step 3: implement. Step 4: run web tests, tsc, lint — PASS.**
- [ ] **Step 5: Commit** `feat: show ticket types on tickets, orders and the door`

### Task 11: Box office Tariffs and Coupons tabs

**Files:**
- Create: `web/src/lib/tariffs.ts` (+ test), `pages/admin/{TariffsPage,TariffForm,CouponsPage,CouponForm}.tsx`
  (+ tests for the forms)
- Modify: `pages/admin/AdminLayout.tsx`, `App.tsx` (lazy routes `/admin/tariffs`, `/admin/coupons`), i18n,
  `e2e/tests/layout.spec.ts`

**Interfaces:**
- Produces: `tariffsApi` and `couponsApi` (list, create, update, activate, deactivate), zod
  `ticketTypeSchema`, `couponSchema` mirroring the Global Constraints limits.

- [ ] **Step 1: Write the failing tests:** schema tests at each limit (name 40 ok / 41 fails, discount 0–90, code
  `ESTRENO10` ok / `ab` fails / `bad code` fails, Percent 1–90 integer, Amount 0.50–50, max uses 1–100 000);
  the default type's discount and deactivate controls are disabled; a coupon row shows `used / max` and the
  locked fields are read-only when `uses > 0`; 409 titles show translated messages.
- [ ] **Step 2: Run — FAIL. Step 3: implement** (tables stack below md like the existing admin tabs; expiry as a
  date input). Add both tabs to the layout spec's admin tab loop at 375 px.
- [ ] **Step 4: Run web tests, tsc, lint — PASS.**
- [ ] **Step 5: Commit** `feat: add the tariffs and coupons tabs to the box office`

### Task 12: End-to-end purchase and README

**Files:**
- Modify: `e2e/tests/support.ts` (`createCoupon(request, adminToken, code)`), `e2e/tests/purchase.spec.ts`,
  `README.md`

- [ ] **Step 1: Update the purchase test:** create a coupon `E2E` + timestamp suffix (Percent 10, 5 uses) through
  the admin API; after holding two seats, set the second seat to Reduced, apply the coupon, expect the pay button
  to show the quote total (screening price + reduced price − 10 %, computed in the test with the same rounding),
  pay, then expect My tickets to list "General" and "Reduced". The door part is unchanged.
- [ ] **Step 2: Run the E2E stack as the README describes (`docker-compose.e2e.yml`, images built with
  `--network host`) — PASS 2/2.**
- [ ] **Step 3: README:** feature tour paragraph on ticket types and coupons (the coupon race guarantee in one
  sentence), the "How a purchase works" section gains the pricing step and the coupon lock, roadmap marks
  **7. Ticket types and coupons** done with the date, and the "Next" list drops those two items.
- [ ] **Step 4: Commit** `test: buy reduced tickets with a coupon end to end` and `docs: describe ticket types and coupons`
