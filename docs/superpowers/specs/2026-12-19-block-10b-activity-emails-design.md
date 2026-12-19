# Block 10b: activity log and failed emails

Date: 19/12/2026. Part of block 10 (admin panel): 10a Overview (done), **10b activity log and failed emails**, 10c
editing screenings, 10d users and roles.

## Intent

A cinema manager should be able to answer two questions from the panel without asking anyone:

- **"Who did that?"** Who created, changed or cancelled a film, a screening, a tariff, a coupon or an order, and when.
- **"Who didn't get their email?"** Which customers' emails could not be delivered, what happened to their order, and,
  for a cancellation notice, send it again.

The project is a portfolio piece: the panel should read like a real cinema's back office. The log must always be true:
a line exists exactly when the thing it describes happened.

## What exists today

- No record is kept of who changed what. Admin actions write straight to the database from their controllers
  (`AdminMoviesController`, `AdminScreeningsController`, `AdminTicketTypesController`, `AdminCouponsController`,
  `AdminOrdersController`, `CounterSalesController`), some inside an explicit transaction.
- Emails go through the transactional outbox (`OutgoingEmail`, ADR 0004). Statuses: `Pending`, `Sent`, `Failed`,
  `NotSent`, `Withdrawn`. Kinds: `Confirmation`, `Cancellation`. Six attempts (`EmailRetry`), then `Failed`.
- A failed **confirmation** already has an automatic consequence: "no email, no charge" cancels the order and refunds
  it (`IEmailUndeliverableHandler`, implemented by `PaymentEventHandler`; the sweeper in `OrderLifecycle` repeats the
  call as a backstop).
- A failed **cancellation notice** has no consequence: the customer is refunded but never told.
- The in-app email viewer (`GET /api/orders/{id}/email`) serves only the caller's own confirmation.
- The demo has no failed emails (Mailpit accepts everything).
- Admin tabs today: Overview, Sell, Movies, Screenings, Occupancy, Sales, Orders, Tariffs, Coupons. Staff accounts have
  a `DisplayName`. Roles: `customer`, `admin` (box office), `validator` (door).

## Goals

1. An **Activity** tab listing staff and system actions, newest first, each as one readable sentence in the reader's
   language, with when and who, filterable by person, kind of action and dates.
2. Edits show what changed: each changed field with its value before and after.
3. An **Emails** tab listing emails that failed and emails still being retried, with what happened to the order, a way
   to read the email, and a **Retry** button for failed cancellation notices.
4. The demo shows both tabs with content that matches its own data.

## Non-goals

- Resending a confirmation. When a confirmation is `Failed` the order is already refunded and its tickets are void.
- Changing an email's recipient address.
- Recording customer actions (purchases, customer cancels), door scans, logins, the sweeper's repairs or the seeder's
  own work as such.
- Exporting the log, undoing from it, editing or deleting entries.
- Notifying anyone (email, push) about failures.
- An activity view per order or per film (the log is one list with filters).

## Anti-goals (a failure even if it works)

- A line for something that did not happen, or a missing line for something that did. The log is written in the same
  database transaction as the change it describes: both commit or neither does.
- Invented demo activity. Every seeded entry corresponds to a real seeded row (the "filler activity feed" pattern is
  the thing to avoid).
- Log text frozen in one language. Entries store data; the web writes the sentence in Spanish or English.
- A retry that sends the same notice twice, or a retry of a confirmation.
- Door staff or customers able to read the log or the email list.

## Approaches considered

**A. Each action writes its own entry, in the same transaction as the change (chosen by Portu).**
Every admin action adds one `ActivityEntry` before its `SaveChanges`/commit. The entry carries the data the sentence
needs (counts, amounts, before/after). Exact and readable; the cost is touching about 20 actions one by one, and a
future action that forgets its entry is missing from the log (mitigated by a test per action).

**B. Automatic capture of every database change (EF `SaveChangesInterceptor`).**
Captures everything without touching actions, but sees rows and columns, not intent: "Screening.Status: Scheduled →
Cancelled" plus one line per refunded order, background services and customer purchases included. Turning that into
sentences costs more than writing them. Rejected.

**C. Actions publish a "something happened" event and a separate component writes the log.**
Tidier for growth, but a new moving part, and an event handled after the commit can be lost if the API stops in
between. Not worth it for one instance. Rejected.

## Design

### The activity entry (API)

New table, written only by the actions below, never updated or deleted.

| Field | Meaning |
|---|---|
| `Id` | Guid |
| `At` | `DateTimeOffset`, when the action committed (the request's clock) |
| `ActorId` | Staff user id; **null for the system** ("no email, no charge") |
| `ActorName` | The actor's `DisplayName` at the time (snapshot, so a later rename or removal does not change history); empty for the system |
| `Action` | A stable code, e.g. `screening.cancelled` (list below) |
| `SubjectId` | Id of the film, screening, tariff, coupon or order acted on |
| `SubjectLabel` | A snapshot of how to name the subject at the time, e.g. the film title, or film title plus screening start, or order code |
| `Data` | JSON with the action's details: `changes` (list of `{field, before, after}`) for edits, and counts/amounts for the rest |

Indexes for the list: `At` descending, and `(ActorId, At)`.

A small helper (e.g. `ActivityLog.Add(db, user, action, subject, data)`) builds the entry from the current user's
claims and adds it to the same `DbContext`, so it commits with the action's own `SaveChanges` or transaction.

### What is recorded

| Action code | When | Data |
|---|---|---|
| `movie.created` | Admin creates a film | title |
| `movie.updated` | Admin saves a film and at least one field changed | `changes` |
| `movie.deleted` | Admin deletes a film | title |
| `screening.created` | Admin creates a screening | film, start, hall |
| `screening.cancelled` | Admin cancels a screening | orders cancelled, total to refund |
| `tariff.created` / `tariff.updated` | Ticket type created / saved with changes | name; `changes` |
| `tariff.activated` / `tariff.deactivated` | Ticket type switched | name |
| `coupon.created` / `coupon.updated` | Coupon created / saved with changes | code; `changes` |
| `coupon.activated` / `coupon.deactivated` | Coupon switched | code |
| `order.cancelled` | Box office cancels a whole order or some of its seats | order code, seats cancelled, amount refunded, whole or partial |
| `counter.sold` | Box office completes a counter sale | order code, seats, amount, cash or card |
| `order.auto_cancelled` | "No email, no charge" cancels an order (actor: system) | order code, amount refunded |
| `email.retried` | Admin retries a failed cancellation notice | order code, recipient |

Rules:

- A save that changes nothing writes no entry.
- In `changes`, simple fields show both values (title, duration, rating, price, dates, limits). Long or binary fields
  (synopsis, poster) are listed as changed without values.
- Money is stored in euros as numbers; dates as ISO instants. The web formats both in the reader's language and in
  cinema time (the configured time zone, Europe/Madrid).
- `order.auto_cancelled` is written by the "no email, no charge" handler in the transaction that cancels the order,
  once per order (the handler is idempotent and the sweeper may call it again; a second call that changes nothing
  writes nothing).
- A screening cancel writes one entry for the screening, not one per refunded order.

### Where the order entries are written (builder check, settled by Claude)

- **Box office cancel (`order.cancelled`).** The cancel runs through `PaymentEventHandler.CancelByBoxOfficeAsync` →
  `CancelPaidAsync`, which is shared with the customer cancel, the screening cascade and "no email, no charge". The
  entry is written **inside `CancelPaidAsync`'s transaction**, only for the box office reason; the acting staff member
  is passed down from the controller (a new optional actor parameter on that path). The amount is the one committed in
  the refund record in that transaction; the gateway refund that follows may still be in progress, so the sentence
  says "refund of 24,00 €", not that the money has arrived.
- **No email, no charge (`order.auto_cancelled`).** Written inside the same `CancelPaidAsync` transaction, only for
  the `EmailUndeliverable` reason and only when that call actually moves the order out of `Paid`. The handler's
  existing early returns (not Paid, counter order) write nothing, so repeated calls from the sweeper write one entry.
- **Customer cancels and the screening cascade write no order entries.**
- **Screening cancel (`screening.cancelled`).** Written in the transaction that sets the screening `Cancelled`. Its
  numbers are a snapshot at that moment: how many Paid orders (online and counter) will be cancelled and the total to
  refund. The refunds happen afterwards in the background, so the sentence says "34 orders to refund, 412,50 €". A
  repeated cancel of an already cancelled screening (today a no-op 200) writes nothing.
- **Counter sale (`counter.sold`)** in the sale's own transaction.

### Activity tab (web)

- New tab **Actividad / Activity**, admin only, placed after Orders.
- `GET /api/admin/activity?from&to&actor&category&before` returns up to 50 entries newest first, plus a cursor for
  "Load more" (keyset on `At`, `Id`). `from`/`to` are cinema days, inclusive, like the Overview. Default: the last 30
  days.
- Filters:
  - **Person**: the staff who appear in the log in the range, plus "System".
  - **Kind**: Films, Screenings, Tariffs, Coupons, Orders and sales, Emails (each maps to a set of action codes).
  - **Dates**: from and to.
- Each row: time (cinema time), who, and a sentence, e.g. "Daniel Ruiz cancelled the 20/12 20:00 screening of Dune:
  34 orders refunded, 412,50 €". Edits expand to show each changed field "before → after".
- The order code in a row links to the Orders tab searched by that code. Other subjects are plain text.
- States: loading skeleton rows, error with retry, empty state that says what the log records and that it starts
  when staff act, and "no results for these filters" with a way to clear them.
- Phone (375 px): rows stack (time and person on one line, sentence below); filters fold into one control.

### Emails tab (web)

- New tab **Correos / Emails**, admin only, after Activity. The tab label shows the number of failed cancellation
  notices waiting for a retry when it is above zero.
- `GET /api/admin/emails` returns, newest first, every `Failed` email and every `Pending` email with at least one
  failed attempt ("retrying"). Sent, NotSent and Withdrawn emails are not listed.
- Each row: when it was written, recipient, kind (Confirmation / Cancellation notice), order code (linked like in
  Activity), attempts ("3 of 6"), next attempt time for retrying ones, the last error (shortened, full text on demand),
  and what happened:
  - failed confirmation: "Order cancelled and refunded";
  - failed cancellation notice: "The customer was refunded but has not been told";
  - retrying: "Retrying, next attempt at 18:42".
- "What happened" comes from the order's real state, not from the email alone: a failed confirmation whose order is
  `Refunding`/`Refunded`/`Cancelled` says "Order cancelled and refunded"; one whose order is still `Paid` (a counter
  sale, or a ticket already used at the door, which "no email, no charge" skips) says "Order kept: the customer has the
  tickets but not the email".
- The list is paged like Activity (50, "Load more").
- **View email** opens the stored email in the existing viewer dialog through a new admin endpoint
  (`GET /api/admin/emails/{id}`) that serves any outbox row's rendered email (QR placeholders replaced, as the
  customer viewer does). A row whose body was never rendered says so instead.
- **Retry** appears only on a failed cancellation notice.
  `POST /api/admin/emails/{id}/retry` sets the row back to `Pending` with `Attempts = 0`, `NextAttemptAt = now`,
  `LeaseUntil = null`, and writes `email.retried`, in one transaction, only if the row is still a `Failed`
  cancellation (conditional update). Otherwise 409: `email_not_failed` (already retried or changed) or
  `not_a_cancellation`. The retry does not check the refund again: it only resends the notice. A row whose body is
  null is rendered by the sender as any `Pending` row is today. If email sending is switched off (`Email:Enabled=false`) the API answers 409
  `email_disabled` and the button explains that this installation does not send email.
- After a retry the row moves to "retrying" and then leaves the list once sent; if it fails six more times it is
  `Failed` again and can be retried again.
- States as in Activity; empty state: "No email has failed" with one line on what this tab would show.

### Demo data

- **Failed emails** (seeded once, idempotent):
  1. A past customer order whose confirmation is `Failed` after 6 attempts with a realistic SMTP error (e.g.
     "550 5.1.1 Mailbox unavailable"), the order cancelled and refunded exactly as "no email, no charge" leaves it
     (tickets cancelled, refund record, seats free), with its `order.auto_cancelled` entry by the system.
  2. A failed cancellation notice for one of the already seeded customer-cancelled orders, so Retry can be tried; in
     docker-compose Mailpit accepts the retry and the row disappears from the list.
- **Activity**: entries for the seeded rows of the last 14 days that correspond to recorded actions (counter sales,
  box office cancels, cancelled screenings, the auto-cancelled order above), attributed to the seeded admin
  `Daniel Ruiz` at the row's own time, plus `created` entries for the seeded tariffs and coupons at seeding time.
  Nothing without a matching row, and no seeded edits (no row could prove one). Seeded counter sales and box office
  cancels are attributed to the seeded admin, who is the seller stored on them. Seeding runs with the rest of the demo seeding (the history part in the
  background service of 10a) and must keep fresh-database startup near today's ~4 s.
- The test host keeps demo seeding off, so tests start with an empty log.

### Access

Both tabs and every endpoint use the existing `Admin` policy. Door staff (`validator`) and customers get 403/404 as
for the other admin endpoints (`RoleAccessTests` extended).

## Constraints

- .NET 10, EF Core + Npgsql: one migration for the new table. No new NuGet or npm dependencies.
- React 19, TanStack Query, Tailwind tokens already in use; i18n strings in Spanish and English; existing admin page
  patterns (`adminTestKit` tests, no testing-library).
- Every recorded action has an API test that it writes exactly one entry with the right code, actor and data, and that
  a failed action writes none.
- The README gets an "Activity log and emails" section and the roadmap line for 10b.
- e2e: one spec that performs a recorded action as the admin (e.g. creates a coupon), finds it in Activity, and checks
  the Emails tab's empty state (the e2e stack has no demo seeding).

## Left to the builder

- Exact JSON shape of `Data`, as long as the web can write every sentence and change list from it.
- Exact sentence wording in both languages, following the tone of the existing admin pages.
- Where the activity helper lives and how the actor is read from the request.
- How the Emails tab count is fetched (with the list or a light count endpoint); it refreshes when the panel is
  reopened or the tab regains focus, with no polling.
- The Person filter lists the distinct actors found in the log for the chosen range, with their snapshot names.
- How seeded activity is generated, within the "matches a real row" rule.
