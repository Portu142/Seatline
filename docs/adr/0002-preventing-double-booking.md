# ADR 0002: One reservations table with a unique index to prevent double booking

- **Status:** Accepted
- **Date:** 2026-11-28

## Context

Block 2 builds seat holds: a customer picks 1 to 8 seats, holds them for 10 minutes and (from block 3) pays.
Two people can click the same seat in the same millisecond, requests are served by several threads (and later
several instances), and holds can expire while another request is reading them.
The rule is: **a seat is held or sold at most once per screening**, and it must stay true under any interleaving.
The guarantee must live in the database, not in "check, then insert" application code that loses races.

## Decision

**Approach A: one `SeatReservations` table holds both held and sold seats, with a unique index on
`(ScreeningId, SeatId)`.** A row is `Held` (with `ExpiresAt`) or `Sold` (no expiry). Holding N seats inserts N rows
in one transaction. If PostgreSQL raises a unique violation (`23505`), the whole transaction rolls back and the API
answers `409` with the list of taken seats (`takenSeatIds`). The second inserter always loses, whatever the timing.

Flow of `HoldAsync` (one transaction per attempt):

1. Take transaction-scoped advisory locks (`pg_advisory_xact_lock`) in a **fixed order**: first one per
   (user, screening), then one per seat, sorted ascending. A fixed order means lock waits can never form a cycle, so
   concurrent hold changes queue up instead of deadlocking. The locks are only about ordering; they are not what
   makes the booking safe.
2. Lock the screening row `FOR SHARE` and re-check that it is still `Scheduled` and not started (otherwise `409`).
   Holds never block each other on a share lock; it only makes a hold and a cancellation take turns.
3. Delete every *expired* hold that touches a requested seat, as a whole (deleting only some rows of a hold would let
   a racing confirmation sell the rest of it). Expired rows would otherwise keep occupying the unique index.
4. Delete the caller's previous hold on this screening (a new selection replaces the old one).
5. Insert the new rows and commit. On `23505`, roll back everything, so the caller keeps their previous hold.
6. As a safety net, deadlock (`40P01`) and serialization (`40001`) errors are retried, up to 3 attempts in total.
   A retry is a fresh all-or-nothing transaction checked by the same index, so it can never double-book.

The full lock order is: advisory locks (owner, then seats) → screening row (`FOR SHARE`) → reservation rows.

Cancelling a screening (`POST /api/admin/screenings/{id}/cancel`) first locks the screening row `FOR UPDATE`, then
deletes its `Held` rows and refuses with `409` if anything is `Sold`. Because a hold re-checks the status under the
share lock, a hold racing a cancel either commits first (and the cancel deletes it) or waits and is refused: no
`Held` row survives on a cancelled screening. Cancel takes no advisory locks, so it cannot form a cycle with holds.

`ConfirmHoldAsync` turns a whole, unexpired hold into `Sold` in one `UPDATE`, and only while its screening is still
`Scheduled`; if any row is missing or expired, or the screening was cancelled, it sells nothing. It is **not exposed
as an endpoint**: nobody can mark seats as sold without paying. Block 3's payment webhook will call it.

`ExpiredHoldsSweeper` (a `BackgroundService`, every 60 s) deletes expired `Held` rows. It is housekeeping:
reads and `HoldAsync` already ignore expired rows, so correctness never depends on it running.

Screenings use the same philosophy: a PostgreSQL **exclusion constraint** `EX_Screenings_NoOverlap`
(`btree_gist`, `tstzrange(StartsAt, EndsAt)`, only for `Scheduled` screenings) stops two screenings from overlapping
in the hall. `EndsAt` includes a 15-minute cleaning gap. The API checks first to give a friendly message; the
constraint settles races.

## Alternatives considered

| Option | Why not |
|---|---|
| **B. Separate `Holds` and `Tickets` tables**, each unique | A seat held in one table and sold in the other does not collide by itself, so it needs extra cross-table locking. More code and easier to get wrong. |
| **C. Pre-create 200 seat rows per screening and flip a status with a conditional `UPDATE`** | Also robust, but 200 rows per screening, and the guarantee rests on writing that query correctly instead of on a constraint the database always enforces. |
| Application-level check ("is it free?") before insert | Loses races: both requests see "free". Rejected as the only defence; the unique index is mandatory. |
| `SERIALIZABLE` transactions only | Correct, but surfaces as retry storms under contention and hides the rule inside isolation semantics instead of a visible constraint. |

## Consequences

- The guarantee is a schema property and survives bugs, new endpoints and multiple API instances.
- Conflicts surface as a unique violation that must be translated to a clear `409` (done in `SeatReservationService`).
- Advisory locks add a little coordination cost but remove deadlocks; they are scoped to the transaction.
- Holds do not need to be swept to be correct, so a stopped sweeper only leaves garbage rows.
- Refunds, editing screenings and several halls are out of scope for now.

## How the tests prove it

All run against real PostgreSQL (Testcontainers) over HTTP:

- `ConcurrencyTests`: **50 users race for one seat** (start barrier + `Task.WhenAll`): exactly one `201`, 49 `409`,
  one row in the table. **300 buyers** each try 1 to 4 random seats and confirm their holds: at most 200 seats sold,
  no seat twice, every sold seat belongs to exactly one hold.
- `HoldTests`: limits (0, 9, duplicates, foreign seats), cancelled and started screenings, replacing and releasing a
  hold, expired holds becoming holdable again, seat map states, racing seat changes (the deadlock-prone case the
  lock order exists for), holds racing a cancellation (none survive it), and a hold left on a cancelled screening
  that cannot be confirmed.
- `SweeperTests`: the sweeper deletes expired holds and leaves live holds and sold seats alone.
- `ScreeningTests`: concurrent overlapping creations: exactly one succeeds (exclusion constraint).
