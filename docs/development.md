# Development

Settings, tests and tools for working on Seatline.

## Payments, email and settings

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

### Settings

Everything has a working default in `docker-compose.yml`; copy `.env.example` to `.env` to change it. The main ones:

| Setting (`.env` name) | Meaning |
|---|---|
| `Jwt__SigningKey` (`JWT_SIGNING_KEY`), `Tickets__SigningKey` (`TICKETS_SIGNING_KEY`) | Required, at least 32 characters each, never the same key. docker-compose has development defaults |
| `Seed__DemoUsers`, `Seed__DemoPassword` (`DEMO_PASSWORD`) | The three demo accounts and their password |
| `Seed__DemoCatalog` | Demo films, the three demo halls, the rolling fortnight of screenings and their seeded sales (on in docker-compose) |
| `Screenings__DoorOpensMinutesBefore` (`DOOR_OPENS_MINUTES_BEFORE`) | When the door starts admitting a screening (45 minutes before) |
| `Cancellations__Window` | How long before a screening customers can still cancel (`02:00:00`, 2 hours) |
| `Screenings__TimeZone` | The cinema's time zone (`Europe/Madrid`): cinema days, the billboard and the sales days follow it |
| `Stripe__SecretKey`, `Stripe__WebhookSecret` (`STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET`) | Empty: simulated payments. Test keys only |
| `Email__Enabled` (`EMAIL_ENABLED`) | `true` sends through SMTP (Mailpit in docker-compose); `false` (default elsewhere) stores the email as `NotSent` |
| `Email__From`, `Smtp__Host`, `Smtp__Port`, `Smtp__Username`, `Smtp__Password`, `Smtp__UseSsl` | Sender and SMTP server; docker-compose uses `mailpit:1025` without auth |
| `Cors__AllowedOrigins__0`, `Web__BaseUrl` | The web app's origin, and where payment pages send customers back |
| `VITE_API_URL` | Build-time API URL for the web app |
| `VITE_SITE_URL` | Build-time public address of the web, for link previews (Open Graph) and `sitemap.xml`. On Vercel it is the production domain when left out; anywhere else, leaving it out means no sitemap and a relative preview image, which most sites ignore |
| `VITE_DEMO_PASSWORD` | Build-time demo password that the sign-in buttons fill in (default `Seatline2026!`). Public: it ends up in the page |
| `Demo__Public` | `true` runs a [public demo](public-demo.md) that erases itself (`false` by default) |
| `Demo__ResetHours` | Hours between two resets of a public demo (1 to 168, default 24) |
| `Demo__ResetKey` (`DEMO_RESET_KEY`, rehearsal only) | Secret for a reset on demand, at least 32 characters; empty: there is none |

The full list, with production notes, is in [docs/deployment.md](deployment.md#configuration-reference).

## Developing

### Without containers

```bash
docker compose up -d db                              # PostgreSQL on localhost:5433
(cd api && dotnet run --project src/Seatline.Api)    # API on http://localhost:8080, in one terminal
(cd web && npm install && npm run dev)               # web on http://localhost:5173, in another
```

Run the tests (they start their own PostgreSQL with Testcontainers, so Docker must be running):

```bash
cd api && dotnet test
```

Web checks: `cd web && npm run lint && npm run format:check && npm test && npm run build`. The tests need Node 24 or later.

The demo data assumes a fresh database. A development database that already holds real purchases from before the
sales seeder first ran keeps those screenings sparse (a screening with any order or reservation is never filled). To
demo from a clean state, start from a fresh volume: `docker compose down -v && docker compose up -d`.

After the history, a last demo step (once; it does nothing when the activity log already has an entry) seeds two
failed emails and the activity log. One past online order's confirmation is `Failed` after six attempts and the order is
refunded the way "no email, no charge" leaves it (with its `order.auto_cancelled` entry by the system); one
customer-cancelled order's cancellation notice is `Failed`, so Retry can be tried. The log gets an entry, attributed to
the seeded admin at the row's own time, for each counter sale of the last 14 days, plus a `created` entry for each seeded
tariff and coupon; nothing is invented and no edit is seeded.

### End-to-end tests

Playwright drives the real stack in a browser: a customer buys two seats and the door admits one ticket once, a customer
cancels one of two seats and keeps the other, the box office draws a hall, schedules a film in it and the door admits a
ticket for it, the back button asks before an unsaved drawing is left, door staff created in the panel lose access as
soon as their account is deactivated, the door goes on without a connection (after a reload, with two phones and with
two tabs) and the server records each ticket used once, and no page overflows at 375 px, with the widest plan in the
editor too. The `e2e` job in CI runs them on every pull request. Locally, start a throwaway stack (its own project name
and database volume, no demo catalogue) and point the specs at it:

```bash
docker compose -f docker-compose.yml -f docker-compose.e2e.yml up -d --build
(cd e2e && npm ci && npx playwright install chromium && npm test)
docker compose -p seatline-e2e down -v
```

The stack uses the same ports as the development one (stop it first with `docker compose stop`). Start from a fresh
stack for every run: the specs schedule their screenings in Hall 1, so a second run soon after the first collides
with it, and each run of `offline-door.spec.ts` adds 3 halls to a cinema that stops at 20. `E2E_BASE_URL` and
`E2E_API_URL` default to `http://localhost:4173` and `http://localhost:8080`; `PLAYWRIGHT_CHROMIUM_EXECUTABLE` points at
an already installed Chromium.

### Screenshots and GIF

The images in the README and the guides come from `e2e/scripts/media.mjs` (Playwright; the GIF is the Playwright video turned into a
palette-optimised GIF by the `ffmpeg` binary from `ffmpeg-static`). Run it against a fresh stack with a wide door
window, so the door shot can admit one of today's tickets:

```bash
docker compose stop                                   # the media stack uses the same ports
DOOR_OPENS_MINUTES_BEFORE=1440 docker compose -p seatline-media up -d --build
(cd e2e && npm ci && node scripts/media.mjs)          # writes docs/media/
docker compose -p seatline-media down -v && docker compose start
```

### Docker builds behind a broken container network

On some Docker-on-WSL2 setups the build container can't reach the package registries and `dotnet restore` or `npm ci`
fail inside `docker build` (seen on one WSL2 machine and intermittent; the Dockerfiles are fine, the same builds pass
in CI). Build the images on the host network and start the stack without rebuilding them:

```bash
docker build --network host -t seatline-api ./api
docker build --network host -t seatline-web --build-arg VITE_API_URL=http://localhost:8080 ./web
docker compose up -d --no-build
```

## Lighthouse

Production web container (`docker compose`, nginx), median of 3 runs with `node e2e/scripts/lighthouse.mjs --runs 3`.

| Page | Device | Performance | Accessibility | Best practices | SEO | CLS |
|---|---|---|---|---|---|---|
| Home | mobile | 100 | 100 | 100 | 100 | 0.000 |
| Login | mobile | 100 | 100 | 100 | 100 | 0.000 |
| Screening | mobile | 100 | 100 | 100 | 100 | 0.000 |
| Home | desktop | 100 | 100 | 100 | 100 | 0.000 |
| Login | desktop | 100 | 100 | 100 | 100 | 0.000 |
| Screening | desktop | 100 | 100 | 100 | 100 | 0.000 |
