# Block 5 — Door and box office: ticket validation and live occupancy

Status: draft for approval · 2026-12-04

## Intent

Seatline is a portfolio project. Blocks 3 and 4 sell seats and issue signed QR tickets.
Block 5 closes the loop at the cinema door: staff scan a ticket and immediately see
whether it lets the holder in, and the box office watches each screening fill up live.
What a reviewer should notice: a ticket can never be accepted twice, even when two door
staff scan it at the same moment (one atomic database operation), forged, cancelled or
other-screening tickets are refused with a clear reason, and the occupancy panel updates
by itself.

Block 5 ends when a QR can be scanned in the demo and the box office sees the person
counted as inside.

## Goals

- Door page for validators (and admins): pick the screening, scan a QR with the camera or
  type/paste the code, get an animated full-screen verdict.
- Verdicts: **Valid** (marked used now), **Already used** (with time and by whom),
  **Not valid** (forged/unknown code, cancelled ticket, or a ticket for another screening —
  saying which one).
- Atomic acceptance: of two simultaneous scans of one ticket, exactly one is Valid.
- Box office "Occupancy" tab: the day's screenings with sold / inside / still to come /
  free over 200 seats, updating live; a hall map per screening with free / sold / inside.
- Close the block-4 carry-overs: cancelled tickets refused at the door; a used ticket is
  not cancelled or refunded by "no email, no charge".

## Non-goals

- Offline validation / PWA sync (phase 3 in the project plan).
- Re-entry (a used ticket stays used), undoing a scan, manual overrides.
- Customer cancellations and refunds (phase 2, confirmed by Portu on 2026-12-03).
- Deployment (needed for scanning with a phone camera over https; not in this block).
- Multiple halls, door assignment per staff member.

## Anti-goals

- Any way for one ticket to be accepted twice.
- Accepting a ticket because its signature is valid while it is cancelled or for another
  screening.
- Exposing who is inside, or door activity, to the public seat map or to customers.

## Approaches

There was one sensible way for each part, stated to Portu on 2026-12-04 and accepted:

- **Atomic acceptance**: a single conditional `UPDATE … SET Status = 'Used' … WHERE Id = @id
  AND Status = 'Valid' AND ScreeningId = @screening RETURNING …`. Zero rows → read the
  ticket to explain why. Same principle as the seat unique index: the database decides.
  (Alternatives — app-level lock, read-then-write in a transaction — add moving parts for
  the same guarantee.)
- **Live occupancy**: reuse the existing SignalR hub. (Polling every few seconds or a
  second channel add load or code for nothing.)
- **Camera scanning**: a maintained in-browser QR reader library; the project plan named
  `html5-qrcode` — the plan step checks it is still maintained and picks an equivalent
  maintained library if not (builder's call, reported in the plan).

Camera constraint (told to Portu): browsers only allow the camera on secure pages
(`https`, or `localhost` on the same machine). Locally, scanning works with the laptop
webcam showing the QR on a phone; scanning with a phone needs the deployed https demo.
The manual code field is the fallback everywhere.

## What staff see (agreed with Portu)

### Door (`/door`, roles validator and admin, mobile first)

```
The Glass Orchard · 21:00 · Hall 1        84 / 132 inside
┌──────────── camera ────────────┐
│                                 │
└─────────────────────────────────┘
or type the code: [__________]  Check
```

- First the screening: today's screenings in Hall 1 (Madrid time), the next one to start
  preselected; staff can change it.
- Camera view with the manual field below. The counter shows inside / sold for the chosen
  screening and updates live.
- Each read shows a big full-screen verdict for a few seconds, then returns to scanning:
  - **Valid** — row and seat; green circle fills and the ticket "tears" like a paper stub.
  - **Already used** — at what time and by whom (display name of the staff member);
    amber with a short knock.
  - **Not valid** — reason: forged/unknown code, cancelled ticket, or "This ticket is for
    *The Glass Orchard*, today at 21:00"; red with a horizontal shake, and the phone
    vibrates (`navigator.vibrate`) where supported.
  - With "reduce motion" only the colours change.
- The same code read twice in a row by the camera within ~3 s is ignored on the client
  (camera libraries fire repeatedly); the server stays the source of truth.

### Box office — "Occupancy" tab (`/admin/occupancy`, admin)

- Day pills like the Screenings tab. For each screening: time, movie, and a bar over 200
  seats split into inside, sold-not-yet-inside, free (held seats count as free here), with
  numbers. Updates live when someone buys, is refunded, or enters.
- Clicking a screening opens its hall map (the existing seat-map drawing) with three
  states: free, sold, inside.

All new text in English and Spanish.

## Design

### Validation endpoint

`POST /api/door/validate` (policy `Door`: validator or admin), body
`{ screeningId, code }`, rate-limited per user (generous, e.g. 120/min).

1. `TicketCodes.TryVerify(code)` fails → `NotValid` reason `forged`.
2. Atomic accept: `UPDATE "Tickets" SET "Status"='Used', "UsedAt"=now,
   "UsedByUserId"=@staff WHERE "Id"=@id AND "Status"='Valid' AND "ScreeningId"=@screening
   RETURNING …` (EF `ExecuteUpdate` or raw SQL — builder's call). One row → `Valid`.
3. Zero rows → load the ticket (with screening, movie, staff display name):
   - not found → `NotValid` `unknown`;
   - `Cancelled` → `NotValid` `cancelled`;
   - other screening → `NotValid` `other_screening` with that screening's movie title and
     start (checked before "already used", so a used ticket of another screening says
     "other screening");
   - `Used` → `AlreadyUsed` with `usedAt` and `usedBy` (display name).
4. A Valid result notifies the occupancy channel (after commit).

Response: `{ result: "Valid" | "AlreadyUsed" | "NotValid", reason?: "forged" | "unknown" |
"cancelled" | "other_screening", ticket?: { row, number }, usedAt?, usedBy?,
otherScreening?: { movieTitle, startsAt } }`. Always 200 for a verdict; 400 for a
malformed body; 404 if the screening doesn't exist.

No time window in this block: a valid ticket of the chosen screening is accepted at any
time (the door picks the screening; refusing early arrivals is a later policy).

### Door screenings and counters

- `GET /api/door/screenings?date=yyyy-MM-dd` (Door policy) → the day's scheduled
  screenings with movie title, start/end, hall name, `sold` (Valid + Used tickets),
  `inside` (Used tickets). Default date: today in `Screenings:TimeZone`.
- Replace the placeholder `GET /api/door/status` and `GET /api/admin/overview` (block-1
  role checks) with these real endpoints; keep or adapt the role tests accordingly.

### Occupancy endpoints

- `GET /api/admin/occupancy?date=yyyy-MM-dd` (Admin) → per screening: `sold`, `inside`,
  `held` (live holds), `capacity` (200).
- `GET /api/admin/screenings/{id}/occupancy-map` (Admin) → every seat with
  `free | sold | inside` (an `inside` seat is one whose ticket is Used).

### Live updates for staff

- New staff-only hub methods on the existing `SeatsHub`: `WatchOccupancy(screeningId)` /
  `UnwatchOccupancy(screeningId)` with `[Authorize(Policy = Door)]`, group
  `occupancy:{screeningId}`. Message `OccupancyChanged { screeningId }`; clients re-fetch
  the counters/map. The public `screening:{id}` group and `SeatsChanged` stay unchanged —
  door activity never reaches it.
- Authenticated hub connections: the web passes the access token
  (`accessTokenFactory`); the API's JWT bearer reads `access_token` from the query string
  for `/hubs/seats` only.
- `OccupancyChanged` is sent after: a ticket accepted at the door, a Paid order (tickets
  issued), an `email_undeliverable` cancellation, and seats released — i.e. wherever ticket
  or sold counts change (hook next to the existing seat-change notifications).

### Block-4 carry-over: used tickets and "no email, no charge"

`CancelUndeliverableAsync` currently cancels all non-cancelled tickets. New rule (my call,
told to Portu): if any ticket of the order is `Used`, the order is not cancelled or
refunded — the customer was let in; the outbox row stays `Failed` and an error is logged
for staff. Otherwise unchanged.

Race with a scan (my call): the scan takes no order lock, so the cancel must not rely on a
read-then-write. Inside the existing order-locked transaction the cancel updates only
`Valid` tickets (`WHERE "Status" = 'Valid'`), then checks whether any ticket of the order
is `Used`; if so it rolls back and leaves the order Paid. A scan that commits first makes
the cancel back off; a scan that comes after the cancel commits finds the ticket
`Cancelled` and gets "Not valid — cancelled". Either way nobody is let in and refunded.

### Web

- `/door` (RequireAuth roles validator, admin; header link "Door" for those roles), lazy.
- Camera: start only after the user taps "Start camera" (permission prompt on demand),
  rear camera on phones, stop when leaving the page or the tab is hidden. Clear message
  when the camera is unavailable (no permission, not a secure page) pointing to the manual
  field.
- Verdict overlay component with the three animations (CSS keyframes in the visual
  identity; reduced motion respected) and vibration patterns.
- `/admin/occupancy` tab in the box office; hall map reuses the seat-map drawing with a
  read-only "staff" colouring.
- Vitest for pure logic: verdict mapping to copy, duplicate-read suppression, choosing the
  default screening of the day, occupancy bar segments.

### Tests

API (real PostgreSQL):

- Valid ticket of the chosen screening → Valid; ticket now Used with time and staff.
- Second scan → AlreadyUsed with time and staff name.
- 20 parallel scans of one ticket → exactly one Valid, 19 AlreadyUsed.
- Forged code, tampered code, unknown id (validly signed for a random id) → NotValid
  forged/unknown.
- Cancelled ticket → NotValid cancelled; ticket of another screening → NotValid
  other_screening with that screening's title/start (also when that ticket is already used).
- Customer role → 403; anonymous → 401.
- Door screenings and admin occupancy counts (sold, inside, held) for a day.
- Occupancy map states.
- Staff hub: a validator watching occupancy receives `OccupancyChanged` after a scan and
  after a purchase; an anonymous connection calling `WatchOccupancy` is refused.
- Undeliverable email for an order with a used ticket → no cancel, no refund; a scan racing
  the cancel ends either admitted-and-not-refunded or refused-as-cancelled, never both.

Web: Vitest as above; lint, format, build. Browser check: scan a QR shown on a phone with
the laptop webcam (or paste the code), see the three verdicts, watch the occupancy tab move.

## Left to the builder

- Library for reading QR codes (maintained; reported in the plan).
- Exact animation timings and vibration patterns, within the visual identity.
- How long the verdict stays on screen (≈2–3 s) and whether a tap dismisses it early.
- Rate-limit numbers.
