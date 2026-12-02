# Block 4 — Tickets: signed QR, My tickets, email and PDF

Status: draft for approval · 2026-12-01

## Intent

Seatline is a portfolio project. Block 3 ends with "Purchase confirmed". Block 4 turns
that purchase into something a customer can carry into the cinema: one ticket per seat,
each with a QR code that only the server could have produced, shown in the app, sent by
email and downloadable as a PDF. The engineering a reviewer should notice is that tickets
cannot be forged (HMAC-signed codes), that the confirmation email is never lost (a
transactional outbox), and that the email can be inspected inside the app even on a
deployed demo with fake demo addresses.

Block 4 ends when a purchase produces tickets, the ticket email lands in Mailpit locally,
and the same email can be opened from the order page.

## Goals

- One ticket per sold seat, created in the same transaction that marks the order Paid.
- A signed QR code per ticket; tampered or invented codes fail verification.
- "My tickets" page: upcoming and past screenings, QR full screen, PDF download.
- Confirmation email with one QR per seat and the PDF attached, in the purchase language.
- Reliable delivery: email stored in an outbox with the Paid transaction, sent by a
  background worker with retries for about 30 minutes.
- No email, no charge: if the tickets cannot be emailed after the retries, the purchase is
  cancelled (tickets `Cancelled`, seats back on sale) and refunded automatically.
- In-app email viewer on the order page that shows the stored email.
- PDF with one page per ticket, styled like a printed cinema ticket.
- Home-page copy that already promises an uncopyable QR ticket stays true.

## Non-goals

- Scanning and marking tickets as used at the door (block 5). The ticket status exists
  (`Valid`, `Used`, `Cancelled`); this block produces `Valid`, and `Cancelled` only when
  the tickets could not be emailed.
- Ticket types and reduced prices, transfers, cancellations or refunds requested by the
  customer (later phases).
- Wallet passes (Apple/Google), SMS.
- Sending email from the deployed demo (no domain yet). The sending path is ready and
  is switched on by configuration once Portu has a provider and a verified domain.
- Deployment: only when Portu asks.

## Anti-goals

- A ticket code that encodes anything a customer could edit to get another valid ticket
  (seat, screening) without the signature failing.
- Losing a confirmation email because the SMTP server was down or the API restarted.
- Keeping a customer's money when their tickets could not be emailed.
- The viewer showing something different from what was (or would be) sent.
- Secrets (QR signing key, SMTP password) in code or committed config.

## Approaches considered (email delivery)

| | Approach | Trade-off |
|---|---|---|
| **A (chosen)** | Transactional outbox: the email is rendered and stored in the same transaction that marks the order Paid; a background worker sends it over SMTP with retries. The viewer reads the stored email. | No lost emails, viewer equals what was sent, works with sending switched off. One more table and a worker. |
| B | Send right after Paid inside the request. | Simplest; an SMTP failure or crash loses the email silently, and the viewer would have to rebuild it separately. |
| C | External queue (RabbitMQ or similar). | Robust at scale, but another service to run and deploy for one cinema. |

Portu picked **A** and the "both" option for the demo (sending ready + in-app viewer) on
2026-12-01.

Decided without alternatives worth listing (builder's calls stated to Portu):
QR codes and PDFs generated on the server with **QRCoder** and **QuestPDF** (Community
licence); QR payload format `SL1.{ticketId}.{signature}`; email and PDF in the purchase
language, sent by the web at checkout.

## What the customer sees (agreed with Portu)

1. **Order confirmation (`/orders/:id`)**, once Paid, adds: the tickets (one per seat, each
   with its QR), "Download PDF" (all tickets of the order), and "See the email we sent
   you", which opens the stored email in a dialog (subject, body with QRs, the PDF as an
   attachment link).
2. **My tickets (`/tickets`)**, linked from the header and replacing the placeholder line
   on My account: upcoming screenings first, past ones below and dimmed. Each screening
   groups its tickets; each ticket can open its QR full screen (to show at the door); each
   screening offers its PDF.
   ```
   The Glass Orchard            Fri 4 Dec · 21:00 · Hall 1
     [QR] Row E · Seat 10   Valid
     [QR] Row E · Seat 11   Valid            Download PDF
   ```
3. **The email**: subject "Your tickets for The Glass Orchard", one QR per seat, PDF
   attached, in the purchase language.
4. **The PDF**: one page per ticket — movie, date and time, hall, row and seat, a large QR,
   order number — in the visual identity (paper and ink, Archivo, ticket yellow accent).

All new text exists in English and Spanish.

## Design

### Tickets

New table `Tickets`: `Id` (Guid v7), `OrderId`, `ScreeningId`, `SeatId`, `Row`, `Number`,
`Status` (`Valid` | `Used` | `Cancelled`, string), `CreatedAt`, `UsedAt` (nullable),
`UsedByUserId` (nullable). Unique index on (`ScreeningId`, `SeatId`) — the database refuses
two tickets for the same seat of a screening, like it refuses two reservations. Index on
`OrderId`.

Created in `PaymentEventHandler` inside the transaction that sets the order to `Paid`, one
per `OrderSeat`. A redelivered Paid event finds the order already Paid and creates nothing.
Refunded orders never get tickets.

**Orders paid before this block** *(my call)*: an idempotent backfill at startup (in the
existing database initializer, after migrations) gives every `Paid` order without tickets
its tickets and a `NotSent` outbox row. Only local databases have such orders today.

**Cancelled screenings**: admin cancel already refuses (409) once any seat is sold, so a
screening with tickets cannot be cancelled in this block. Tickets start as `Valid` and
become `Cancelled` only through "No email, no charge" below.

### Ticket codes

`TicketCodes` service (singleton):

- `string Create(Guid ticketId)` → `SL1.{ticketId:N}.{signature}` where `signature` is
  base64url (no padding) of HMAC-SHA256 over the UTF-8 bytes of `SL1.{ticketId:N}` with
  the key `Tickets:SigningKey`.
- `bool TryVerify(string code, out Guid ticketId)` → parses, recomputes, compares with
  `CryptographicOperations.FixedTimeEquals`. Unknown version, bad format, bad signature →
  false. Used by block 5; tested now.
- `Tickets:SigningKey` is required at startup and at least 32 characters; docker-compose
  has a development default, Render generates one, tests set their own.

The code holds only the version and the ticket id. Seat, screening and status are looked
up from the database at the door, so nothing in the code is worth editing.

### Purchase language

`POST /api/holds/{holdId}/checkout` accepts an optional body `{ language: "en" | "es" }`
(anything else or missing → `en`). Stored on the order (`Order.Language`, new column,
default `en`). The web sends its current language. Email and PDF use the order's language.
When checkout reuses a `Pending` order, the language is updated to the latest request; it
is final once the order is Paid. *(My call.)*

### Email outbox

New table `OutgoingEmails`: `Id`, `OrderId` (unique — one confirmation per order), `To`,
`Subject`, `HtmlBody`, `TextBody`, `Language`, `Status` (`Pending` | `Sent` | `Failed` |
`NotSent`), `Attempts`, `NextAttemptAt`, `LeaseUntil` (nullable), `LastError` (nullable),
`CreatedAt`, `SentAt` (nullable).

- Rendered and inserted in the same Paid transaction as the tickets (rendering is pure
  CPU; no network call under the order lock). `To` is the customer's account email.
- The stored HTML references each ticket's QR through a placeholder per ticket; the
  sender replaces it with an inline `cid:` image, the viewer with a `data:` URI of the
  same PNG. Text and layout are stored once, so the viewer shows what was sent.
- The PDF attachment is generated from the tickets when sending and when downloading. It
  is deterministic for a given order, so the attachment the viewer links to is the same
  document.
- **Sending switched off** (`Email:Enabled = false`, the default outside docker-compose):
  rows are written with status `NotSent` and no worker runs. The viewer says the demo
  does not send email. `NotSent` is final: switching sending on later sends only emails
  of new purchases. *(My call.)*
- **Rendering never blocks the Paid transaction, but no email means no charge** (decided
  by Portu on 2026-12-02): tickets are mandatory in the Paid transaction. If rendering the
  email throws, the order still becomes Paid and the outbox row is stored `Pending` with no
  body and the error in `LastError`; the sender retries rendering on each attempt, within
  the same retry window as sending (below). The account email always exists (Identity
  requires a unique email).
- **"Same document"** means the same content: the PDF is regenerated from the tickets each
  time and may differ in embedded metadata such as the creation timestamp.

### Email sender

`EmailOutboxSender` background service, every `Email:PollSeconds` (default 5):

1. Claim up to 10 due rows: `Pending`, `NextAttemptAt <= now`, lease empty or expired —
   set `LeaseUntil = now + 2 min` with `FOR UPDATE SKIP LOCKED`, commit. Several API
   instances never send the same row twice at once.
2. For each row, outside any transaction: render it first if it has no body yet, then
   build the MIME message (HTML + text, inline QR PNGs, PDF attachment
   `seatline-tickets-{orderId8}.pdf`) and send it through `ISmtpSender` (MailKit).
3. Success → `Sent`, `SentAt`. Failure (rendering or sending) → `Attempts + 1`,
   `LastError`, `NextAttemptAt` with backoff **30 s, 2 min, 5 min, 10 min, 15 min** (about
   30 minutes in total). Lease cleared either way.
4. After the 5th failed retry (6 attempts in all) → `Failed`, logged as an error, and the
   order is **cancelled and refunded** (below).

"Sent" means the SMTP server accepted the message; a later bounce (e.g. a mistyped
address) is not detected.

### No email, no charge (decided by Portu)

When the outbox row ends `Failed`, the sender calls a new
`PaymentEventHandler.HandleEmailUndeliverableAsync(orderId)`:

1. Lock the order. Only a `Paid` order is affected (anything else: no-op, so repeats are
   harmless). This is the one allowed transition out of `Paid`.
2. In the same order-locked transaction: tickets → `Cancelled`; order → `Refunding` with
   reason `email_undeliverable`. The order's `Sold` seat rows are released (deleted) through
   `SeatReservationService` on its own scope, following the existing rule (order lock
   first, reservation locks inside the reservation service; never the other way round) and
   only if the screening has not started — after it started the seats stay sold and only
   the money goes back. Freed seats are broadcast as `available` after commit.
3. Then the existing two-phase refund completes it (`refund-{orderId}` key, no network call
   under the order lock, resumed by the sweeper if interrupted) → `Refunded`.

While the retries run (up to ~30 minutes) the customer already sees the tickets, the QRs
and the PDF (Portu's choice). If the order is then cancelled, they show as `Cancelled` and
the order page says the purchase was cancelled because the tickets could not be emailed
and the money was refunded. The PDF endpoint answers 404 for a refunded order.

Sending switched off (`NotSent`) never triggers this: there is no email to fail.

Configuration: `Email:Enabled`, `Email:From`, `Email:FromName` ("Seatline"),
`Email:PollSeconds`, `Smtp:Host`, `Smtp:Port`, `Smtp:Username`, `Smtp:Password`,
`Smtp:UseSsl`. docker-compose: enabled, Mailpit at `mailpit:1025`, no auth. Production
(e.g. Resend SMTP) is only configuration.

### Endpoints (all signed in, owner only, 404 otherwise)

- `GET /api/tickets` → the caller's tickets with screening info (movie title, starts,
  ends, hall name), seat, status, order id; upcoming first.
- `GET /api/tickets/{id}/qr.svg` → the QR as SVG (for the web).
- `GET /api/orders/{id}/tickets.pdf` → the order's PDF (`application/pdf`), only for Paid
  orders.
- `GET /api/orders/{id}/email` → `{ to, subject, html, status, sentAt, attachmentName }`,
  where `html` has `data:` URIs for the QRs. 404 until the order is Paid.

### PDF

QuestPDF with `QuestPDF.Settings.License = LicenseType.Community`. A6-ish ticket page per
ticket in the visual identity; Archivo embedded if a TTF under the OFL is available,
otherwise QuestPDF's default font (builder's call). The API Docker image
(`aspnet:10.0-noble-chiseled-extra`) must be able to render it — the builder verifies this
in the container and changes the base image only if needed.

### Web

- Routes `/tickets` (RequireAuth, header link "My tickets") and additions to `/orders/:id`.
- Tickets list grouped by screening; QR full screen in a dialog (white background, large,
  screen kept bright where the browser allows — builder's call).
- PDF download through an authenticated fetch to a blob (the API needs the bearer token).
- Email viewer: dialog with a sandboxed `iframe srcdoc` of the returned HTML (no scripts,
  no navigation), plus the attachment link and, when status is `NotSent`, the note that
  the demo doesn't send email.
- Home lede keeps promising a QR ticket that can't be copied — now true; no change needed
  beyond checking both languages read well.

### Tests

API (real PostgreSQL):

- Paid creates one ticket per seat with the order's seats; a redelivered Paid creates no
  more; a refunded order has none; two tickets for one screening seat are refused by the
  database.
- Codes: a created code verifies to its ticket id; any changed character, another key, an
  unknown version or garbage → false.
- Paid writes exactly one outbox row in the same transaction (no row if the transaction
  rolls back); language follows the order.
- Sender: sends a due row through a fake `ISmtpSender` with the QR images and the PDF;
  failure schedules the 30 s / 2 / 5 / 10 / 15 min backoff; the 6th failure → `Failed`;
  two senders running at once send a row once; `Email:Enabled = false` → `NotSent`, nothing
  sent, never refunded.
- No email, no charge: a row that ends `Failed` cancels the tickets, frees the seats (if
  the screening hasn't started), refunds exactly once with reason `email_undeliverable`;
  a render failure that later succeeds sends normally; repeating the undeliverable event
  changes nothing.
- One end-to-end test with a real SMTP server in a container (Mailpit via Testcontainers,
  like the existing PostgreSQL container; CI runners have Docker) receiving the message
  with the PDF attachment.
- Backfill: a Paid order without tickets gets them and a `NotSent` row once; running the
  initializer again changes nothing.
- A render failure still leaves the order Paid with tickets and a `Pending` outbox row that
  the sender retries.
- Endpoints: owner-only (another user → 404), PDF starts with `%PDF`, email viewer HTML
  contains a `data:image/png` per ticket.

Web: Vitest for pure logic (grouping and ordering tickets by screening, upcoming vs past).

## Left to the builder

- File layout, names, package versions (10.x for Microsoft packages).
- Email and PDF wording and exact layout within the visual identity, in both languages.
- Whether QR images are cached.
- How the full-screen QR keeps the screen readable.
