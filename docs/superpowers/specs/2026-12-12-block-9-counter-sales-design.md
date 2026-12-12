# Block 9: counter sales at the box office — design

Date: 2026-12-12 · Status: approved

## Intent

Seatline sells only online today: every order belongs to a customer account, is paid through Stripe (or the simulated
gateway) and its tickets arrive by email. A real cinema also sells at the counter. This block lets box office staff
sell seats to a walk-in customer on the same live seat map the website uses, take the money at the counter (cash or
card terminal), and hand over printed tickets. The point is that one hall sells through both channels and a seat is
never sold twice.

## Goals

- A new admin tab **Sell** (es **Vender**), first among the box office tabs. Staff pick a screening (today and
  upcoming, Scheduled, not started), then seats on the live seat map, a ticket type per seat (General / Reduced, the
  same tariffs as online) and optionally a coupon. The server quotes the total, as online.
- Two buttons take the payment: **Paid in cash** / **Cobrado en efectivo** and **Paid by card** / **Cobrado con
  tarjeta**. Nothing goes to a payment gateway: the order is Paid at once and its tickets exist at once.
- An optional customer email field. With an email, the usual ticket confirmation email is sent to it, in the
  language staff choose (default: the admin UI language). Without one, no email.
- After the sale, a success panel shows the purchase code, the seats and total, and a **Print tickets** /
  **Imprimir entradas** button that opens the order's PDF (same PDF as online) in a new tab, plus **New sale** /
  **Nueva venta**.
- Counter tickets are ordinary tickets: same signed QR, admitted at the door like any other.
- Sales (the Sales tab) count counter sales and show the split: tickets and revenue online vs at the counter, for
  the day and per screening.
- The Purchases tab can find a counter sale by its purchase code as well as by email, and cancels it (whole or some
  seats) like any other order.

## Non-goals

- No cash drawer, shift closing or till reconciliation.
- No receipt or invoice beyond the tickets PDF.
- No customer accounts created at the counter; a counter sale never appears in any customer's "My tickets", even if
  the email given belongs to an account.
- No new staff role: the existing admin (box office) role sells. Validators cannot.
- No CSV export (block 10).

## Anti-goals

- A seat sold online and at the counter at the same time. Counter sales use the same hold and sell path as online.
- A counter sale refunded through Stripe, or refunded by "no email, no charge". The money was taken at the counter;
  only staff give it back.
- Counter orders leaking into customer endpoints (my tickets, my order, customer cancel).

## Rules

- **Who:** admin policy only.
- **When:** while the screening is Scheduled and has not started (`now < StartsAt`); no online cutoff applies.
- **Seats:** staff hold seats exactly like a customer does (same hold endpoint, same per-user hold, same seat limit
  and expiry from `HoldOptions`). Seats held at the counter show as held to everyone else in real time. Completing
  the sale converts the hold to Sold through the existing confirm path; a hold that expired and lost a seat fails
  with the usual "seats not available" conflict and nothing is sold.
- **Several tills:** two staff members can sell the same screening at once, each with their own hold; one staff
  member has one hold per screening at a time, as a customer does.
- **Price:** the same pricing service as online (tariff per seat, coupon rules, global use limit, expiry). A coupon
  use is counted as for an online order, and freed when the counter order is cancelled, as for online orders.
  *Call:* the per-customer coupon check is skipped for counter sales (a walk-in has no account, and keying it on the
  staff user would block the coupon for that till); the global cap still applies.
- **Payment method:** stored on the order: `cash` or `card`. Provider `counter`.
- **Email:** optional; when given it must be a valid address. Email failure never cancels or refunds a counter
  order; its confirmation row may end Failed and that is all ("no email, no charge" applies to online orders only).
  Counter orders are never "confirming" for cancel purposes.
- **Cancel / refund:** from the Purchases tab with the existing box office rules (until the screening starts, used
  tickets refused, partial seats allowed). For a counter order the refund record is created and completed at once
  without a gateway call (Refunded, `CompletedAt = now`); staff hand the money back by the same method. The success
  message says so: en "Seats cancelled. Give back {amount} in cash." / "… by card." — es "Butacas anuladas.
  Devuelve {amount} en efectivo." / "… con tarjeta." A cancellation email goes out only if the order has an email.
- **Screening cancelled by the box office:** counter orders are refunded the same way (record Refunded at once, no
  gateway); cancellation emails only where an email exists. The cancel result tells staff how many counter
  purchases (and how much, per payment method) they must pay back at the counter.
- **Purchase code:** the last 8 hex digits of the order id, upper case, shown on the success panel and on the PDF.
  (Amended while planning: order ids are version-7 GUIDs whose first 8 digits are a timestamp shared by every order
  of the same minute; the existing order number on the PDF and email switches to the same last-8 code.) Search by
  code is case-insensitive and finds orders of either channel.

## Data

- `Order.UserId` becomes nullable: null for a counter order (no customer). New `Order.SoldById` (the staff user,
  null online), `Order.PaymentMethod` (`cash` / `card`, null online) and `Order.CustomerEmail` (the email given at
  the counter; null online and when none was given). The hold still belongs to the staff user, so the reservation
  and advisory-lock code keyed on the hold owner stays as is.
- A counter order is written directly as Paid (`PaidAt = now`), never Pending; `HoldId` is the staff hold it came
  from; `ProviderSessionId`, `PaymentUrl` and `ProviderPaymentId` stay null.
- Every place that reads `Order.UserId` today (ticket documents, admin order search, simulated payments, customer
  cancel, seeders) must handle null.
- Ticket documents (PDF and email) take the address from `Order.CustomerEmail` for counter orders and from the
  account otherwise. With no address, the PDF prints without one and no email row is written.

## API

- `POST /api/admin/counter-sales` (admin): `{ holdId, couponCode?, paymentMethod, email?, language? }` → 201 with
  the order (id, purchase code, seats, total). Refusals: 409 seats not available / hold not found, 409 coupon not
  accepted (same problem shape as checkout), 409 screening started or cancelled, 400 invalid email or method.
- The quote: reuse the existing hold quote for the staff user's hold, or a counter twin; either way the web shows the
  same server-computed total online and at the counter.
- `GET /api/admin/orders/{id}/tickets.pdf` (admin): the PDF of any Paid order.
- `GET /api/admin/orders` takes `email` or `code` (exactly one). Email search finds the account's online orders and
  the counter orders whose `CustomerEmail` matches (same normalisation). Counter orders show channel, payment
  method and the email given, if any.
- `GET /api/admin/sales` gains the online / counter split, computed by the existing rule (Paid orders, tickets not
  Cancelled, by screening day).
- Customer endpoints (`/api/orders/*`, `/api/tickets*`) keep filtering by the signed-in user, which excludes counter
  orders by construction.

## Web

- **Sell tab:** screening picker → seat map (the existing component) → type per seat, coupon field, server total →
  email + language → the two pay buttons. Releasing or changing seats works as online. Success panel as above.
- **Purchases tab:** search by email or by purchase code; counter rows show "Counter · cash" / "Taquilla ·
  efectivo" and the email if any; the cancel dialog's refund line for a counter order says the money is given back
  at the counter.
- **Sales tab:** online / counter split in the day figures and in each screening row.
- All copy in English and Spanish.

## Demo data

- The seeder adds a few counter sales (with and without email, both payment methods) on fresh databases.

## Approaches considered

- **Counter orders with no customer (chosen):** `UserId` null, the seller in `SoldById`. Customer endpoints exclude
  them for free; the cost is a nullable column that every query joining orders to users must handle.
- **Counter orders owned by the selling staff account:** no schema change to `UserId`, but every customer endpoint
  would then treat the admin as the buyer (their "My tickets", the customer cancel with its 2-hour rule and gateway
  refund), so each would need a channel filter; one missed filter leaks orders. Rejected.
- **A separate counter-sale table:** clean split, but tickets, refunds, sales and the door all key on `Order`; it
  would duplicate most of block 7 and 8. Rejected.

## Left to the builder

- Component split, query shapes, migration details, how the quote is shared.
- Where the purchase code goes on the PDF.
