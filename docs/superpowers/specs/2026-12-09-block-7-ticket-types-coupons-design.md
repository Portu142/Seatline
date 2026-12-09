# Block 7 — Ticket types and coupons

Status: draft for approval · 2026-12-09

## Intent

Seatline is a portfolio project; blocks 1 to 6 are the MVP, merged into `main`. Phase 2 makes it feel like a
product, in four blocks agreed with Portu: **7 ticket types and coupons**, 8 customer cancellations and refunds,
9 counter sales at the box office, 10 a professional admin panel with charts. This block comes first because it
changes how a price is computed, and blocks 8 and 10 build on that (exact refunds per ticket, revenue by type).

Today every seat of a screening costs the screening's single price, and an order charges seats × price. After this
block a customer picks a ticket type for each seat (General, or Reduced for students and seniors), may enter a
discount code, and sees the exact total before paying. The box office manages both from two new tabs.

What a reviewer should notice: the price is always computed by the server from the current tariffs and coupon
(nothing the browser sends can lower it), every ticket keeps the type and the price actually paid, and a coupon
with N uses left is never used N + 1 times, even when many customers redeem it at the same moment (the same kind of
guarantee that prevents selling a seat twice).

## Goals

1. Ticket types defined once for the whole cinema ("tariffs"), applied to every screening as a percentage off the
   screening's price. Seeded: **General** (0 %, the default) and **Reduced** / **Reducida** (25 %, proof required).
2. Choosing a type per seat after the seats are held, with the total recalculated live from server prices.
3. Coupons: a code giving a percentage or a fixed amount off the whole order, with a maximum number of uses, an
   optional expiry date and one use per customer. A use is set aside when checkout starts and confirmed by payment.
4. Every ticket stores its type and the price paid for it, ready for block 8's exact refunds.
5. The type shows wherever a ticket shows: My tickets, the PDF, the confirmation email, and the door, which tells
   staff to ask for proof when the type requires it.
6. Box office tabs **Tariffs** and **Coupons**; the Sales tab's revenue becomes the sum of prices actually paid.
7. The demo catalog seeds both types and a demo coupon, and seeded sales include reduced tickets and coupon uses.

## Non-goals

- Customer cancellations and refunds (block 8), counter sales (block 9), charts and reports (block 10).
- A price per type per screening (Portu chose cinema-wide tariffs).
- Using Stripe's own prices or coupons (needs an account, and the demo runs on simulated payments).
- More than one coupon per order, coupons limited to a film or a screening, coupons on single seats.
- Checking proof online (uploading a student card). Proof is checked by staff at the door.
- Free orders: a coupon never brings an order below 0.50 € (Stripe's minimum charge).
- "Spectator day" as a ticket type. It stays a screening price (the seeder's 6.00 € Wednesdays) and is only
  labelled in the UI.

## Anti-goals

- A price decided or trusted from the browser. The web shows a preview; the server's figure is what is charged.
- A coupon used more times than its limit through a race between customers.
- Changing the price of an order already created when a tariff or coupon is edited afterwards.
- English sentences from the API shown in the Spanish UI (block 6 fix): every new error has a translated message.

## Approaches

Three ways were considered (Portu chose the first):

1. **Server-side pricing at checkout (chosen).** The web sends the type of each held seat and the coupon code when
   the customer pays; the server computes the amount from current tariffs and coupon, stores it per seat and opens
   the payment page for that exact amount (simulated or Stripe). A read-only quote endpoint gives the web the same
   figures for the live preview. Fits the existing checkout, works with both payment providers, keeps pricing out of
   the live seat holds.
2. **Type chosen when holding a seat on the map.** Ties prices to the hold and its real-time updates, the most
   delicate part of the system, for no customer benefit. Dropped.
3. **Stripe prices and coupons.** Needs a Stripe account and does nothing in simulated mode, which is how the demo
   runs. Dropped.

## What customers see (agreed with Portu)

After holding seats, the purchase panel (desktop sidebar and the mobile buy bar's sheet) lists each held seat with a
type selector, General by default, and a coupon field:

```
Row G · 8   [General ▾]    8,50 €
Row G · 9   [Reduced ▾]    6,38 €
Coupon  [ESTRENO10] [Apply]   −1,49 €
Total                        13,39 €
[ Pay 13,39 € ]
```

- Prices come from the quote endpoint and refresh when a type changes or a coupon is applied or removed.
- A rejected coupon shows why, translated: unknown code, expired, no uses left, already used by you, not active.
- Types that require proof show a short hint under the selector ("Bring your student or senior card").
- Screenings on the spectator day show a "Spectator day" label next to their price on the billboard and the
  screening page.
- The simulated payment page, the order page, My tickets, the PDF and the email show the type and price of each
  ticket, and the discount line with the coupon code when there is one.

## What staff see (agreed with Portu)

- **Door:** a valid ticket whose type requires proof adds a line to the green verdict: "Reduced: ask for proof".
- **Tariffs tab** (`/admin/tariffs`): list of types in display order with name (English and Spanish), discount %,
  proof required, active. Create, edit, deactivate and reactivate. The default type (General) cannot be deactivated
  and its discount is fixed at 0 %. A type that has been sold is never deleted, only deactivated.
- **Coupons tab** (`/admin/coupons`): list with code, discount, uses (`used / max`), expiry, active. Create,
  deactivate, reactivate. Once a coupon has been used, its code, kind and value are locked; max uses and expiry can
  still change.
- **Sales tab:** revenue is the sum of what tickets were actually paid (it is tickets × screening price today),
  with the same filter as now: tickets that are not cancelled, of `Paid` orders. Block 8 revisits refunds.

## Design

### Data

- `TicketType`: `Id`, `Name` (≤ 40), `NameEs` (≤ 40), `DiscountPercent` (int, 0–90), `RequiresProof`, `IsDefault`
  (exactly one, General), `Active`, `SortOrder`, `CreatedAt`.
- `Coupon`: `Id`, `Code` (unique, stored upper case, 3–20 of `A-Z 0-9 -`), `Kind` (`Percent` | `Amount`), `Value`
  (Percent: int 1–90; Amount: 0.50–50.00 €), `MaxUses` (1–100 000), `ExpiresAt` (nullable; set from a date, the
  date is inclusive: valid until 23:59:59 of that day in cinema time), `Active`, `CreatedAt`.
- `OrderSeat` gains `TicketTypeId` and two prices: `ListPrice` (screening price after the type discount) and
  `PaidPrice` (after the coupon's share). `Ticket` copies `TicketTypeId` and `PaidPrice` when issued.
- `Order` gains `CouponId` (nullable) and `Discount` (≥ 0). Invariant: `Amount = Σ ListPrice − Discount
  = Σ PaidPrice`.
- Migration backfill: every existing order seat, whatever its order's status, and every ticket get the General
  type and `ListPrice = PaidPrice =` their order's `Amount / seat count`, rounded to cents with any remainder on the
  last seat in seat order (every existing order has a single price, so this is normally exact). `Discount = 0`.

### Pricing rules

- Type price = screening price × (1 − discount % / 100), rounded to cents, half away from zero
  (8.50 € at 25 % → 6.38 €), and never below 0.50 € a seat, so an order without a coupon can always be charged.
- Coupon discount on the subtotal Σ ListPrice: Percent → subtotal × value / 100 rounded to cents; Amount → value.
  Then capped so the total is at least 0.50 € (the floor limits only the coupon's discount).
- The discount is spread over the seats in proportion to their list prices, rounded to cents, with the rounding
  remainder on the last seat in seat order, so Σ PaidPrice equals the amount exactly.
- One function computes all of this, used by both the quote and the checkout, so they can never disagree.

### Quote and checkout

- `POST /api/holds/{holdId}/quote` (owner only, read-only, under the existing purchase rate limit so codes cannot
  be guessed in bulk) with `{ seats: [{ seatId, ticketTypeId }], couponCode? }`
  returns the lines (seat, type, list price, paid price), subtotal, discount, total and the coupon outcome
  (`applied`, or a reason code: `unknown`, `expired`, `exhausted`, `already_used`, `inactive`). It reserves nothing.
- `POST /api/holds/{holdId}/checkout` takes the same body plus `language`. A seat left out gets the default type, so
  existing clients and tests keep working. A seat not in the hold, or an inactive type, is rejected (400 / 409 with
  a problem title the web translates). A coupon that fails is a 409 with the same reason codes; nothing is created.
- **Coupon uses are set aside at checkout.** Under an advisory lock on the coupon, the server counts its active
  uses — orders with that coupon in `Pending`, `Paid` or `Refunding` — and refuses when they reach `MaxUses`, or
  when this customer already has one. Expired and refunded orders release their use. The coupon lock is always
  taken after the existing hold-owner lock and never while an order row is locked, so it adds no lock cycle.
  "This customer" is the signed-in account (checkout always requires one). Orders of the same hold are left out
  of the one-use-per-customer count, so changing the selection never answers `already_used`.
- **Changing the selection.** Every checkout prices the request first. If a `Pending` order exists for the hold
  with the same types, coupon and amount, it is reused as today (its stored payment page is returned). Otherwise
  that order is closed first, in its own step before the locked transaction, the way a replaced hold's order is
  (status `Expired`, payment page expired after commit, coupon use released), and then a new order is created for
  the new amount. A crash between the two steps leaves only an expired order; the customer retries. A payment that
  still lands on the closed order's page follows the existing late-payment rules (sold if it wins the hold,
  otherwise refunded as a duplicate payment).
- If the coupon is no longer valid when checkout runs (deactivated, expired, exhausted), checkout refuses with the
  reason and changes nothing; an open payment page of an earlier order stays as it was until its hold expires.
- **Late payments** of an expired order are honoured as today, coupon included, even if that takes the coupon past
  its limit or breaks one use per customer: the customer paid the price shown, and refunding over a counter would
  be worse. From then on the order counts as a use again. This is logged, and the Coupons tab can then show more
  uses than the maximum.
- A refunded order releases its use, so a customer who cancels (block 8) can use the code again: the cancelled
  order kept no discount.

### Spectator day

A cinema setting `Pricing:SpectatorDay` (default `Wednesday`) marks the day. Screening list and detail responses
gain `isSpectatorDay`, computed in the cinema time zone. Nothing else changes: the seeder's lower Wednesday price
is still the screening price.

### Door, tickets, email, PDF

- The door's valid verdict gains `ticketType { name, requiresProof }`, the name in the request language.
- Ticket, order and email responses carry each ticket's type name (in the request or order language) and paid
  price; the order carries discount and coupon code.

### API compatibility

Existing responses only gain fields; none is renamed or removed, so existing clients and tests keep working.

### Box office API

- `GET/POST/PUT /api/admin/ticket-types`, `POST /api/admin/ticket-types/{id}/deactivate` and `/activate`.
- `GET/POST/PUT /api/admin/coupons`, `POST /api/admin/coupons/{id}/deactivate` and `/activate`. The list includes
  the active-use count.
- `GET /api/ticket-types` (public): the active types in order, names in the request language, for the selector.

### Demo data

- The catalog seeder creates General and Reduced if there are no types, and a demo coupon `ESTRENO10` (10 %,
  500 uses, no expiry) if there are no coupons.
- The sales seeder gives about one seeded ticket in five the Reduced type and applies `ESTRENO10` to some seeded
  orders, deterministically, so the Sales tab and My tickets look realistic. Seeded orders keep the `sim_seed_`
  prefix and stay out of background work as before.

### Web

- Purchase panel with per-seat type selectors, coupon field and quote-driven totals, on desktop and mobile.
- Tariffs and Coupons tabs with forms validated by zod mirroring the API rules, both languages.
- Type and price per ticket on My tickets and the order page; door verdict line; spectator-day label.

## Tests

- Pricing: rounding (8.50 € at 25 % = 6.38 €), proportional coupon split with remainder, 0.50 € floor, Amount
  coupons larger than the subtotal.
- The server ignores any price the client could send; the quote total always equals the checkout amount.
- **Coupon concurrency:** 20 customers check out at once with a coupon that has 5 uses left: exactly 5 orders carry
  it, the rest get `exhausted`. One customer, two holds: the second checkout gets `already_used`.
- A use is released when its order expires or is refunded, and reused by someone else.
- Changing the type of a seat after checkout started replaces the pending order and releases its coupon use.
- A late payment with a coupon is honoured even past the limit.
- Deactivated types are not offered and are refused at checkout; editing a tariff does not change existing orders.
- Door verdict includes the type and proof flag; Sales revenue sums paid prices (mixed types and a coupon).
- Migration backfill keeps every existing order's total.
- Web: selector and coupon flows, translated coupon errors, admin forms.
- End-to-end: the purchase test buys one General and one Reduced seat with the demo coupon and checks the total.

## Review focus

1. A hold with seats of one screening and a stale quote: the customer changes a type in another tab — checkout
   must price from the server, never reuse a stale amount.
2. A coupon deactivated or expired between quote and checkout: checkout refuses it with a translated reason.
3. The last use of a coupon taken by a pending order that then expires: the next customer can use it.
4. An order whose coupon brings it under 0.50 €: total is exactly 0.50 €, the split still sums to the amount.
5. Mobile: the type selectors and coupon field fit at 375 px without horizontal scroll.

## Left to the builder

- Exact component structure of the purchase panel and the admin tabs, following existing patterns.
- How the quote is debounced and cached on the web.
- Index choices for counting active coupon uses.
- Copy details beyond those quoted here, in both languages.
