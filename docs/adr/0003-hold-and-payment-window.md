# ADR 0003: A 10-minute hold, a 30-minute payment page, and what happens in between

- **Status:** Accepted
- **Date:** 2026-11-29

## Context

A hold lasts **10 minutes** (ADR 0002). Stripe Checkout sessions cannot expire sooner than **30 minutes** after
creation (`expires_at` minimum); Seatline asks for order creation + 31 minutes, a minute above that floor so clock
drift cannot push it under, and fixed per order so a retry under the same idempotency key sends identical parameters.
So a customer can still be looking at a valid payment page after the hold that
protected their seats is gone, and a card payment can complete after the seats were released, swept, taken by someone
else, or after the screening was cancelled or started.
Two rules must hold whatever the timing: **nobody is charged for seats they do not get**, and **a paid event is never
lost or applied twice** (Stripe retries webhooks, and the simulated gateway raises the same events).

## Decision

**Keep the 10-minute hold, close the payment page when the hold ends, and resolve late payments by selling if the
seats are still free, otherwise refunding.**

1. **Close on expiry (best effort).** The sweeper, the release and replace of a hold, and the cancellation of a
   screening expire the hold's `Pending` order: the gateway's `ExpireAsync` is called after the hold change commits and
   the order becomes `Expired`. If Stripe says the session already completed, nothing is marked and the paid event is
   handled when it arrives.
2. **Late payment: sell if free.** A paid event for an order whose hold is gone tries to sell the order's seats
   directly, all or nothing, while the screening is still scheduled and not started. Free seats, or seats held by the
   **same user**, can be taken (the payer is never refunded for seats they are holding again).
3. **Otherwise refund.** Reasons: `seats_taken`, `screening_cancelled`, `screening_started`, `duplicate_payment`
   (two payment pages for the same hold both completed; the first one wins).
   This also applies to an `Expired` order: a payment that completes while its session is being closed is honoured or
   refunded, never lost.
4. **One handler, row lock, repeats are harmless.** `PaymentEventHandler` is the only place orders change state. It
   runs under `SELECT … FOR UPDATE` on the order row. An event for a `Paid` or `Refunded` order is a successful
   no-op; for a `Refunding` order it resumes the refund with the same idempotency key, never a second refund. That is
   what makes repeated webhooks harmless. Reservation changes use the
   block-2 lock order (advisory locks, seats ascending, screening row, rows).
5. **Two-phase refunds.** No network call while the order row is locked:
   1. In the locked transaction: set `Refunding` with the reason, commit.
   2. Call the gateway with the Stripe idempotency key `refund-{orderId}`.
   3. Set `Refunded`.
   If step 2 or 3 fails, the next delivery of the event or the sweeper resumes the order from `Refunding`; the
   idempotency key makes the repeat safe. A crash can delay a refund but cannot double it or lose it.
6. **Server-side truth.** The amount is computed on the server; only the signed webhook (or the simulated gateway on
   the server) marks an order paid. Simulated endpoints are not mapped when Stripe is configured, and a Stripe key
   that is not `sk_test_…` stops the API from starting.

## Alternatives considered

| Option | Why not |
|---|---|
| **Extend the hold to 30 minutes** | Seats stay locked for three times as long by people who may never pay; the seat map gets emptier for everyone. A 10-minute hold is the product decision; the 30-minute floor is Stripe's constraint, not ours. |
| **Extend the hold when payment starts** | Same cost, and it needs a rule for how often it can be extended. Late payment handling is needed anyway for webhooks that arrive late. |
| **Reject late payments (always refund once the hold expired)** | Safe but needlessly unfriendly: the customer paid, the seats are free, and refunding would make them start over. |
| **Call the refund inside the order transaction** | Holds a row lock across a network call, and a failure after Stripe accepted the refund but before the commit would refund twice on retry. |
| **Rely on Stripe session expiry only** | The page stays open up to 30 minutes after the hold ended, and a customer would regularly hit the late payment path. |

## Consequences

- A customer can pay up to 31 minutes after starting; usually the seats are still free and the purchase succeeds, and
  when they are not the refund is automatic and the confirmation page says why.
- Refunds can lag: an order may sit in `Refunding` until the next event delivery or sweeper pass (every 60 s).
- Handling the late path adds code (direct sale, duplicate detection, two-phase refunds) that the happy path never
  runs, so it is tested explicitly.
- Several API instances would need a SignalR backplane and a leader for the sweeper; out of scope for now.

## How the tests prove it

Real PostgreSQL (Testcontainers), simulated gateway unless stated, Stripe events built and signed in the test:

- Paid with a live hold sells the seats; the same event again changes nothing.
- Paid after the hold expired: sold when the seats are free, refunded when they are taken (refund called once even if
  the event repeats); refunded after the screening was cancelled or started.
- Late payment while the payer holds the same seats again: sold to the payer, no refund.
- Two orders for the same hold both paid: one `Paid`, the other `Refunded` (`duplicate_payment`).
- Many late payments for the same seats at once: exactly one sold, the rest refunded.
- A refund that fails once leaves the order `Refunding`; the retry completes it with the same idempotency key.
- Sweeper, replacing a hold and cancelling a screening expire pending orders and call `ExpireAsync`.
- Webhook: bad signature gives 400; `completed` and `expired` events reach the handler.
