# Block 3 — Purchase Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A customer can buy seats end to end — billboard, live seat map, hold with countdown, payment (Stripe Checkout test mode or Seatline's simulated payment), confirmation — with an idempotent webhook and honest handling of late payments.

**Architecture:** New `Orders`/`OrderSeats` tables. A `PaymentEventHandler` is the only place orders change state; the Stripe webhook and the simulated endpoints both feed it. An `IPaymentGateway` has a Stripe and a simulated implementation, chosen by configuration. `SeatReservationService` reports every seat change to an `ISeatChangeNotifier`, implemented with a SignalR hub that the web map listens to.

**Tech Stack:** .NET 10, EF Core 10 + Npgsql, Stripe.net, ASP.NET Core SignalR, xUnit v3 + Testcontainers; React 19 + TS + Tailwind 4 + TanStack Query, `@microsoft/signalr`, Vitest.

**Spec:** `docs/superpowers/specs/2026-11-29-block-3-purchase-design.md`

**How to run commands:** the repo lives in WSL (`~/proyectos/seatline`); run everything inside Ubuntu-24.04. API: `cd api && dotnet test` (Docker running). EF: `cd api && dotnet tool restore && dotnet ef migrations add <Name> --project src/Seatline.Api --output-dir Data/Migrations`. Web: `export NVM_DIR="$HOME/.nvm"; . "$NVM_DIR/nvm.sh"; cd web && npm run lint && npm run format:check && npm test && npm run build`. Local stack: `docker compose up -d --build`.

## Global Constraints

- Code, identifiers, commits and docs in English; Conventional Commits. UI copy in English **and** Spanish: every new string goes in `web/src/i18n/en.ts` and `es.ts` (`es` is typed against `en`).
- Branch `feat/block-3-purchase`. Never push; merge to `main` only when Portu asks.
- `TreatWarningsAsErrors` is on. Packages stay on the 10.x line for Microsoft packages.
- Holds unchanged: 1–8 seats, 10 min, sweeper every 60 s.
- Stripe Checkout session: mode `payment`, currency `eur`, `expires_at` = order creation + 31 min (Stripe's minimum is 30), `client_reference_id` and metadata `orderId` = order id, idempotency key `checkout-{orderId}`; `success_url` = `{Web:BaseUrl}/orders/{orderId}`, `cancel_url` = `{Web:BaseUrl}/screenings/{screeningId}`.
- Refund idempotency key `refund-{orderId}`. Refund reason codes (API → web translates): `seats_taken`, `screening_cancelled`, `screening_started`, `duplicate_payment`.
- `Stripe:SecretKey` empty → simulated gateway; set but not starting with `sk_test_` → the API refuses to start. `Stripe:WebhookSecret` required when the secret key is set.
- Simulated payment URL `{Web:BaseUrl}/pay/simulated/{orderId}`; simulated endpoints exist only when the simulated gateway is active.
- Amount = seat count × screening price, computed on the server, `numeric(8,2)`.
- Order state changes only inside `PaymentEventHandler` / `OrderLifecycle`, under `SELECT … FOR UPDATE` on the order row; no network call while that lock is held.
- Every path that changes reservation rows uses the block-2 lock order: user/screening advisory lock → seat advisory locks ascending → screening row → rows.
- Seat changes are broadcast only after the transaction commits.
- Errors are RFC 7807 problem details; enums stored and serialized as strings.

## Review Focus

1. A hold request that loses a race (409 with `takenSeatIds`) must drop exactly those seats from the selection and tell the user, not leave them selected. → Vitest in Task 8 (`applyTakenSeats`).
2. Checking out a live hold of a screening that has started or was cancelled since the hold must answer 409, not open a payment page. → test in Task 3.
3. Returning from Stripe's cancel link after the hold ran out must show "your hold ran out" (`my-hold` → 204), not a stale countdown. → API test in Task 3, page behaviour in Task 9.
4. A webhook `checkout.session.completed` for an unknown order id must answer 200 and change nothing. → test in Task 6.
5. A second tab that replaces my hold must make the first tab drop its countdown on the next seat update (`holdStillMine` false). → Vitest in Task 8.

---

### Task 1: Reservation hardening and seat-change notifications

**Files:**
- Modify: `api/src/Seatline.Api/Reservations/SeatReservationService.cs`, `ExpiredHoldsSweeper.cs`, `ReservationContracts.cs`
- Create: `api/src/Seatline.Api/Reservations/ConfirmOutcome.cs`, `SeatChanges.cs`
- Modify: `api/src/Seatline.Api/Program.cs`, `appsettings.json` (logging)
- Test: `api/tests/Seatline.Api.Tests/HoldTests.cs`, `SweeperTests.cs`, `ConcurrencyTests.cs` (adapt to new return types)

**Interfaces:**
- Produces:
  - `enum ConfirmOutcome { Sold, AlreadySold, Gone, Closed }`; `Task<ConfirmOutcome> SeatReservationService.ConfirmHoldAsync(Guid holdId, CancellationToken ct)` — `AlreadySold` when every row of the hold is already `Sold`.
  - `sealed record SeatStateChange(Guid Id, string State)` (`State` ∈ `SeatStates`).
  - `interface ISeatChangeNotifier { Task NotifyAsync(Guid screeningId, IReadOnlyList<SeatStateChange> changes, CancellationToken ct); }` and `NullSeatChangeNotifier` (registered as singleton for now; Task 7 replaces it).
  - `SeatReservationService` takes `ISeatChangeNotifier` and calls it after commit from `HoldAsync` (new seats `held`, freed seats `available`), `ReleaseAsync` (`available`), `ConfirmHoldAsync` (`sold`).
  - `Task<IReadOnlyList<(Guid ScreeningId, Guid SeatId)>> ExpiredHoldsSweeper.SweepOnceAsync(CancellationToken ct)` — the rows it deleted (use `DELETE … RETURNING` via `FromSql`, or select-then-delete in one transaction); the loop notifies per screening.
  - `ReleaseAsync` takes the owner and seat advisory locks (block-2 order) before deleting; `ConfirmHoldAsync` takes the seat locks of the hold's seats before updating.

- [ ] **Step 1: Write the failing tests**

```csharp
// HoldTests
[Fact] Confirming_the_same_hold_twice_returns_AlreadySold()      // 1st == Sold, 2nd == AlreadySold, seats still sold once
[Fact] Confirming_an_expired_hold_returns_Gone()                // advance FakeTimeProvider past ExpiresAt
[Fact] Confirming_a_hold_of_a_cancelled_screening_returns_Closed()
[Fact] A_taken_seat_409_does_not_log_an_EF_error()              // capture logs (ILoggerProvider in factory) for category
                                                                 // "Microsoft.EntityFrameworkCore.Update": no Error entries
[Fact] Hold_release_and_confirm_notify_the_changed_seats()      // test ISeatChangeNotifier recording calls:
                                                                 // hold → [(A1,held)], release → [(A1,available)], confirm → sold
// SweeperTests
[Fact] Sweep_returns_the_freed_seats_per_screening()            // two screenings, one expired hold each → 2 entries
```

- [ ] **Step 2: Run** `cd api && dotnet test --filter "HoldTests|SweeperTests"` — Expected: the new tests FAIL (compile errors on `ConfirmOutcome`, `ISeatChangeNotifier`).
- [ ] **Step 3: Implement** the interfaces above. Silence the EF error for expected unique violations by setting `"Microsoft.EntityFrameworkCore.Update": "None"` in `appsettings.json` logging (the service already maps the exception). Register a recording notifier in tests through `WithWebHostBuilder(b => b.ConfigureTestServices(...))`.
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: all tests PASS (97 existing + new).
- [ ] **Step 5: Commit** `fix(api): confirm outcomes, locked release/confirm and seat-change notifications`

### Task 2: Orders schema, payment options and gateway abstraction

**Files:**
- Create: `api/src/Seatline.Api/Payments/Order.cs`, `OrderSeat.cs`, `PaymentOptions.cs`, `IPaymentGateway.cs`, `SimulatedPaymentGateway.cs`, `PaymentServiceCollectionExtensions.cs`
- Create: migration `api/src/Seatline.Api/Data/Migrations/*_Orders.cs`
- Modify: `AppDbContext.cs`, `Program.cs`, `appsettings.json` (`Stripe`, `Web` sections)
- Test: `api/tests/Seatline.Api.Tests/PaymentSetupTests.cs`

**Interfaces:**
- Produces:
  - `enum OrderStatus { Pending, Paid, Expired, Refunding, Refunded }`
  - `Order { Guid Id; Guid UserId; Guid ScreeningId; Guid HoldId; decimal Amount; OrderStatus Status; string Provider; string? ProviderSessionId; string? ProviderPaymentId; string? RefundReason; DateTimeOffset CreatedAt; DateTimeOffset? PaidAt; DateTimeOffset? ClosedAt; List<OrderSeat> Seats }` — table `Orders`, `Amount numeric(8,2)`, unique index on `ProviderSessionId` (filtered non-null), index on `HoldId`, FKs to user (cascade) and screening (restrict).
  - `OrderSeat { Guid OrderId; Guid SeatId; string Row; int Number }` — table `OrderSeats`, key (`OrderId`, `SeatId`).
  - `static class RefundReasons { SeatsTaken = "seats_taken"; ScreeningCancelled = "screening_cancelled"; ScreeningStarted = "screening_started"; DuplicatePayment = "duplicate_payment" }`
  - `static class PaymentProviders { Stripe = "stripe"; Simulated = "simulated" }`
  - `StripeOptions { string SecretKey = ""; string WebhookSecret = "" }` (section `Stripe`), `WebOptions { string BaseUrl }` (section `Web`, default `http://localhost:4173`); validation: secret key empty or starts with `sk_test_`; webhook secret required when secret key set.
  - `sealed record PaymentPage(string SessionId, string Url)`; `enum ExpireOutcome { Expired, AlreadyCompleted }`
  - `interface IPaymentGateway { string Provider { get; } Task<PaymentPage> CreatePaymentPageAsync(Order order, string description, CancellationToken ct); Task<ExpireOutcome> ExpireAsync(string sessionId, CancellationToken ct); Task RefundAsync(string paymentId, string idempotencyKey, CancellationToken ct); }`
  - `SimulatedPaymentGateway`: session id `sim_{orderId:N}`, URL `{Web:BaseUrl}/pay/simulated/{orderId}`, expire → `Expired`, refund → logs only.
  - `services.AddPayments(IConfiguration)` registers the simulated gateway when `Stripe:SecretKey` is empty (Task 6 adds Stripe), and `bool PaymentServiceCollectionExtensions.IsSimulated(IConfiguration)`. Startup logs `Payments: simulated gateway` / `Payments: Stripe (test mode)`.
  - Factory test helper: `SeatlineApiFactory.WithPayments(Action<IServiceCollection>)` returning a derived factory, for swapping the gateway in later tasks.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] Orders_tables_exist_with_unique_provider_session()   // two orders with the same ProviderSessionId → unique violation
[Fact] Without_stripe_keys_the_simulated_gateway_is_used()  // resolve IPaymentGateway → Provider == "simulated"
[Fact] A_live_stripe_key_stops_the_api_from_starting()      // WithWebHostBuilder Stripe:SecretKey="sk_live_x" → CreateClient throws (options validation)
[Fact] A_stripe_key_without_webhook_secret_stops_the_api()  // "sk_test_x", WebhookSecret "" → throws
```

- [ ] **Step 2: Run** `dotnet test --filter PaymentSetupTests` — Expected: FAIL (types missing).
- [ ] **Step 3: Implement**, then generate the migration `Orders` and check it creates both tables and the filtered unique index.
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): orders schema and payment gateway abstraction`

### Task 3: Checkout, order and my-hold endpoints

**Files:**
- Create: `api/src/Seatline.Api/Payments/CheckoutService.cs`, `PaymentContracts.cs`, `api/src/Seatline.Api/Controllers/OrdersController.cs`
- Modify: `api/src/Seatline.Api/Controllers/HoldsController.cs` (`my-hold`), `Program.cs`
- Test: `api/tests/Seatline.Api.Tests/CheckoutTests.cs`, test helper `Infrastructure/RecordingPaymentGateway.cs`

**Interfaces:**
- Consumes: `IPaymentGateway`, `Order`, `SeatReservationService` (Task 1).
- Produces:
  - `abstract record CheckoutResult { Started(Guid OrderId, string PaymentUrl); NotFound; Closed(string Detail) }`; `Task<CheckoutResult> CheckoutService.StartAsync(Guid holdId, Guid userId, CancellationToken ct)` — reuses the hold's `Pending` order; description `"{Movie title} — {local date time}, {N} seat(s)"` in `Screenings:TimeZone`.
  - `POST /api/holds/{holdId}/checkout` → 200 `CheckoutDto(Guid OrderId, string PaymentUrl)`; 404 not mine / expired / missing; 409 screening cancelled or started.
  - `GET /api/orders/{id}` → `OrderDto(Guid Id, string Status, decimal Amount, string Currency, OrderScreeningDto Screening, IReadOnlyList<SeatRefDto> Seats, string? RefundReason)`, `OrderScreeningDto(Guid Id, string MovieTitle, DateTimeOffset StartsAt, DateTimeOffset EndsAt)`; 404 when not the caller's.
  - `GET /api/screenings/{id}/my-hold` → 200 `MyHoldDto(Guid HoldId, IReadOnlyList<SeatRefDto> Seats, DateTimeOffset ExpiresAt, Guid? PendingOrderId, string? PendingPaymentUrl)` or 204.
  - Test helper `RecordingPaymentGateway : IPaymentGateway` (provider `simulated`, URL like the simulated one) recording `Created`, `Expired`, `Refunds` (with idempotency keys), and `FailNextRefund` flag.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] Checkout_computes_the_amount_on_the_server()          // 3 seats × 8.50 → order Amount 25.50, OrderSeats = the 3 seats
[Fact] Checkout_twice_returns_the_same_order()               // same OrderId, gateway.Created.Count == 1
[Fact] Checkout_of_someone_elses_hold_is_404()
[Fact] Checkout_of_an_expired_hold_is_404()
[Fact] Checkout_after_the_screening_was_cancelled_is_409()   // Review Focus 2 (also: started → 409, via FakeTimeProvider)
[Fact] Order_is_visible_only_to_its_owner()                  // other user → 404
[Fact] My_hold_returns_the_live_hold_and_pending_order()
[Fact] My_hold_is_204_after_the_hold_expired()               // Review Focus 3
```

- [ ] **Step 2: Run** `dotnet test --filter CheckoutTests` — Expected: FAIL.
- [ ] **Step 3: Implement.** Create the order and its seats, then call the gateway outside the transaction, then store `ProviderSessionId`; if the gateway throws, delete the order and return 502 problem details.
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): checkout, order and my-hold endpoints`

### Task 4: Payment event handler, direct sale, refunds and simulated pay

**Files:**
- Create: `api/src/Seatline.Api/Payments/PaymentEventHandler.cs`, `api/src/Seatline.Api/Controllers/SimulatedPaymentsController.cs`
- Modify: `SeatReservationService.cs` (direct sale), `Program.cs`
- Test: `api/tests/Seatline.Api.Tests/PaymentEventTests.cs`, `PaymentConcurrencyTests.cs`

**Interfaces:**
- Consumes: `ConfirmHoldAsync`/`ConfirmOutcome`, `ISeatChangeNotifier` (Task 1), `IPaymentGateway`, `Order`, `RefundReasons` (Task 2).
- Produces:
  - `enum DirectSaleOutcome { Sold, SeatsTaken, ScreeningCancelled, ScreeningStarted }`; `Task<DirectSaleOutcome> SeatReservationService.SellDirectAsync(Guid screeningId, Guid userId, Guid holdId, IReadOnlyList<Guid> seatIds, CancellationToken ct)` — all or nothing; may take seats that are free, expired, or in a live `Held` row of the **same user** (those rows are deleted and replaced); inserted rows are `Sold` with the order's `holdId`; notifies `sold` (and `available` for any of the user's other held seats it removed from a converted hold).
  - `Task<OrderStatus> PaymentEventHandler.HandlePaidAsync(Guid orderId, string paymentId, CancellationToken ct)` — unknown order → returns `Expired` without changes and logs a warning (caller answers 200).
  - `Task HandleExpiredAsync(Guid orderId, CancellationToken ct)` — `Pending` → `Expired`, `ClosedAt` set; otherwise no-op.
  - `Task ResumeRefundAsync(Guid orderId, CancellationToken ct)` — for `Refunding` orders: `RefundAsync(paymentId, "refund-{orderId}")` then `Refunded`.
  - Algorithm of `HandlePaidAsync` is the spec's "Payment events → Paid" list plus "Refunds" (two-phase: commit `Refunding` + reason, then refund outside the lock, then `Refunded`). `AlreadySold` counts as this order's own success only when no *other* `Paid` order has this `HoldId`; otherwise `duplicate_payment`.
  - `POST /api/payments/simulated/{orderId}/pay` → 200 `OrderDto`; `POST /api/payments/simulated/{orderId}/cancel` → 204, leaves the order `Pending`. Owner only (404 otherwise). Controller mapped only when `IsSimulated(config)` (use an `IActionModelConvention`/feature provider or conditional `MapControllers` filter — builder's choice).

- [ ] **Step 1: Write the failing tests** (RecordingPaymentGateway from Task 3)

```csharp
[Fact] Paid_with_a_live_hold_sells_the_seats()                 // order Paid, PaidAt set, seat map shows sold
[Fact] Paid_twice_changes_nothing_the_second_time()            // still Paid, Refunds.Count == 0
[Fact] Paid_after_expiry_with_free_seats_sells_them()
[Fact] Paid_after_expiry_with_taken_seats_refunds_once()       // event ×2 → Refunded, RefundReason "seats_taken", Refunds.Count == 1, key "refund-{id}"
[Fact] Paid_after_the_screening_was_cancelled_refunds()        // "screening_cancelled"
[Fact] Paid_after_the_screening_started_refunds()              // "screening_started"
[Fact] Paid_while_the_payer_holds_the_same_seats_again_sells_to_the_payer()  // no refund; payer's new hold rows gone
[Fact] Two_paid_orders_for_one_hold_refund_the_second()        // "duplicate_payment"
[Fact] A_failed_refund_stays_Refunding_and_resumes()           // FailNextRefund → Refunding; ResumeRefundAsync → Refunded, same key twice
[Fact] Expired_event_marks_a_pending_order_expired_but_keeps_the_hold()
[Fact] Simulated_pay_settles_the_order_and_cancel_keeps_it_pending()
// PaymentConcurrencyTests
[Fact] Late_payments_for_the_same_seats_sell_exactly_once()    // 20 users, expired holds on the same 2 seats, 20 Paid in parallel
                                                                // → 1 Paid, 19 Refunded, seats sold once
```

- [ ] **Step 2: Run** `dotnet test --filter "PaymentEventTests|PaymentConcurrencyTests"` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): payment event handler with late sales and two-phase refunds`

### Task 5: Closing payment pages when a hold or screening ends

**Files:**
- Create: `api/src/Seatline.Api/Payments/OrderLifecycle.cs`
- Modify: `ExpiredHoldsSweeper.cs`, `HoldsController.cs` / `SeatReservationService.cs` (hold replace and release), `AdminScreeningsController.cs` (cancel)
- Test: `api/tests/Seatline.Api.Tests/OrderLifecycleTests.cs`

**Interfaces:**
- Consumes: `IPaymentGateway.ExpireAsync`, `PaymentEventHandler.HandleExpiredAsync` / `ResumeRefundAsync` (Task 4), `ISeatChangeNotifier`.
- Produces:
  - `Task OrderLifecycle.ExpirePendingForHoldAsync(Guid holdId, CancellationToken ct)`, `ExpirePendingForScreeningAsync(Guid screeningId, CancellationToken ct)`, `ExpirePendingOfExpiredHoldsAsync(CancellationToken ct)`, `ResumeRefundsAsync(CancellationToken ct)`. Each calls `ExpireAsync` outside any order lock; `AlreadyCompleted` → leave the order alone; `Expired` → `HandleExpiredAsync`. Failures are logged and retried on the next sweep.
  - Called: after a hold is replaced (old hold id) or released; after a screening cancel commits (which also notifies the freed seats as `available`); on every sweeper tick (expired holds' orders, then `Refunding` orders).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] Sweep_expires_pending_orders_of_expired_holds()        // order Expired, gateway.Expired contains its session id
[Fact] Sweep_leaves_an_order_alone_when_the_session_already_completed()  // gateway returns AlreadyCompleted → still Pending
[Fact] Replacing_a_hold_expires_its_pending_order()
[Fact] Releasing_a_hold_expires_its_pending_order()
[Fact] Cancelling_a_screening_expires_its_pending_orders_and_notifies_freed_seats()
[Fact] Sweep_resumes_refunds_left_in_Refunding()
```

- [ ] **Step 2: Run** `dotnet test --filter OrderLifecycleTests` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): close payment pages when holds or screenings end`

### Task 6: Stripe gateway, webhook and local Stripe CLI

**Files:**
- Create: `api/src/Seatline.Api/Payments/StripePaymentGateway.cs`, `api/src/Seatline.Api/Controllers/StripeWebhookController.cs`
- Modify: `PaymentServiceCollectionExtensions.cs`, `Seatline.Api.csproj` (Stripe.net, latest stable), `docker-compose.yml`, `render.yaml` (env keys, `sync: false`)
- Test: `api/tests/Seatline.Api.Tests/StripeWebhookTests.cs`, helper `Infrastructure/StripeSignature.cs`

**Interfaces:**
- Consumes: `IPaymentGateway`, `StripeOptions`, `WebOptions` (Task 2); `PaymentEventHandler` (Task 4).
- Produces:
  - `StripePaymentGateway` (provider `stripe`): Checkout session per Global Constraints, line item name = description, `UnitAmount` = amount in cents, quantity 1; `ExpireAsync` → `SessionService.ExpireAsync`, mapping "session already complete" to `AlreadyCompleted`; `RefundAsync` → `RefundService.CreateAsync(PaymentIntent = paymentId)` with the idempotency key. `ProviderPaymentId` = the session's `PaymentIntentId`.
  - `POST /api/payments/stripe/webhook` (anonymous, mapped only when Stripe is configured): reads the raw body, `EventUtility.ConstructEvent(json, header, secret, throwOnApiVersionMismatch: false)`; invalid → 400; `checkout.session.completed` with `payment_status == "paid"` → `HandlePaidAsync(orderId from metadata, payment_intent)`; `checkout.session.expired` → `HandleExpiredAsync`; anything else → 200.
  - Test helper `StripeSignature.Header(string payload, string secret, DateTimeOffset at)` → `t={unix},v1={hex HMAC-SHA256(secret, "{unix}.{payload}")}`.
  - Compose: API env `Stripe__SecretKey: ${STRIPE_SECRET_KEY:-}`, `Stripe__WebhookSecret: ${STRIPE_WEBHOOK_SECRET:-}`, `Web__BaseUrl: http://localhost:4173`; service `stripe-cli` (image `stripe/stripe-cli`, `profiles: [stripe]`, `STRIPE_API_KEY: ${STRIPE_SECRET_KEY}`, command `listen --forward-to api:8080/api/payments/stripe/webhook`).

- [ ] **Step 1: Write the failing tests** (factory with `Stripe:SecretKey = "sk_test_dummy"`, `Stripe:WebhookSecret = "whsec_test"`, RecordingPaymentGateway swapped in)

```csharp
[Fact] Webhook_with_a_bad_signature_is_400()
[Fact] Completed_event_settles_the_order()                   // signed checkout.session.completed JSON → order Paid
[Fact] Completed_event_delivered_twice_settles_once()
[Fact] Expired_event_expires_the_order()
[Fact] Completed_event_for_an_unknown_order_is_200_and_ignored()   // Review Focus 4
[Fact] Unrelated_event_types_are_200()
[Fact] Simulated_endpoints_do_not_exist_when_stripe_is_configured()  // POST /api/payments/simulated/{id}/pay → 404
[Fact] Webhook_does_not_exist_without_stripe()               // default factory → 404
```

- [ ] **Step 2: Run** `dotnet test --filter StripeWebhookTests` — Expected: FAIL.
- [ ] **Step 3: Implement.** The Stripe gateway itself is not called in tests (no network).
- [ ] **Step 4: Run** `cd api && dotnet test` and `docker compose config` — Expected: PASS / valid compose.
- [ ] **Step 5: Commit** `feat(api): Stripe Checkout gateway and signed webhook`

### Task 7: SignalR seat hub

**Files:**
- Create: `api/src/Seatline.Api/Reservations/SeatsHub.cs`, `SignalRSeatChangeNotifier.cs`
- Modify: `Program.cs` (`AddSignalR`, `MapHub<SeatsHub>("/hubs/seats")`, CORS policy `.AllowCredentials()`, replace `NullSeatChangeNotifier`)
- Modify: test csproj (`Microsoft.AspNetCore.SignalR.Client` 10.x)
- Test: `api/tests/Seatline.Api.Tests/SeatsHubTests.cs`

**Interfaces:**
- Consumes: `ISeatChangeNotifier`, `SeatStateChange` (Task 1).
- Produces:
  - Hub `/hubs/seats` (anonymous): `Task Watch(Guid screeningId)`, `Task Unwatch(Guid screeningId)`; group `screening:{id}`.
  - Client message `SeatsChanged` with payload `{ screeningId: Guid, seats: SeatStateChange[] }` (camelCase JSON).

- [ ] **Step 1: Write the failing tests** (client built with `HttpMessageHandlerFactory = _ => factory.Server.CreateHandler()`, transport LongPolling)

```csharp
[Fact] Watcher_receives_held_then_available_after_hold_and_release()
[Fact] Watcher_receives_sold_after_a_payment()
[Fact] Watcher_of_another_screening_receives_nothing()
```

- [ ] **Step 2: Run** `dotnet test --filter SeatsHubTests` — Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `cd api && dotnet test` — Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): live seat updates over SignalR`

### Task 8: Web foundations — Vitest, purchase API client, pure logic, live hook

**Files:**
- Modify: `web/package.json` (`vitest`, `@microsoft/signalr`; script `"test": "vitest run"`), `web/vite.config.ts` (test env `node`)
- Create: `web/src/lib/purchase.ts`, `web/src/lib/selection.ts`, `web/src/lib/countdown.ts`, `web/src/lib/useSeatUpdates.ts`
- Test: `web/src/lib/selection.test.ts`, `countdown.test.ts`, `web/src/i18n/index.test.ts`

**Interfaces:**
- Produces:
  - `purchase.ts`: types `SeatState = 'available' | 'held' | 'sold'`, `SeatMap`, `Hold`, `MyHold`, `Order` (mirroring the API DTOs; `Order.status` = the five `OrderStatus` strings, `refundReason` = the four codes or null), `PublicScreening`; `purchaseApi = { screenings(), screening(id), seatMap(id), hold(screeningId, seatIds), release(holdId), myHold(screeningId): Promise<MyHold | null>, checkout(holdId), order(id), simulatedPay(orderId), simulatedCancel(orderId) }`; `queryKeys` additions `seatMap(id)`, `myHold(id)`, `order(id)`, `screenings`.
  - `selection.ts`: `MAX_SEATS = 8`; `toggleSeat(selected: string[], seatId: string): { selected: string[]; limitReached: boolean }`; `applyTakenSeats(selected: string[], takenIds: string[]): { selected: string[]; dropped: string[] }`; `holdStillMine(hold: MyHold | null, changes: { id: string; state: SeatState }[]): boolean` (false when any of my held seats is reported `available`); `loadSelection(screeningId) / saveSelection(screeningId, ids) / clearSelection(screeningId)` (sessionStorage key `seatline.selection.{screeningId}`).
  - `countdown.ts`: `remainingSeconds(expiresAt: string, now: number): number` (never negative); `formatCountdown(seconds: number): string` (`605` → `"10:05"`, `5` → `"0:05"`).
  - `useSeatUpdates(screeningId: string, onChange: (changes) => void, onReconnect: () => void): void` — connects to `${API_URL}/hubs/seats` with automatic reconnect, calls `Watch` on connect and reconnect, `Unwatch` on unmount.

- [ ] **Step 1: Write the failing tests**

```ts
test('toggleSeat adds and removes, and refuses a 9th seat')   // 8 selected + new → limitReached true, length 8
test('applyTakenSeats drops exactly the taken seats')        // Review Focus 1
test('holdStillMine is false when one of my seats becomes available')   // Review Focus 5
test('formatCountdown pads seconds')                          // 605 → "10:05", 5 → "0:05", 0 → "0:00"
test('remainingSeconds never goes below zero')
test('detectLanguage picks the first supported language')     // ['fr','es-ES'] → 'es'; ['de'] → 'en'
```

- [ ] **Step 2: Run** `npm test` — Expected: FAIL (modules missing).
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the web checks (lint, format, test, build) — Expected: PASS.
- [ ] **Step 5: Commit** `feat(web): purchase client, selection logic and live seat hook`

### Task 9: Web — billboard and screening page

**Files:**
- Modify: `web/src/pages/HomePage.tsx` (billboard), `web/src/App.tsx` (route `/screenings/:id`), `web/src/i18n/en.ts`, `es.ts`
- Create: `web/src/components/SeatMap.tsx` (from `SeatGridPreview.tsx`, then delete the preview), `web/src/components/HoldPanel.tsx`, `web/src/pages/ScreeningPage.tsx`

**Interfaces:**
- Consumes: everything from Task 8; `formatDay`, `formatTime`, `locale` (existing).
- Produces:
  - Billboard: day tabs (`nextDays(7)`, same pill style as admin), movies of the chosen day with duration, age rating, poster or `PosterPlaceholder`, and start-time links to `/screenings/:id`; empty day → "No screenings this day".
  - `SeatMap({ seats, selected, mine, onToggle })`: same SVG shapes and colours as the preview; each seat a focusable button (`role="button"`, `aria-pressed`, label `t.screening.seatLabel(row, number, state)`); sold and others' held seats disabled; on screens < 640 px the map sits in a horizontal scroller with seats ≥ 28 px.
  - `ScreeningPage`: header (movie, `formatDay`, `formatTime`, price), `SeatMap`, `HoldPanel`. Flow per spec "Customer journey" steps 2 and 5: anonymous Continue → `saveSelection` + navigate `/login` with `state.from`; signed-in Continue → `hold` → countdown → Pay → `checkout` → `window.location.assign(paymentUrl)`. 409 on hold → `applyTakenSeats(takenSeatIds)` + notice. Live: `useSeatUpdates` updates the seat-map cache, drops taken seats from the selection, and refetches `myHold` when `holdStillMine` is false; reconnect → refetch the map. Countdown at 0 or `myHold` null with a previous hold → "Your hold ran out" notice and selection cleared. Cancelled screening (hold → 409 closed) → message, no map actions.

- [ ] **Step 1:** Implement the billboard, run the web checks — Expected: PASS. Commit `feat(web): billboard on the home page`.
- [ ] **Step 2:** Implement `SeatMap`, `HoldPanel`, `ScreeningPage`, run the web checks — Expected: PASS.
- [ ] **Step 3:** Rebuild the stack (`docker compose up -d --build`) and check in a browser: pick seats anonymously → sign in as `customer@seatline.dev` → back with the same selection → hold → countdown runs; a second browser context sees the seats turn held live; keyboard can select seats; 375 px viewport has no page-level horizontal overflow.
- [ ] **Step 4: Commit** `feat(web): screening page with live seat map and hold countdown`

### Task 10: Web — simulated payment and confirmation pages

**Files:**
- Create: `web/src/pages/SimulatedPaymentPage.tsx`, `web/src/pages/OrderPage.tsx`
- Modify: `web/src/App.tsx` (routes `/pay/simulated/:orderId`, `/orders/:id`, both behind `RequireAuth`), `web/src/i18n/en.ts`, `es.ts`

**Interfaces:**
- Consumes: `purchaseApi.order`, `simulatedPay`, `simulatedCancel` (Task 8).
- Produces:
  - `SimulatedPaymentPage`: order summary, a clear "Simulated payment — no money moves" notice, **Pay** (→ `simulatedPay` → navigate `/orders/:id`) and **Cancel** (→ `simulatedCancel` → navigate `/screenings/:screeningId`).
  - `OrderPage`: polls `order(id)` every 2 s while `Pending` or `Refunding`, up to 60 s, then shows "Still confirming — refresh in a minute"; `Paid` → "Purchase confirmed" with movie, date, time, seats, total (`Intl.NumberFormat(locale, EUR)`); `Refunded` → "Your payment was refunded" + `t.order.refundReasons[code]`; `Expired` → "This payment was not completed" with a link back to the screening.

- [ ] **Step 1:** Implement, run the web checks — Expected: PASS.
- [ ] **Step 2:** Browser check with the simulated gateway: full purchase from billboard to "Purchase confirmed"; cancel returns to the map with the countdown intact; the bought seats show sold in a second context; Spanish and English copy present.
- [ ] **Step 3: Commit** `feat(web): simulated payment and order confirmation pages`

### Task 11: Docs, CI and full verification

**Files:**
- Modify: `README.md` (purchase flow diagram, how to try it with and without Stripe, getting test keys and `stripe listen --print-secret`), `.github/workflows/ci.yml` (web job runs `npm test`), `docs/deployment.md` (Stripe env vars, webhook URL)
- Create: `docs/adr/0003-hold-and-payment-window.md` (the 10-min hold vs Stripe's 30-min minimum: close the session on expiry, sell late if free, otherwise refund; two-phase refunds)

- [ ] **Step 1:** Write the docs and CI change.
- [ ] **Step 2:** Run everything: `cd api && dotnet build -warnaserror && dotnet test`; web checks; `docker compose up -d --build` and one full simulated purchase in the browser — Expected: all green, purchase confirmed.
- [ ] **Step 3: Commit** `docs: block 3 purchase flow, ADR 0003 and CI web tests`
- [ ] **Step 4:** Update the shared handover note and stop. Merge into `main` only when Portu asks; never push.
