# Seatline

[![CI](https://github.com/Portu142/seatline/actions/workflows/ci.yml/badge.svg)](https://github.com/Portu142/seatline/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

**Cinema ticketing for a 200-seat hall.** Pick your seat on a live seat map, pay, and walk in with a QR ticket
that can't be forged or used twice.

> 🚧 **Work in progress.** Target: deployed MVP on **23 Dec 2026**. This README grows with every release.

## The two hard problems

1. **Two people can never buy the same seat**, even if they click at the same millisecond.
   See [how it is prevented](#how-double-booking-is-prevented) below.
2. **Tickets can't be faked or reused** *(block 4)*. Each QR carries an HMAC signature, and validation at the door
   marks the ticket as used in a single atomic update.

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

## Try it

| Role | Email | Can |
|---|---|---|
| Customer | `customer@seatline.dev` | buy tickets |
| Box office (admin) | `admin@seatline.dev` | manage shows, see sales |
| Door staff (validator) | `validator@seatline.dev` | scan tickets |

Password for all demo accounts: `Seatline2026!` (local default; set with `DEMO_PASSWORD`).

Live demo: *coming with the first deployment.*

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

## Stack

| Layer | Technology |
|---|---|
| API | ASP.NET Core (.NET 10), EF Core, OpenAPI + Swagger UI |
| Database | PostgreSQL 17 |
| Auth | ASP.NET Core Identity, JWT access tokens + rotating refresh tokens, roles `customer` / `admin` / `validator` |
| Web | React 19 + TypeScript, Vite, React Router, TanStack Query, Tailwind CSS, React Hook Form + Zod |
| Tests | xUnit v3, `WebApplicationFactory`, Testcontainers (real PostgreSQL) |
| Delivery | Docker (chiseled .NET image with tzdata), Docker Compose, GitHub Actions, Dependabot |
| Coming next | SignalR (live seat map), Stripe Checkout (test mode) + webhooks, HMAC-signed QR tickets, Playwright E2E |

## How auth works

- `POST /api/auth/register` creates a **customer**, `POST /api/auth/login` returns a 15-minute access token (JWT) and
  a 7-day refresh token.
- Refresh tokens are stored **hashed** (SHA-256) and are **single-use**: `POST /api/auth/refresh` rotates them.
  Re-using an already rotated token is treated as theft and revokes the user's whole token family.
- Login, register and refresh are rate-limited per IP, and 5 wrong passwords lock the account for 5 minutes.
- Role checks are policies: `/api/admin/*` needs `admin`; `/api/door/*` accepts `validator` or `admin`.

## API endpoints

| Area | Endpoints |
|---|---|
| Auth | `POST /api/auth/register`, `login`, `refresh`, `logout`, `GET /api/auth/me` |
| Catalog (public) | `GET /api/movies`, `/api/movies/{id}`, `/api/screenings?from=&to=`, `/api/screenings/{id}`, `/api/auditoriums` |
| Seats | `GET /api/screenings/{id}/seats` (seat map, public), `POST /api/screenings/{id}/holds` and `DELETE /api/holds/{holdId}` (signed in) |
| Admin | `POST/PUT/DELETE /api/admin/movies`, `GET/POST /api/admin/screenings`, `POST /api/admin/screenings/{id}/cancel` |

Full contract in Swagger UI. Errors are RFC 7807 problem details.

## Admin pages

`/admin` has two tabs: **Movies** (list, create, edit, delete) and **Screenings** (list by day, create with computed
end time and inline overlap errors, cancel with confirmation).

## Repository layout

```
api/                 ASP.NET Core API (src/) and integration tests (tests/)
web/                 React + TypeScript single-page app
docs/adr/            Architecture decision records
docs/deployment.md   How to deploy (Render + Neon + Vercel, Railway, Fly.io)
docker-compose.yml   Local stack: API + PostgreSQL + web + Mailpit
```

## Decisions

- [ADR 0001: ASP.NET Core (.NET 10) and PostgreSQL](docs/adr/0001-dotnet-and-postgresql.md)
- [ADR 0002: One reservations table with a unique index to prevent double booking](docs/adr/0002-preventing-double-booking.md)

## Roadmap

- [x] **1. Foundation**: monorepo, Docker Compose, CI, accounts with roles
- [x] **2. Core** (done 28/11/2026, CI runs on first push): movies, hall, screenings, seat holds, concurrency tests, admin pages
- [ ] **3. Checkout**: programme, real-time seat map (SignalR), Stripe test payments with idempotent webhooks
- [ ] **4. Tickets**: signed QR codes, "My tickets", email and PDF
- [ ] **5. Door & box office**: mobile ticket scanning, occupancy dashboard
- [ ] **6. Polish**: accessibility, Lighthouse ≥ 90, demo GIF

## License

[MIT](LICENSE)
