# ADR 0004: Ticket email through a transactional outbox, and no email means no charge

- **Status:** Accepted
- **Date:** 2026-12-02

## Context

A paid purchase must produce something the customer can carry into the cinema: one ticket per seat, each with a QR
code, shown in the app, downloadable as a PDF and sent by email. Three requirements pull against each other:

- The confirmation email must **never be lost**: not by an SMTP outage, not by an API restart.
- The customer must **never keep paying for tickets they cannot receive** (decided by Portu: no email, no charge).
- The deployed demo has **no sending domain** yet, and its demo accounts use fake addresses, yet the email must still
  be inspectable.

Sending is also a network call, and ADR 0003 forbids network calls while an order row is locked.

## Decision

**Store the email in an outbox row in the same transaction that marks the order `Paid`; a background worker sends it
with retries; if it can never be delivered, cancel the tickets and refund.**

1. **Outbox row with the Paid transaction.** `PaymentEventHandler` inserts the tickets and one `OutgoingEmails` row
   (unique `OrderId`) atomically with `Paid`. The email is rendered then (pure CPU, no network). If rendering throws, the
   order is still `Paid`, the row is stored `Pending` without a body and the sender renders it on each attempt.
2. **Worker with leases.** `EmailOutboxSender` polls every `Email:PollSeconds` (5), claims up to 10 due rows with
   `FOR UPDATE SKIP LOCKED` and a 2-minute lease, commits, and only then talks to SMTP. Several API instances never send
   the same row at once. "Sent" means the SMTP server accepted the message.
3. **Retries:** after failures 1 to 5 wait 30 s, 2 min, 5 min, 10 min, 15 min (about 30 minutes). The 6th failure marks
   the row `Failed`.
4. **No email, no charge.** A `Failed` row calls `HandleEmailUndeliverableAsync`, the one allowed transition out of
   `Paid`. Order of operations:
   1. Under the order lock: tickets become `Cancelled` and the order becomes `Refunding` (reason `email_undeliverable`);
      commit.
   2. Afterwards, in a separate step under the per-hold lock, the seats are released (skipped if another order of the
      same hold is `Paid`; when the screening has already started the seats stay sold and only the money goes back).
   3. The existing two-phase refund completes it (key `refund-{orderId}`, no lock held during the gateway call).

   A sweep repairs both failure points: a `Failed` outbox row on a still-`Paid` order (a missed call), and seats still
   sold for an `email_undeliverable` order. Repeating the event is a no-op.
5. **Sending switched off.** With `Email:Enabled=false` (the default outside docker-compose) rows are written as
   `NotSent`, no worker runs, the order page explains that the demo does not send email, and nobody is refunded.
   `NotSent` is final: switching sending on later only affects new purchases.
6. **Viewer equals what was sent.** The stored HTML holds one placeholder per QR; the sender swaps it for an inline
   `cid:` image, the in-app viewer (`GET /api/orders/{id}/email`) for a `data:` URI of the same PNG, shown in a
   sandboxed iframe.
7. **Tickets can be resold.** The unique index on tickets `(ScreeningId, SeatId)` is partial (`Status <> 'Cancelled'`),
   so a seat freed by a cancelled purchase can be bought again while the old cancelled ticket stays as history.
8. **Signed codes.** A ticket code is `SL1.{ticketId:N}.{signature}` (HMAC-SHA256, base64url, key `Tickets:SigningKey`,
   at least 32 characters, compared in constant time). It holds only the version and the ticket id; seat, screening and
   status are read from the database at the door, so there is nothing in it worth editing.

## Alternatives considered

| Option | Why not |
|---|---|
| **Send inline in the request after `Paid`** | Simplest, but an SMTP failure or a crash loses the email silently, the viewer would have to rebuild the email separately, and it puts a network call inside the purchase path. |
| **External queue (RabbitMQ or similar)** | Robust at scale, but another service to run and deploy for one cinema. The outbox table gives the same durability with the database already there. |
| **Send first, mark `Paid` only if it works** | Holds the order (and seats) open on a slow SMTP server, and a crash between sending and committing sends twice. |
| **Keep the money and just retry forever** | Contradicts "no email, no charge": the customer could pay for tickets that never arrive. |
| **Cancel, free seats and refund in one transaction** | Would take reservation locks while holding the order lock, the opposite of the lock order used everywhere else. Committing the cancellation first and releasing seats after is safe because the sweep finishes an interrupted release. |

## Consequences

- Delivery is at-least-once to the SMTP server. A crash after the server accepted a message but before `Sent` is stored
  can send it twice; for a confirmation email that is acceptable.
- A bounce after acceptance (for example a mistyped address) is not detected, so that customer keeps tickets they can
  still open in the app.
- For up to about 30 minutes the customer already sees valid tickets that may then become `Cancelled`; the order page
  says why and that the money was refunded.
- Refunds for undeliverable emails can lag until the sweep runs, like any `Refunding` order (ADR 0003).
- Changing `Tickets:SigningKey` invalidates every issued QR.
- The PDF uses QuestPDF's default font (Lato) and clamps titles to 3 lines; Archivo is not embedded.

## How the tests prove it

Real PostgreSQL (Testcontainers), a fake `ISmtpSender` unless stated:

- Paid creates one ticket per seat and exactly one outbox row in the same transaction; a repeated Paid creates nothing;
  the database refuses two live tickets for one seat, but allows a new one after the old is `Cancelled`.
- Codes verify to their ticket id; any changed character, another key, an unknown version or garbage fails.
- The sender sends a due row with the QR images and the PDF; failures follow the 30 s / 2 / 5 / 10 / 15 min backoff and
  the 6th ends `Failed`; two senders at once send a row once; a render failure that later succeeds sends normally.
- A `Failed` row cancels the tickets, frees the seats, and refunds once with `email_undeliverable`; repeating it changes
  nothing; the sweep repairs a missed call and seats still sold.
- `Email:Enabled=false` writes `NotSent`, sends nothing and never refunds.
- One end-to-end test sends through a real SMTP server (Mailpit in a container) and checks the PDF attachment.
- Endpoints are owner-only (404 for anyone else), the PDF starts with `%PDF`, and the viewer HTML contains a
  `data:image/png` per ticket.

## Addendum (2026-12-10, block 8)

The outbox now holds one row per order and email kind: the unique index is on `(OrderId, Kind)`, where `Kind` is
`Confirmation` or `Cancellation`. A confirmation that was never sent can be `Withdrawn` when the order is cancelled.
