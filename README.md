# Seatline

[![CI](https://github.com/Portu142/seatline/actions/workflows/ci.yml/badge.svg)](https://github.com/Portu142/seatline/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

**Cinema ticketing for a 200-seat hall.** Pick your seat on a live seat map, pay, and walk in with a QR ticket
that can't be forged or used twice.

> 🚧 **Work in progress.** Target: deployed MVP on **23 Dec 2026**. This README grows with every release.

## The two hard problems

1. **Two people can never buy the same seat**, even if they click at the same millisecond.
   See [how it is prevented](#how-double-booking-is-prevented) below.
2. **Tickets can't be faked or reused.** Each QR carries an HMAC signature (live since block 4), and validation at the
   door marks the ticket as used in a single atomic update (block 5). See [Door validation and occupancy](#door-validation-and-occupancy).

## How double booking is prevented

One table, `SeatReservations`, stores every held and sold seat, with a **unique index on `(ScreeningId, SeatId)`**.
That index is the guarantee: whoever inserts second loses, no matter how the requests interleave. The API never
"checks, then inserts".

```mermaid
sequenceDiagram
    autonumber
    actor Ana
    actor Ben
    participant API as Seatline API
    participant DB as PostgreSQL

    Ana->>API: POST /api/screenings/{id}/holds {E10}
    Ben->>API: POST /api/screenings/{id}/holds {E10}
    API->>DB: Ana: BEGIN, advisory locks (fixed order), INSERT (screening, E10)
    API->>DB: Ben: BEGIN, advisory locks (fixed order)
    Note over DB: Ben waits for Ana's lock
    DB-->>API: Ana: COMMIT, E10 held
    API-->>Ana: 201 Created, expires in 10 min
    DB-->>API: Ben: INSERT (screening, E10) violates the unique index (23505)
    API->>DB: Ben: ROLLBACK
    API-->>Ben: 409 Conflict, takenSeatIds: [E10]
```

- Holds are **all-or-nothing** (1 to 8 seats) in a single transaction and last **10 minutes**. Expired holds are
  ignored by every read and cleared on demand; a sweeper also deletes them every 60 s (housekeeping, not correctness).
- Advisory locks taken in a **fixed order** only make contenders queue instead of deadlocking.
- Cancelling a screening locks its row first; holds re-check the status under a share lock, so no hold survives a
  cancellation, and a hold on a cancelled screening can never be confirmed as sold.
- Two screenings can never overlap in the hall: a PostgreSQL **exclusion constraint** (`btree_gist`) enforces it.
- Proven by tests on real PostgreSQL: **50 users racing for one seat produce exactly one winner**, and **300 buyers
  for 200 seats never sell more than 200 seats or the same seat twice**.

Full reasoning, alternatives and test list: [ADR 0002](docs/adr/0002-preventing-double-booking.md).

## How a purchase works

Holds last 10 minutes, but Stripe keeps a payment page open for at least 30 (Seatline asks for order creation + 31
minutes, since Stripe's minimum is 30). So Seatline treats "payment arrived" and
"hold still alive" as two separate facts, and never charges for seats it can't give.

```mermaid
sequenceDiagram
    autonumber
    actor Ana
    participant Web as Seatline web
    participant API as Seatline API
    participant Pay as Stripe Checkout / simulated page
    participant DB as PostgreSQL

    Ana->>API: POST /api/holds/{holdId}/checkout
    API->>DB: Order Pending (amount = seats x price, computed on the server)
    API->>Pay: create payment page (idempotency key checkout-{orderId})
    API-->>Ana: paymentUrl
    Ana->>Pay: pays
    Pay->>API: signed webhook checkout.session.completed
    API->>DB: lock the order row, one handler for every event
    alt hold still live
        API->>DB: seats Sold, order Paid
    else hold expired but seats free
        API->>DB: sell the order's seats directly, order Paid
    else seats taken / screening cancelled or started / duplicate
        API->>DB: order Refunding (commit), then refund, then Refunded
    end
    API-->>Web: seat changes over SignalR (after commit)
    Web->>API: GET /api/orders/{id} (polls until settled)
```

- **Idempotent webhook:** the signature is verified, the order row is locked, an event for a `Paid` or `Refunded`
  order is a no-op and one for a `Refunding` order resumes the refund with the same idempotency key, so Stripe
  retrying never sells or refunds twice.
- **Late payments are sold or refunded, never lost:** if the hold ran out but the seats are still free (or the payer
  holds them again), the order is honoured; otherwise it is refunded automatically with a reason.
- **Two-phase refunds:** `Refunding` is committed first, the gateway call happens with no lock held, then
  `Refunded`. A crash is resumed by the next delivery or the sweeper, with the same Stripe idempotency key.
- **Closing payment pages:** when a hold expires, is replaced or released, or its screening is cancelled, the open
  payment page is expired.
- **Live seat map:** a SignalR hub (`/hubs/seats`) pushes only the seats that changed, after the transaction commits.
- **Never real money:** the API refuses to start with a Stripe key that isn't `sk_test_...`, and the simulated
  payment endpoints don't exist when Stripe is configured.

Full reasoning and alternatives: [ADR 0003](docs/adr/0003-hold-and-payment-window.md).

## Tickets and email

Paying produces one ticket per seat, and an email with those tickets, without ever losing the email or keeping money
for tickets nobody received.

- **Signed codes.** A ticket's QR holds `SL1.{ticketId}.{signature}`: the signature is an HMAC-SHA256 of the ticket id
  with a server-only key (`Tickets__SigningKey`), checked in constant time. The code carries nothing to edit; seat,
  screening and status are looked up in the database.
- **Created with the payment.** Tickets and the confirmation email are inserted in the same transaction that marks the
  order `Paid`. The unique index on `(ScreeningId, SeatId)` ignores `Cancelled` tickets, so freed seats can be resold.
- **My tickets.** `/tickets` lists upcoming and past screenings with each QR (full screen for the door) and a PDF with
  one page per ticket. The order page also shows the tickets, the PDF and **"See the email we sent you"**, which opens
  the stored email, so the demo can show it even though its accounts use fake addresses.
- **Transactional outbox.** The email is stored with the `Paid` transaction and a background worker sends it. Failed
  sends are retried after 30 s, 2 min, 5 min, 10 min and 15 min. "Sent" means the SMTP server accepted it.
- **No email, no charge.** If the 6th attempt fails, the tickets are cancelled and the order goes to `Refunding`
  (committed first), the seats are released afterwards in a separate step under the per-hold lock (skipped if another
  order of that hold is `Paid`), and the usual two-phase refund (`refund-{orderId}`) returns the money. A sweep repairs
  a missed call or seats still sold, so a crash cannot leave a half-cancelled order.
- **Sending is optional.** With `Email__Enabled=false` (the default outside docker-compose) rows are `NotSent`, the
  viewer explains that the demo does not send email, and nobody is refunded. docker-compose enables sending to
  [Mailpit](http://localhost:8025).

Full reasoning and alternatives: [ADR 0004](docs/adr/0004-ticket-email-outbox.md).

## Door validation and occupancy

At the door, staff scan the QR with the phone camera (or type the code) and get a full-screen verdict: **Valid**,
**Already used** or **Not valid** (with the reason: forged, unknown, cancelled, or a ticket for another screening, which
names that screening).

- **Atomic, one-time acceptance.** Accepting is a single conditional update,
  `UPDATE "Tickets" SET "Status"='Used' ... WHERE "Id"=@id AND "Status"='Valid' AND "ScreeningId"=@screening`. Whoever
  gets one row back is the one that admitted the guest. When zero rows change, a follow-up read explains why, in this
  order: unknown ticket, cancelled, other screening, already used. No lock, no read-then-write gap: 20 parallel scans
  of one code produce exactly one `Valid`. No other code path marks a ticket used.
- **Door opening time.** Tickets of a screening can be scanned from 45 minutes before it starts
  (`Screenings:DoorOpensMinutesBefore`); an earlier scan answers "too early" with the opening time and changes nothing.
- **Used tickets are never refunded.** An order with a `Used` ticket is never cancelled or refunded by "no email, no
  charge": the cancel only touches `Valid` tickets inside the order lock and rolls back if any ticket is `Used`, and the
  sweep skips such orders.
- **Live occupancy, staff only.** `/admin` has an **Occupancy** tab: per screening, sold (valid + used), inside (used),
  held (live holds) and a seat map showing who is inside. It updates without reloading through the existing SignalR hub:
  staff call `WatchOccupancy` / `UnwatchOccupancy` (policy `Door`), join group `occupancy:{id}` and receive
  `OccupancyChanged` after every change to the counts (an accepted scan, a payment, a "no email, no charge" cancel,
  hold and seat changes, swept holds, a cancelled screening). The public seat map's group never hears door activity. The JWT travels as `access_token` in the
  query string only on `/hubs/seats`.
- **Camera.** QR reading uses [`barcode-detector`](https://github.com/Sec-ant/barcode-detector): the browser's native
  `BarcodeDetector` where it exists and zxing-wasm otherwise, served from our own assets (`html5-qrcode` was not used:
  last release in 2023). The camera starts only when staff tap the button and stops when they leave the page or the tab
  is hidden. Repeated reads of the same code within 3 seconds are ignored. Cameras need a **secure context**: `https`,
  or `localhost` on the same machine. Phones therefore need the deployed https demo (not `http://<lan-ip>:4173`); a
  manual code field works everywhere. With reduced motion the verdict is colour only.
- **Endpoints.** `POST /api/door/validate` and `GET /api/door/screenings` (validator or admin);
  `GET /api/admin/occupancy` and `GET /api/admin/screenings/{id}/occupancy-map` (admin). Every verdict is a 200;
  validate answers 404 for an unknown or cancelled screening and 400 for a malformed body, and is rate-limited per
  user (`RateLimiting:DoorRequestsPerMinute`, default 120 per minute).

Full reasoning and alternatives: [ADR 0005](docs/adr/0005-door-validation.md).

## Try it

| Role | Email | Can |
|---|---|---|
| Customer | `customer@seatline.dev` | buy tickets |
| Box office (admin) | `admin@seatline.dev` | manage shows, see sales |
| Door staff (validator) | `validator@seatline.dev` | validate tickets at `/door` |

Password for all demo accounts: `Seatline2026!` (local default; set with `DEMO_PASSWORD`).

Live demo: *coming with the first deployment.*

### Paying: with or without Stripe

- **Out of the box (no keys):** a *simulated payment* page inside Seatline. It says clearly that no real payment
  happens and goes through the same confirmation path as Stripe.
- **With Stripe test mode:**
  1. Create a free Stripe account and, in test mode, copy the secret key (Developers → API keys, `sk_test_...`).
     The API refuses to start with any other kind of key.
  2. Put it in `.env` as `STRIPE_SECRET_KEY` (copy `.env.example` if you don't have one yet).
  3. Get the webhook signing secret once: `docker compose --profile stripe run --rm --no-deps stripe-cli listen --print-secret`,
     and put it in `.env` as `STRIPE_WEBHOOK_SECRET`.
  4. `docker compose --profile stripe up -d` (the `stripe-cli` service forwards webhooks to the API).
  5. Buy a ticket and pay with test card `4242 4242 4242 4242`, any future date and any CVC.

### Tickets and email locally

Buy a seat as the customer (simulated payment is fine), then open **My tickets** (`/tickets`) in the app and the
confirmation email in Mailpit at http://localhost:8025 (PDF attached). The same email is on the order page under
"See the email we sent you".

| Setting | Meaning |
|---|---|
| `Tickets__SigningKey` | Required, at least 32 characters. docker-compose has a development default (`TICKETS_SIGNING_KEY`) |
| `Email__Enabled` | `true` sends through SMTP; `false` (default outside docker-compose) stores the email as `NotSent` |
| `Email__From`, `Email__FromName`, `Email__PollSeconds` | Sender address, display name, outbox poll interval (5 s) |
| `Smtp__Host`, `Smtp__Port`, `Smtp__Username`, `Smtp__Password`, `Smtp__UseSsl` | SMTP server; docker-compose uses `mailpit:1025` without auth |


## Run it locally

Requirements: Docker with Compose v2.

```bash
git clone https://github.com/Portu142/seatline.git
cd seatline
docker compose up --build
```

| What | URL |
|---|---|
| Web app | http://localhost:4173 |
| API docs (Swagger UI) | http://localhost:8080/swagger |
| Health | http://localhost:8080/health |
| Mailpit (test inbox) | http://localhost:8025 |

The API applies EF Core migrations and seeds the demo accounts plus a demo catalog (fictional movies, a rolling week
of screenings) on startup. Sign in as the admin and open http://localhost:4173/admin to manage movies and screenings. Copy `.env.example` to `.env` to
change ports, passwords or the JWT key.

### Developing without containers

```bash
docker compose up -d db                              # PostgreSQL on localhost:5433
(cd api && dotnet run --project src/Seatline.Api)    # API on http://localhost:8080, in one terminal
(cd web && npm install && npm run dev)               # web on http://localhost:5173, in another
```

Run the tests (they start their own PostgreSQL with Testcontainers, so Docker must be running):

```bash
cd api && dotnet test
```

Web checks: `cd web && npm run lint && npm run format:check && npm test && npm run build`.

### End-to-end tests

Playwright drives the real stack in a browser: a customer buys two seats and the door admits one ticket once, and no
page overflows at 375 px. The `e2e` job in CI runs them on every pull request. Locally, start a throwaway stack (its own
project name and database volume, no demo catalogue) and point the specs at it:

```bash
docker compose -f docker-compose.yml -f docker-compose.e2e.yml up -d --build
(cd e2e && npm ci && npx playwright install chromium && npm test)
docker compose -p seatline-e2e down -v
```

The stack uses the same ports as the development one (stop it first with `docker compose stop`). Start from a fresh
stack for every run: the specs schedule screenings in the single hall, so a second run soon after the first collides
with it. `E2E_BASE_URL` and `E2E_API_URL` default to `http://localhost:4173` and `http://localhost:8080`;
`PLAYWRIGHT_CHROMIUM_EXECUTABLE` points at an already installed Chromium.

### Docker builds behind a broken container network

On some Docker-on-WSL2 setups the build container can't reach the package registries and `dotnet restore` or `npm ci`
fail inside `docker build` (seen on one WSL2 machine and intermittent; the Dockerfiles are fine, the same builds pass
in CI). Build the images on the host network and start the stack without rebuilding them:

```bash
docker build --network host -t seatline-api ./api
docker build --network host -t seatline-web --build-arg VITE_API_URL=http://localhost:8080 ./web
docker compose up -d --no-build
```

## Stack

| Layer | Technology |
|---|---|
| API | ASP.NET Core (.NET 10), EF Core, OpenAPI + Swagger UI |
| Database | PostgreSQL 17 |
| Auth | ASP.NET Core Identity, JWT access tokens + rotating refresh tokens, roles `customer` / `admin` / `validator` |
| Web | React 19 + TypeScript, Vite, React Router, TanStack Query, Tailwind CSS, React Hook Form + Zod |
| Tests | xUnit v3, `WebApplicationFactory`, Testcontainers (real PostgreSQL), Vitest |
| Delivery | Docker (chiseled .NET image with tzdata), Docker Compose, GitHub Actions, Dependabot |
| Live updates | SignalR (`@microsoft/signalr` client) |
| Payments | Stripe Checkout (test mode) + signed idempotent webhook, or a simulated gateway when no keys are set |
| Tickets | HMAC-signed QR codes (QRCoder), PDF (QuestPDF), email outbox + MailKit SMTP, Mailpit locally |
| Door | `barcode-detector` (native BarcodeDetector or zxing-wasm), atomic conditional update, staff-only SignalR group |
| End to end | Playwright (Chromium) against the Docker Compose stack, in CI |
| Coming next | Polish |

## How auth works

- `POST /api/auth/register` creates a **customer**, `POST /api/auth/login` returns a 15-minute access token (JWT) and
  a 7-day refresh token.
- Refresh tokens are stored **hashed** (SHA-256) and are **single-use**: `POST /api/auth/refresh` rotates them.
  Re-using an already rotated token is treated as theft and revokes the user's whole token family.
- Login, register and refresh are rate-limited per IP, and 5 wrong passwords lock the account for 5 minutes. Door
  validation is rate-limited per user (120 per minute by default).
- Role checks are policies: `/api/admin/*` needs `admin`; `/api/door/*` accepts `validator` or `admin`.

## API endpoints

| Area | Endpoints |
|---|---|
| Auth | `POST /api/auth/register`, `login`, `refresh`, `logout`, `GET /api/auth/me` |
| Catalog (public) | `GET /api/movies`, `/api/movies/{id}`, `/api/screenings?from=&to=`, `/api/screenings/{id}`, `/api/auditoriums` |
| Seats | `GET /api/screenings/{id}/seats` (seat map, public), `POST /api/screenings/{id}/holds`, `GET /api/screenings/{id}/my-hold` and `DELETE /api/holds/{holdId}` (signed in) |
| Orders and payment | `POST /api/holds/{holdId}/checkout`, `GET /api/orders/{id}` (signed in); `POST /api/payments/stripe/webhook` (Stripe only, signed); `POST /api/payments/simulated/{orderId}/pay` and `/cancel` (simulated gateway only) |
| Tickets and email | `GET /api/tickets`, `GET /api/tickets/{id}/qr.svg`, `GET /api/orders/{id}/tickets.pdf`, `GET /api/orders/{id}/email` (signed in, owner only, 404 otherwise) |
| Live seat map | SignalR hub `/hubs/seats` (`Watch` / `Unwatch`, event `SeatsChanged`); staff only: `WatchOccupancy` / `UnwatchOccupancy`, event `OccupancyChanged` |
| Door (validator or admin) | `POST /api/door/validate`, `GET /api/door/screenings` |
| Admin | `POST/PUT/DELETE /api/admin/movies`, `GET/POST /api/admin/screenings`, `POST /api/admin/screenings/{id}/cancel`, `GET /api/admin/occupancy`, `GET /api/admin/screenings/{id}/occupancy-map` |

Full contract in Swagger UI. Errors are RFC 7807 problem details.

## Admin pages

`/admin` has three tabs: **Movies** (list, create, edit, delete), **Screenings** (list by day, create with computed
end time and inline overlap errors, cancel with confirmation) and **Occupancy** (live sold / inside / held per screening).
Door staff use `/door`.

## Repository layout

```
api/                 ASP.NET Core API (src/) and integration tests (tests/)
web/                 React + TypeScript single-page app
e2e/                 Playwright end-to-end tests (run against the Compose stack)
docs/adr/            Architecture decision records
docs/deployment.md   How to deploy (Render + Neon + Vercel, Railway, Fly.io)
docker-compose.yml   Local stack: API + PostgreSQL + web + Mailpit (+ Stripe CLI with `--profile stripe`)
docker-compose.e2e.yml  Override for the end-to-end run: own project and volume, no demo catalogue
```

## Decisions

- [ADR 0001: ASP.NET Core (.NET 10) and PostgreSQL](docs/adr/0001-dotnet-and-postgresql.md)
- [ADR 0002: One reservations table with a unique index to prevent double booking](docs/adr/0002-preventing-double-booking.md)
- [ADR 0003: A 10-minute hold, a 30-minute payment page, and what happens in between](docs/adr/0003-hold-and-payment-window.md)
- [ADR 0004: Ticket email through a transactional outbox, and no email means no charge](docs/adr/0004-ticket-email-outbox.md)
- [ADR 0005: Door validation: one conditional update, a staff-only live group, used tickets never refunded](docs/adr/0005-door-validation.md)

## Roadmap

- [x] **1. Foundation**: monorepo, Docker Compose, CI, accounts with roles
- [x] **2. Core** (done 28/11/2026, CI runs on first push): movies, hall, screenings, seat holds, concurrency tests, admin pages
- [x] **3. Purchase** (done 29/11/2026): billboard, live seat map (SignalR), holds with countdown, Stripe test payments (or simulated) with idempotent webhooks, late-payment sale-or-refund
- [x] **4. Tickets** (done 2/12/2026): signed QR codes, "My tickets", PDF, transactional email outbox with retries and an in-app viewer, no email no charge
- [x] **5. Door & box office** (done 4/12/2026): QR scanning with animated verdicts, atomic one-time acceptance, live occupancy tab for staff
- [ ] **6. Polish**: accessibility, Lighthouse ≥ 90, demo GIF

## License

[MIT](LICENSE)
