<div align="center">

# Seatline

**Cinema ticketing, from the seat map to the door.**

Customers pick seats on a live map, pay and walk in with a signed QR ticket.
Staff run the halls, the box office and the door from the same app.

[![CI](https://github.com/Portu142/seatline/actions/workflows/ci.yml/badge.svg)](https://github.com/Portu142/seatline/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com)
[![React 19](https://img.shields.io/badge/React-19-087EA4)](https://react.dev)
[![PostgreSQL 17](https://img.shields.io/badge/PostgreSQL-17-4169E1)](https://www.postgresql.org)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

[Quick start](#quick-start) · [Features](#features) · [Engineering](#engineering) · [Documentation](#documentation)

</div>

![The Seatline billboard in dark mode: "The seat you want, without the queue." above the week's screenings](docs/media/hero.png)

## Quick start

You need Docker with Compose v2.

```bash
git clone https://github.com/Portu142/seatline.git
cd seatline
docker compose up --build
```

Open http://localhost:4173. The first start creates a demo cinema: six fictional films, three halls, two weeks of
screenings and 16 weeks of past sales. Payments are simulated, so no account, key or real money is involved.

| Service | URL |
|---|---|
| Web app | http://localhost:4173 |
| API reference (Swagger UI) | http://localhost:8080/swagger |
| Sent emails (Mailpit) | http://localhost:8025 |

### Demo accounts

The sign-in page fills these in for you. The password for all three is `Seatline2026!`.

| Role | Email | What to try |
|---|---|---|
| Customer | `customer@seatline.dev` | Buy seats, open the QR, cancel a purchase |
| Box office | `admin@seatline.dev` | Sales overview, halls, screenings, counter sales |
| Door staff | `validator@seatline.dev` | Check tickets at `/door` |

If the build cannot reach npm or NuGet, see
[Docker builds behind a broken container network](docs/development.md#docker-builds-behind-a-broken-container-network).

## Features

![Choosing two seats on the live seat map, paying on the simulated payment page and opening the ticket's QR code](docs/media/choosing-seats.gif)

**For customers**

- Live seat map: seats taken by others change on screen as it happens.
- Ticket types and discount codes, priced by the server.
- Signed QR tickets in the app, by email and as a PDF.
- Self-service cancellation of a whole purchase or some of its seats, with a refund.
- English and Spanish, light and dark, on phone and desktop.

**For the box office**

- Overview of revenue, occupancy and best-selling seats, with CSV export.
- Plan editor to draw each hall, by mouse, touch or keyboard.
- Counter sales in cash or by card, with tickets ready to print.
- Films, screenings, tariffs, coupons, staff accounts and an activity log.

**For the door**

- QR scanning with the phone camera and a full-screen verdict.
- Each ticket is accepted once, however many scans arrive together.
- Goes on checking tickets when the connection drops, and sends the admissions when it returns.

| Box office overview | Plan editor |
|---|---|
| ![Box office overview: revenue, tickets sold, occupancy and counter share for 30 days above a chart of revenue by day](docs/media/overview.png) | ![Plan editor with the drawing tools above a hall drawn cell by cell](docs/media/hall-editor.png) |

<p align="center">
  <img src="docs/media/door-valid.png" alt="Door verdict on a phone: a green screen saying VALID with the row and the seat" height="380">
  <img src="docs/media/mobile-tickets.png" alt="My tickets on a phone: the scanned ticket shows Used, the other one Valid" height="380">
</p>

## Engineering

```mermaid
flowchart LR
    Web["Web<br/>React 19, TypeScript"] -->|REST| API["API<br/>ASP.NET Core, .NET 10"]
    API -->|"SignalR: seats and occupancy"| Web
    API --> DB[("PostgreSQL 17")]
    API <-->|"payment page, signed webhook"| Pay["Stripe test mode<br/>or simulated"]
    API -->|"email outbox"| Mail["SMTP<br/>Mailpit locally"]
```

The interesting part of selling tickets is what happens when two things go wrong at once:

| Problem | Approach | Details |
|---|---|---|
| Two buyers want the same seat | A unique index on screening and seat decides; the API never checks first and inserts later. Tested with 50 users racing for one seat | [ADR 0002](docs/adr/0002-preventing-double-booking.md) |
| A payment arrives after the seats were released | The order is honoured if the seats are still free and refunded if not. Repeated webhooks change nothing | [ADR 0003](docs/adr/0003-hold-and-payment-window.md) |
| The ticket email cannot be delivered | Tickets and email are stored with the payment. After six failed attempts an online order is cancelled and refunded | [ADR 0004](docs/adr/0004-ticket-email-outbox.md) |
| The same QR is scanned twice | Codes are signed with HMAC-SHA256 and accepted by one conditional update | [ADR 0005](docs/adr/0005-door-validation.md) |
| The door loses its connection | The phone decides from the day's list and sends each admission once. A copy let in by two offline phones is reported afterwards | [Offline door](docs/door.md#checking-tickets-without-a-connection) |

### Stack

| Layer | Technology |
|---|---|
| API | ASP.NET Core (.NET 10), EF Core, SignalR, ASP.NET Core Identity with JWT, OpenAPI |
| Database | PostgreSQL 17 |
| Web | React 19, TypeScript, Vite, React Router, TanStack Query, Tailwind CSS, React Hook Form, Zod |
| Payments and email | Stripe Checkout in test mode or a simulated gateway; MailKit over SMTP |
| Tickets | QRCoder, QuestPDF, `barcode-detector` for scanning |
| Tests | xUnit v3 with Testcontainers, Vitest, Playwright |
| Delivery | Docker, Docker Compose, GitHub Actions, Dependabot |

### Quality

- More than 1,200 API tests, run against a real PostgreSQL, and more than 1,300 web tests.
- End-to-end tests that drive the full stack in a browser. CI runs all three suites.
- Lighthouse scores 100 in performance, accessibility, best practices and SEO on the home, sign-in and screening pages,
  on mobile and desktop ([how it is measured](docs/development.md#lighthouse)).

## Documentation

| Guide | What it covers |
|---|---|
| [Purchases](docs/purchases.md) | Holds, checkout, late payments, tickets, email, refunds and counter sales |
| [Door](docs/door.md) | Ticket validation, live occupancy, the offline door and its limits |
| [Box office](docs/box-office.md) | Admin pages, halls and the plan editor, screenings, users and the activity log |
| [Security and privacy](docs/security.md) | Sessions, rate limits, headers, search engines and the cookie notice |
| [API](docs/api.md) | Endpoints by area |
| [Development](docs/development.md) | Settings, running without containers, tests, screenshots |
| [Deployment](docs/deployment.md) | Render, Neon and Vercel step by step, with alternatives |
| [Public demo mode](docs/public-demo.md) | A shared demo that resets itself |
| [Architecture decisions](docs/adr) | Five ADRs with the alternatives considered |
| [Roadmap](docs/roadmap.md) | What has been built and what comes next |

### Repository layout

```
api/     ASP.NET Core API and its integration tests
web/     React single-page app
e2e/     Playwright end-to-end tests, Lighthouse and screenshot scripts
docs/    Guides, architecture decisions and media
```

## Status

Seatline is a portfolio project. It is complete enough to run a demo cinema and has not been deployed or used with real
customers. Known limits:

- Only test payments: the API refuses to start with a live Stripe key.
- The website has no sign-up page or password reset yet; registration exists in the API.
- Tested in Chromium and Edge. Firefox, Safari and real phones are still to be tried.
- It runs as a single API instance.

## License

[MIT](LICENSE)
