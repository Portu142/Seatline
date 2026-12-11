# Block 8 addition: the box office cancels a single order — design

Date: 2026-12-11 · Status: approved · Adds to `2026-12-10-block-8-cancellations-refunds-design.md` (same branch)

## Intent

A customer phones or walks up to the box office and asks for their purchase to be cancelled. Today only the customer
can cancel (until 2 h before) and the box office can only cancel a whole screening. This lets box office staff find a
customer's purchases by email and cancel one, with a full refund, without the 2-hour window.

## Goals

- A "Purchases" admin tab (es "Compras"), between Sales and Tariffs: one email field and a Search button.
- Search is by the full email, case-insensitive (exact match after trim). It lists that customer's Paid, Refunding and
  Refunded orders, newest first, at most 50, each with screening (film, date, time), seats, total and status.
- A Paid order the box office may cancel shows "Cancel" (es "Anular"); others show why not: started, ticket used,
  email still going out, or their state (refunding / refunded).
- Confirmation (an in-app dialog like the customer one): "Cancel customer@… 's purchase? They will be refunded
  €17.00 (J14, J15)." / es "¿Anular la compra de customer@…? Se le devolverán 17,00 € (J14, J15)."
- On cancel: full refund, seats back on sale, coupon use freed, cancellation email in the order language whose reason
  line says the box office cancelled the purchase (en "The box office cancelled this purchase." / es "La taquilla ha
  anulado esta compra."). The customer's order page shows en "The box office cancelled this purchase. We refunded your
  money." / es "La taquilla ha anulado esta compra. Te hemos devuelto el dinero.".
- Cancelled orders of this kind count nowhere in sales (same as customer cancels).

## Rules

- Allowed while the screening has not started (`now < StartsAt`) and is not Cancelled; no 2-hour window.
- Refused if any ticket of the order was Used at the door.
- Refused while the confirmation email is in flight (Pending, or Failed awaiting "no email, no charge") — same as the
  customer path; staff retry in a moment.
- New refund reason `box_office_cancelled`. It goes through the same locked `CancelPaidAsync` path as
  `customer_cancelled` and behaves identically after the decision: seats released (`ReleasesSeats`), sweeper release
  and refund resume include it, coupon use freed on Refunded, cancellation email queued, confirmation not in flight.
- Refusal reasons reuse `CancelRefusals` (`not_paid`, `confirming`, `ticket_used`, `screening_cancelled`) plus
  `screening_started` for "the screening has started" (the admin equivalent of `too_late`).

## API

- `GET /api/admin/orders?email=` (admin policy). Missing/blank email → 400. Unknown email → 200 with empty list.
  Response: the customer (name, email) or null, and the orders with id, screening (movie title, startsAt, auditorium),
  seats (row, number), total, status, refundReason, and `cancellable` + `notCancellableReason` (one of the refusal
  codes, or null) computed with the same rules as the cancel itself (shared helper, like `CancelRules`).
- `POST /api/admin/orders/{id}/cancel` (admin policy). 200 with the updated admin order row; 404 unknown order; 409
  "Order cannot be cancelled." with `reason` (refusal code). Same two-phase refund as the customer cancel (commit
  Refunding, then gateway, then Refunded; the sweeper resumes).
- No ownership check on the admin path (`ownerId` null), no rate limit beyond the admin policy.

## Copy fixes folded in (seen while demoing block 8)

- The cancellation email heading becomes neutral for every reason: en "Your purchase has been cancelled" / es "Tu
  compra se ha cancelado" (today es "Hemos cancelado tu compra" sits above "Has cancelado esta compra.").
- On the order page itself, ticket rows do not show the "View purchase" link (it points to the same page). My tickets
  keeps it.

## Non-goals

Search by order number (the 8-character number repeats across orders made in the same minute), partial refunds,
cancelling from the occupancy map, recording which staff member cancelled, partial email search.

## Approaches considered

1. New admin tab + admin endpoints reusing `CancelPaidAsync` with a new reason — chosen: one locked path, small diff.
2. Let staff open the customer order page (`/orders/{id}`) with admin rights — rejected: mixes customer and staff
   permissions on one page and still needs a way to find the order.
3. Cancel from the occupancy seat map — rejected for now (Portu chose email search); possible later in block 10.

## Left to the builder

Exact component split of the tab, query keys, where the shared "may the box office cancel" helper lives, test names.
