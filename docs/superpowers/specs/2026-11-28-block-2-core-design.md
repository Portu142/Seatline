# Block 2 — Core: movies, auditorium, screenings and seat holds

Status: draft for approval · 2026-11-28

## Intent

Seatline is a portfolio project. A reviewer spends 2–5 minutes on it and must see
that it solves a hard problem for real: **two people can never get the same seat**,
even when they click in the same millisecond. Block 2 builds the domain that problem
lives in (movies, the auditorium, screenings) and the mechanism that solves it
(seat holds), and proves it with a test that runs in CI: *50 users, 1 seat → exactly
1 wins*.

Block 2 ends when that test is green in CI and an admin can manage movies and
screenings from the web.

## Goals

- Catalog API: movies, one auditorium of 200 seats (rows A–J × 20), screenings.
- Screenings never overlap in the auditorium, enforced by the database.
- Seat holds: 1–8 seats, all or nothing, expire after 10 minutes, released by a
  background job.
- A seat map read endpoint (available / held / sold / held by me) for block 3.
- A confirm-hold operation (held → sold) used by tests now and by the Stripe webhook
  in block 3.
- Concurrency tests against real PostgreSQL: 50 users / 1 seat; 300 purchase attempts
  / 200 seats never produce more than 200 sold seats or a duplicate.
- Minimal admin web: movies (list, create, edit, delete) and screenings (list by day,
  create, cancel).
- Demo data: fictional movies and a rolling one-week programme.
- ADR 0002 and a README section explaining how double booking is prevented.

## Non-goals (later blocks)

- Public billboard and interactive seat map in the web (block 3).
- Real-time updates with SignalR (block 3).
- Payments / Stripe and a public "buy" endpoint (block 3).
- Tickets, QR, email, PDF (block 4).
- Sales and occupancy dashboard (block 5).
- Editing a screening, multiple auditoriums, poster uploads, refunds (phase 2/3).
- Deployment: only when Portu asks (no GitHub repo yet).

## Anti-goals

- Any path where the guarantee depends only on application code that "checks then
  writes". The database must be the last line of defence.
- Real movie titles or posters (copyright): demo movies are fictional.
- Exposing a way to mark seats as sold without paying.

## Approaches considered

| | Approach | Trade-off |
|---|---|---|
| **A (chosen)** | One `SeatReservations` table holding both *held* and *sold* seats, unique on (screening, seat). Holding N seats inserts N rows in one transaction. | Strongest guarantee (the database rejects the second row), easy to explain in the README. Conflicts surface as a unique-violation error that must be mapped to a clear 409. |
| B | Separate `Holds` and `Tickets` tables, each unique. | A seat held in one table and sold in the other does not collide by itself; needs extra locking across tables. More code, easier to get wrong. |
| C | Pre-create 200 seat rows per screening and flip a status with a conditional `UPDATE`. | Also robust and easy to render, but 200 rows per screening and the guarantee rests on writing that query right rather than on a constraint. |

Portu picked **A** on 2026-11-28.

## Design

### Data model (EF Core, PostgreSQL)

- **Movie** — `Id` (Guid v7), `Title` (≤ 200), `Synopsis` (≤ 2000), `DurationMinutes`
  (1–400), `AgeRating` (Spanish ratings: `TP`, `7`, `12`, `16`, `18`, stored as text),
  `PosterUrl` (optional, absolute https URL), `CreatedAt`.
- **Auditorium** — `Id`, `Name`, `Rows`, `SeatsPerRow`. Seeded by a migration:
  one auditorium, "Hall 1", 10 × 20. Read-only in the MVP.
- **Seat** — `Id`, `AuditoriumId`, `Row` (`A`–`J`), `Number` (1–20), `Kind`
  (`Standard` / `Accessible`). Seeded by the migration; accessible seats are J1, J2,
  J19, J20 *(builder's call, easy to change)*. Unique (auditorium, row, number).
- **Screening** — `Id`, `MovieId`, `AuditoriumId`, `StartsAt`, `EndsAt` (UTC
  `timestamptz`), `Price` (`numeric(6,2)`, euros), `Status` (`Scheduled` /
  `Cancelled`), `CreatedAt`. `EndsAt = StartsAt + duration + cleaning gap`
  (`Screenings:CleaningMinutes`, default 15).
  **Overlap guarantee:** PostgreSQL exclusion constraint (`btree_gist`):
  `EXCLUDE USING gist (auditorium_id WITH =, tstzrange(starts_at, ends_at) WITH &&)
  WHERE (status = 'Scheduled')`, added with raw SQL in the migration. The API also
  checks first to return a friendly message; the constraint catches races. Cancelling
  frees the slot.
- **SeatReservation** — `Id`, `ScreeningId`, `SeatId`, `UserId`, `HoldId` (groups
  the rows of one hold), `Status` (`Held` / `Sold`), `ExpiresAt` (null when sold),
  `CreatedAt`. **Unique (ScreeningId, SeatId).** Index on `ExpiresAt` for the sweeper,
  index on `HoldId`.

### Holding seats (the hard part)

`POST /api/screenings/{id}/holds` — any signed-in user. Body `{ seatIds: Guid[] }`.

Validation (400): 1–8 distinct seats (`Holds:MaxSeats`, default 8), all belonging to
the screening's auditorium. 404 if the screening does not exist; 409 if it is
cancelled or already started.

In one database transaction:

1. Delete *expired* held rows for the requested seats in this screening.
2. Delete the caller's own current hold for this screening (a new selection replaces
   the old one; a user has at most one hold per screening).
3. Insert one row per seat, status `Held`, `ExpiresAt = now + Holds:DurationMinutes`
   (default 10).
4. Commit. If PostgreSQL raises a unique violation (`23505`) on any row, roll back
   everything — nothing is held, the previous hold is kept — and return **409** with
   problem details listing which of the requested seats are taken.

Response 201: `{ holdId, screeningId, seats: [{ id, row, number }], expiresAt }`.

`DELETE /api/holds/{holdId}` — releases the caller's hold (404 if not theirs or gone).

`GET /api/screenings/{id}/seats` — public; signed-in callers also get `heldByMe`.
Returns the auditorium layout and every seat's state: `available`, `held`, `sold`
(expired holds count as available). This is what block 3's seat map will draw.

**Confirming (held → sold)** — `SeatReservationService.ConfirmHoldAsync(holdId)`, a
single `UPDATE … SET status = 'Sold', expires_at = NULL WHERE hold_id = @id AND
status = 'Held' AND expires_at > now()`; succeeds only if every row of the hold was
updated, otherwise rolls back. **Not exposed as an endpoint in block 2**; block 3's
payment webhook will call it.

**Expiry** — `ExpiredHoldsSweeper` (`BackgroundService`, `PeriodicTimer` every 60 s)
deletes held rows with `ExpiresAt < now`. Reads and step 1 above already ignore
expired rows, so the sweeper is housekeeping, not correctness. Uses `TimeProvider`.

**Rate limit** — new policy `holds`, per user, `RateLimiting:HoldRequestsPerMinute`
(default 30). Tests raise it.

### Catalog endpoints

Public:
- `GET /api/movies`, `GET /api/movies/{id}`
- `GET /api/screenings?from=&to=` (scheduled only; default today → +7 days)
- `GET /api/screenings/{id}`
- `GET /api/auditoriums` (layout)

Admin (policy `admin`):
- `POST /api/admin/movies`, `PUT /api/admin/movies/{id}`, `DELETE
  /api/admin/movies/{id}` (409 if the movie has screenings)
- `GET /api/admin/screenings?date=` — includes cancelled, with held/sold counts
- `POST /api/admin/screenings` `{ movieId, auditoriumId, startsAt, price }` —
  `startsAt` in the future, price 0.50–50.00; 409 on overlap with the clashing
  screening in the message
- `POST /api/admin/screenings/{id}/cancel` — 409 if it has sold seats (refunds are
  phase 2); deletes its holds

All errors are RFC 7807 problem details (already set up in block 1).

### Demo data

`Seed:DemoCatalog` (true in Development/compose): if there are no movies, insert ~6
fictional movies (varied durations and ratings, no poster URL; the web draws a
generated placeholder). On every startup, for each of the next 7 days that has no
screenings, create that day's programme (e.g. 16:00, 18:30, 21:00, 23:15 rotating the
movies, standard price 8.50 €, lower on Wednesday). The live demo therefore never
runs out of upcoming screenings.

### Admin web

Language: English (same as block 1). Times shown and entered in the browser's local
time (Spain), sent to the API as ISO-8601 UTC.

`/admin` becomes a small area with two tabs:

```
Box office            [ Movies ] [ Screenings ]
────────────────────────────────────────────────
Movies                                 + New movie
 ▢ The Last Usher      118 min  12   Edit  Delete
 ▢ Paper Comets         95 min  TP   Edit  Delete
```

```
Screenings   ‹ Sat 28 · Sun 29 · Mon 30 · … ›    + New screening
 16:00–18:13  The Last Usher   8.50 €   0 sold · 3 held   Cancel
 18:30–20:20  Paper Comets     8.50 €   Cancelled
```

- Movie form (dialog): title, synopsis, duration, rating, poster URL; Zod schema
  mirroring the API rules.
- Screening form: movie, date, time, price; shows the computed end time; an overlap
  409 is shown inline with the API's message.
- Cancel asks for confirmation. Loading, empty and error states on every list.
- TanStack Query for data, invalidated after mutations.

### Tests (xUnit v3 + Testcontainers, existing setup)

- Movies: CRUD, validation, customer/validator get 403, delete with screenings → 409.
- Screenings: create, overlap → 409, cancel frees the slot, cancel with sold seats →
  409; **two concurrent overlapping creations → exactly one succeeds** (exclusion
  constraint).
- Holds: limits (0, 9, duplicates, seat of another auditorium), cancelled/started
  screening, replace own hold, release, expired hold seat can be held again, seat map
  states, sweeper deletes only expired held rows (called directly).
- **Concurrency 1:** 50 distinct users hold the same seat at the same moment (a start
  barrier, `Task.WhenAll` over HTTP) → exactly one 201, 49 × 409, one row in the
  database.
- **Concurrency 2:** 300 users each try 1–4 random seats concurrently, then each
  successful hold is confirmed → sold seats ≤ 200, no seat twice, every sold seat
  belongs to exactly one hold.
- Users for the concurrency tests are created directly with `UserManager` (fast);
  rate limits are raised in the test factory.
- Web: lint, format and type-check in CI as today (Vitest arrives with block 3).

### Docs

- `docs/adr/0002-preventing-double-booking.md`: why one table with a unique
  constraint, transaction flow, expiry, what the tests prove.
- README: "How double booking is prevented" with a Mermaid sequence diagram of two
  users racing for one seat; roadmap updated.

### Git

Work on a local branch `feat/block-2-core` with Conventional Commits; merge into
`main` when the block is done. No remote and no push until Portu asks.

## Left to the builder

Folder layout inside the API, exact DTO names, demo movie names and synopses, exact
demo schedule, visual details of the admin pages within the existing style.
