# ADR 0005: Door validation: one conditional update, a staff-only live group, used tickets never refunded

- **Status:** Accepted
- **Date:** 2026-12-04

## Context

At the door, a guest's QR must admit exactly one person, even when two staff phones scan the same code at the same
moment (a screenshot passed to a friend is the realistic attack). Three further needs shape the design:

- Staff want a **live count of who is inside** per screening, while the public seat map must learn nothing about door
  activity.
- A ticket that was used must never be refunded by a background process: ADR 0004's "no email, no charge" cancels
  tickets and returns money.
- The door runs on phones, where the camera needs a secure context and the QR reader must work on browsers without a
  native `BarcodeDetector`.

## Decision

**Accept a ticket with a single conditional UPDATE, explain failures with a follow-up read, publish occupancy to a
staff-only SignalR group, and make the cancel path refuse orders with a used ticket.**

1. **Atomic acceptance.** `UPDATE "Tickets" SET "Status"='Used', "UsedAt"=now, "UsedByUserId"=@staff WHERE "Id"=@id AND
   "Status"='Valid' AND "ScreeningId"=@screening`. One affected row means accepted. The database serialises concurrent
   updates of the same row: the second one re-evaluates the condition, finds `Used` and changes nothing. No other path
   marks a ticket used. *(No longer true since block 13: see the addendum of 2026-12-26.)*
2. **Zero rows are explained by a read**, in this order: unknown ticket, `Cancelled`, other screening, already used.
   Forged codes (bad signature) are rejected before any ticket lookup; the one query that runs first checks that the
   chosen screening exists and is scheduled. Verdicts are `Valid`, `AlreadyUsed`, `NotValid` (reasons `forged`,
   `unknown`, `cancelled`, `other_screening`, `not_open_yet`); the other-screening answer names the ticket's real
   screening so staff can redirect the guest.
   **The door opens 45 minutes before the start** (`Screenings:DoorOpensMinutesBefore`). Before then nothing is
   accepted: the update is skipped, and a good ticket of this screening gets `not_open_yet` with `opensAt` and stays
   valid (the other reasons still come first). The door's screening list carries `opensAt` too, so the page says from
   when it can scan.
3. **Staff-only occupancy group.** The existing hub gains `WatchOccupancy` / `UnwatchOccupancy`, both
   `[Authorize(Policy = Door)]`, joining group `occupancy:{screeningId}`. After every committed change to a
   screening's counts the API sends `OccupancyChanged { screeningId }` to that group only: a successful accept, an
   order marked Paid, the "no email, no charge" cancel, hold and seat changes, holds removed by the sweeper, and an
   administrator cancelling the screening. The public `screening:{id}` group never receives door activity. Clients
   refetch the numbers; the message carries no counts. Notifications are best effort and never fail the change.
4. **JWT for WebSockets.** Browsers cannot set headers on a WebSocket, so the hub accepts `access_token` in the query
   string, and only for the path `/hubs/seats`; every REST endpoint still requires the header.
5. **Used tickets are never refunded.** The "no email, no charge" cancel updates only `Valid` tickets, inside the order
   lock, and rolls back if any ticket of the order is `Used`. The sweep skips such orders. A guest who is already
   inside keeps their purchase.
6. **Occupancy numbers.** Hall capacity is 200. `sold` = `Valid` + `Used` tickets, `inside` = `Used` tickets, `held` =
   live holds.
7. **QR reading with `barcode-detector`.** It uses the browser's native `BarcodeDetector` where present and zxing-wasm
   otherwise, with the wasm served from our own assets. The camera starts only on a tap, stops when leaving the page
   or hiding the tab, and repeated reads of one code within 3 seconds are ignored. A manual code field always works.
8. **Errors and limits.** Every verdict is a 200. `POST /api/door/validate` answers 404 for an unknown or cancelled
   screening and 400 for a malformed body (missing screening id or code). It is rate-limited per signed-in user,
   `RateLimiting:DoorRequestsPerMinute` (default 120 per minute), so a camera stuck on one code cannot flood the API.
   After a 429 the door keeps ignoring the code still in view; after a network error or a 5xx it lets the same code
   be retried at once.

## Alternatives considered

| Option | Why not |
|---|---|
| **Read the ticket, check status, then update it** | A race: two scans both read `Valid` and both admit. Needs a lock or serializable isolation to be safe. |
| **Row lock (`SELECT ... FOR UPDATE`) then update** | Correct, but holds a lock across a round trip and gives no benefit over a conditional update that is atomic by itself. |
| **Optimistic concurrency token on tickets** | Works, but turns the losing scan into an exception to catch; the conditional update expresses the same rule in one statement and returns the answer as a row count. |
| **Broadcast door activity to the public group** | Would leak how many people are inside to anyone watching the seat map. |
| **Poll the occupancy endpoint** | Simpler, but slow to feel live and wasteful with several staff watching; the hub already exists. |
| **Refund used tickets when an email fails** | A guest who has seen the film would be refunded; the used state must win. |
| **`html5-qrcode`** | Unmaintained (last release 2023). `barcode-detector` is a small polyfill of a web standard. |

## Consequences

- Two scans of one code resolve in the database: one `Valid`, the rest `AlreadyUsed`. There is no "undo" in this block;
  a mistaken accept needs an administrator.
- The follow-up read that explains a failure is not atomic with the update. A ticket cancelled between the two could be
  reported as already used or cancelled; both are rejections, so nobody is wrongly admitted.
- Occupancy is eventually consistent by one refetch after each event; a missed message is corrected on the next event or
  on reconnect.
- The camera works on `https` or `localhost` only; phones need the deployed https demo.
- Changing `Tickets:SigningKey` still invalidates every issued QR (ADR 0004).

## How the tests prove it

Real PostgreSQL (Testcontainers):

- A valid code is accepted once and records `UsedAt` and the staff user; a second scan is `AlreadyUsed`.
- **20 parallel scans of one code produce exactly one `Valid`** and nineteen `AlreadyUsed`.
- Forged, unknown, cancelled and other-screening codes are `NotValid` with the right reason, and none of them changes a
  ticket; the other-screening answer names the real screening.
- An order with a `Used` ticket is not cancelled or refunded by the undeliverable-email path, and the sweep skips it; a
  mixed order rolls back untouched.
- Door endpoints need validator or admin (customers get 403), occupancy endpoints need admin, and the hub refuses
  `WatchOccupancy` from customers and anonymous users.
- Unknown or cancelled screenings answer 404; a body without the screening id or the code answers 400.
- An accepted scan notifies `occupancy:{id}` watchers and never the public group; so do a purchase and an administrator
  cancelling the screening, and the Paid step notifies even when it changes no hold.
- Web unit tests (Vitest) cover the door's duplicate-read filter, the default screening choice, the Madrid day the door
  list follows, the mapping of each verdict to its copy and colour, the hub's token factory, and the occupancy
  helpers. The verdicts, the camera and the live tab were checked by hand in the browser.

## Addendum (2026-12-10, block 8)

Decision 5 still holds for customer cancels and for "no email, no charge": neither touches an order with a `Used`
ticket. The one exception is a screening the box office cancels: every buyer is refunded in full, `Used` tickets
included.

## Addendum (2026-12-26, block 13)

The door also works without a connection, so decision 1 has an exception. `POST /api/door/validate` still accepts with
the single conditional UPDATE, but there is now a **second path that marks a ticket used**: `POST
/api/door/offline-scans` receives the admissions a phone made on its own, when it has a connection again.

- **It locks the ticket's row** (`SELECT ... FOR UPDATE`, one short transaction per scan). The conditional update was
  enough to accept or refuse. Here the guest is already inside, so a real ticket of that screening is never refused: it is marked used or, if
  it was already used or cancelled, the scan is stored as a conflict with its line in the activity log. The ticket must
  not change between reading it and writing one or the other. An online check of the same ticket waits for that lock.
- **A locked ticket does not hold up the rest.** The phone gives a sending up after 30 seconds. A ticket that something
  else keeps locked is left for the end after 100 ms, waited for up to 5 seconds then, and no more once the sending has
  taken 20. A scan left without a result is sent again.
- **The scan id is looked up first,** before the status of the ticket. Every scan has an id made on the phone, and the
  online check sends it too. If an answer is lost and the scan is sent again, the ticket is `Used` by that same id, so
  the answer is the one of the first time and not a repeat. Looking at the status first would report the guest as let
  in twice. Sendings that share an id go one after the other.
- **Every phone keeps checking without a connection, and the repeats are reported afterwards.** The alternative was to
  let only one phone per screening admit without a connection. It avoids repeats between phones, but the queue comes
  back when that phone fails or the hall has two doors.
- **The limit is two phones.** Without a connection they cannot warn each other, so a copied QR can get in once through
  each. It is detected when both have sent their admissions, not prevented. "Exactly one person" holds for the checks
  the server makes; a phone always catches a repeat of its own, except in the cases listed in the
  [README](../../README.md#checking-tickets-without-a-connection).
