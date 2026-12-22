# Deployment

Seatline ships as two deployables:

| Part | What it is | Recommended host |
|---|---|---|
| `api/` | ASP.NET Core container (`api/Dockerfile`), listens on port 8080 | **Render** (free web service, Docker) |
| Database | PostgreSQL 17 | **Neon** (free tier, does not expire) |
| `web/` | Static Vite build (`npm run build` → `dist/`) | **Vercel** (free, `web/vercel.json` handles SPA routes) |

> Nothing is deployed yet: this guide, `render.yaml` and `web/vercel.json` are ready for the day it is.
> Free tiers and their limits change often. Check each provider's current pricing page before you sign up.
> Render's free web services sleep after ~15 minutes idle, so the first request can take ~30–60 s.
> That's fine for a portfolio demo; say so next to the demo link in the README.

## Configuration reference

The API reads standard ASP.NET Core configuration, so every setting can come from an environment variable
(`:` becomes `__`).

| Variable | Required | Example / notes |
|---|---|---|
| `ConnectionStrings__Default` | yes | Npgsql format **or** a URL: `postgresql://user:pass@host/db?sslmode=require` |
| `Jwt__SigningKey` | yes | ≥ 32 random chars: `openssl rand -base64 48` |
| `Tickets__SigningKey` | yes | ≥ 32 random chars, signs the ticket QR codes (not the JWT key): `openssl rand -base64 48` |
| `Cors__AllowedOrigins__0` | yes | The web URL, e.g. `https://seatline.vercel.app` (no trailing slash) |
| `Cors__AllowedOrigins__1` | no | A second allowed origin (e.g. a custom domain next to the Vercel one) |
| `Seed__DemoUsers` | no | `true` to create the three demo accounts (Lucía Ortega `customer@`, Daniel Ruiz `admin@`, Sara Núñez `validator@seatline.dev`) |
| `Seed__DemoPassword` | if seeding | Password shown in the README for reviewers |
| `Seed__DemoCatalog` | no | `true` to seed six fictional films with their posters, keep screenings for the last 7 and next 7 days, and fill them with seeded sales (hidden audience accounts, plus a small history for `customer@`). Runs on every start and only fills days and screenings that have nothing yet; real sales are never mixed with seeded ones. Needs `Seed__DemoUsers` for the customer history |
| `Swagger__Enabled` | no | Defaults to `true` (Swagger is part of the demo) |
| `Database__MigrateOnStartup` | no | Defaults to `true`: migrations run when the container starts |
| `Screenings__DoorOpensMinutesBefore` | no | Minutes before the start that the door admits a screening (default 45); earlier scans are refused with the opening time |
| `Screenings__TimeZone` | no | The cinema's IANA time zone (default `Europe/Madrid`): cinema days, the billboard and the sales days follow it. The API refuses to start with an unknown id |
| `Cancellations__Window` | no | How long before the screening starts customer cancellations close (a full refund until then), as a `hh:mm:ss` time span, never negative (default `02:00:00`). The web copy ("cancellations close 2 hours before the screening") assumes the default 2 h |
| `Screenings__CleaningMinutes` | no | Minutes the hall stays blocked after a screening (default 15) |
| `RateLimiting__AuthRequestsPerMinute` | no | Login, register and refresh requests per IP per minute (default 20) |
| `RateLimiting__HoldRequestsPerMinute` | no | Seat hold, quote and checkout requests per signed-in user per minute (default 30) |
| `RateLimiting__DoorRequestsPerMinute` | no | Door validations per signed-in user per minute (default 120); over it the API answers 429 |
| `Web__BaseUrl` | yes for payments | Public web URL (no trailing slash). Stripe and the simulated payment page send the customer back here |
| `Stripe__SecretKey` | no | Stripe **test** key (`sk_test_...`). Empty = simulated payments. Any other prefix makes the API refuse to start |
| `Stripe__WebhookSecret` | if key set | Signing secret (`whsec_...`) of the webhook endpoint below |
| `Email__Enabled` | no | `false` by default outside docker-compose: tickets are issued and the email is stored (viewer on the order page) but not sent, status `NotSent`, never refunded |
| `Email__From`, `Email__FromName` | if enabled | Sender address (on a domain your SMTP provider has verified) and display name (`Seatline`). `Email__From` is only checked while `Email__Enabled` is `true` (then it must be a valid address); left unset it defaults to `tickets@seatline.dev` |
| `Email__PollSeconds` | no | How often the outbox worker looks for due emails (default 5) |
| `Smtp__Host`, `Smtp__Port` | if enabled | SMTP server, e.g. `smtp.resend.com` and `587` |
| `Smtp__Username`, `Smtp__Password` | if the server needs auth | Secrets: enter them in the dashboard, never commit them |
| `Smtp__UseSsl` | no | `true`: TLS is required, implicit TLS on port `465` and STARTTLS on any other port (`587`). `false` (default): STARTTLS when the server offers it, plain otherwise (Mailpit), except that STARTTLS is required whenever `Smtp__Username` is set, so credentials never travel in clear |

The web needs one build-time variable: `VITE_API_URL` (the public API URL, no trailing slash). Vite bakes it into the
bundle, so changing it means rebuilding the web app. `web/vercel.json` sends every unknown path to `index.html` (client
routes) and caches the hashed files under `/assets/` for a year, like the nginx config of the web container.

## Demo accounts and real staff

> With `Seed__DemoUsers` on, the password of the demo box office account is public by design. Any visitor can sign in
> with it, see every registered name and email, deactivate other accounts and create box office accounts that remain
> after demo users are switched off.

To move to real staff:

1. Create your own box office account: **Users → Add staff member** (role *Box office*).
2. Set `Seed__DemoUsers=false` and restart the API. If you deploy with `render.yaml`, change it there too: the file
   sets it to `"true"`. The demo accounts stay in the database, no longer locked.
3. Sign in with your own account and deactivate the three demo accounts.
4. In the **Users** tab, filter by *Box office* and then by *Door staff*, and deactivate every account you do not
   recognise: visitors may have created or promoted accounts while demo users were on.

## Payments (Stripe test mode)

Without Stripe variables the API uses the simulated payment page: fine for a portfolio demo, no account needed.
Seatline only ever uses Stripe **test mode**; to use it in a deployment:

1. In the Stripe dashboard (test mode) copy the secret key (`sk_test_...`) into `Stripe__SecretKey`.
2. Developers → Webhooks → *Add endpoint*: URL `https://<api-host>/api/payments/stripe/webhook`, events
   `checkout.session.completed` and `checkout.session.expired`. Copy its signing secret (`whsec_...`) into
   `Stripe__WebhookSecret`.
3. Set `Web__BaseUrl` to the public web URL, so Checkout returns to `/orders/{id}` or back to the screening.
4. Test card: `4242 4242 4242 4242`.

The webhook answers 400 for a bad signature and 5xx on unexpected errors so Stripe retries; repeated deliveries are
harmless (see [ADR 0003](adr/0003-hold-and-payment-window.md)).

## Ticket emails

Every paid order stores its confirmation email (with the tickets' QR codes) in an outbox in the same transaction that
marks it `Paid`. What happens next depends on `Email__Enabled`:

- **`false` (the default outside docker-compose, and the right choice for a demo without a domain):** the row is saved as
  `NotSent` and no worker runs. The customer still sees the tickets, can download the PDF and open the stored email from
  the order page, which explains that this demo does not send email. Nobody is refunded for this.
- **`true`:** a background worker sends the email over SMTP. Failures are retried after 30 s, 2 min, 5 min, 10 min and
  15 min; if the 6th attempt also fails the purchase is cancelled and refunded automatically ("no email, no charge",
  see [ADR 0004](adr/0004-ticket-email-outbox.md)). "Sent" means the SMTP server accepted the message.

To turn sending on you need an SMTP provider and a verified sending domain (for example Resend's SMTP relay). Set
`Email__Enabled=true`, `Email__From`, `Smtp__Host`, `Smtp__Port`, `Smtp__Username`, `Smtp__Password` and `Smtp__UseSsl`
in the Render dashboard (`render.yaml` already lists them). Only purchases made after the switch are emailed.
Locally, docker-compose points the API at Mailpit (UI at http://localhost:8025); to use a real SMTP server there, set `EMAIL_ENABLED`, `EMAIL_FROM`, `SMTP_HOST`, `SMTP_PORT`, `SMTP_USERNAME`, `SMTP_PASSWORD` and `SMTP_USE_SSL` in `.env`.

## Door scanning needs https

Browsers only allow camera access in a **secure context**: `https`, or `localhost` on the same machine. The door page
(`/door`) therefore works with the camera on a laptop at `http://localhost:4173`, but not on a phone opening
`http://<lan-ip>:4173`. Every deployment option below serves https, so use the deployed demo on phones. The manual code
field on `/door` works everywhere. The QR reader's WebAssembly files are served from the web app's own assets, so no
extra CSP or CDN entry is needed.

## Option A (recommended): Render + Neon + Vercel

1. **Neon**: create a project (region: Frankfurt) and copy the *pooled* connection string
   (`postgresql://...?sslmode=require`).
2. **Render**: *New → Blueprint*, select the GitHub repo. Render reads `render.yaml` and asks for the
   `sync: false` values:
   - `ConnectionStrings__Default` = the Neon URL
   - `Seed__DemoPassword` = the demo password
   - `Cors__AllowedOrigins__0` = the Vercel URL (you can fill it after step 3 and redeploy)
   - `Web__BaseUrl` = the same Vercel URL (Stripe and the simulated page return customers there)
   - `Email__From`, `Smtp__Host`, `Smtp__Username`, `Smtp__Password`: they can stay empty while `Email__Enabled` is `false` (nothing is sent, and none of them is validated)

   `Jwt__SigningKey` and `Tickets__SigningKey` are generated by Render. The blueprint also turns on the demo accounts
   and the demo catalogue with its seeded sales (`Seed__DemoUsers`, `Seed__DemoCatalog`), keeps the door window at 45
   minutes and pins the cinema to `Europe/Madrid`. When the deploy is green, open `https://<service>.onrender.com/health`
   and `/swagger`.
3. **Vercel**: *Add New → Project*, import the repo, set **Root Directory = `web`** (framework preset: Vite) and add
   `VITE_API_URL=https://<service>.onrender.com`. Deploy.
4. Back in Render, set `Cors__AllowedOrigins__0` to the Vercel URL if you haven't, and redeploy.
5. Smoke test: open the Vercel URL → *Sign in* → pick the box office account under "Try it without an account" →
   *Box office* → *Sales*. Then buy a seat as the customer (simulated payment) and admit it at `/door` as the validator.

## Option B: Railway (API + Postgres in one place)

Railway runs the Dockerfile and provides Postgres in the same project (paid usage after the trial credit).

1. *New Project → Deploy from GitHub repo*, set the service **Root Directory** to `api`.
2. *New → Database → PostgreSQL*. In the API service variables, set
   `ConnectionStrings__Default=${{Postgres.DATABASE_URL}}` (the API understands URLs), plus `Jwt__SigningKey`,
   `Tickets__SigningKey`, `Cors__AllowedOrigins__0`, `Web__BaseUrl`, `Seed__DemoUsers`, `Seed__DemoPassword`,
   `Seed__DemoCatalog`, and `PORT=8080`.
3. *Settings → Networking → Generate domain*. Web on Vercel as in option A.

## Option C: Fly.io

Fly.io runs the same image close to Madrid (`mad` region) but requires a payment method.

```bash
cd api
fly launch --no-deploy --name seatline-api --region mad --internal-port 8080
fly secrets set ConnectionStrings__Default="postgresql://..." Jwt__SigningKey="$(openssl rand -base64 48)" \
  Tickets__SigningKey="$(openssl rand -base64 48)" Cors__AllowedOrigins__0="https://seatline.vercel.app" \
  Web__BaseUrl="https://seatline.vercel.app" Seed__DemoUsers=true Seed__DemoPassword="..." Seed__DemoCatalog=true
fly deploy
```

Use Neon for the database (Fly's managed Postgres is paid).

## Checklist before going public

- [ ] `Jwt__SigningKey` is unique to production (never the dev key from `appsettings.Development.json`)
- [ ] `Tickets__SigningKey` is unique to production too (changing it later invalidates every issued ticket QR)
- [ ] Decide on ticket emails: `Email__Enabled=false` (demo, nothing is sent) or a verified domain plus SMTP credentials
- [ ] CORS lists only the real web origin
- [ ] The web app is served over https (phone cameras refuse the door page otherwise)
- [ ] `/health` returns `Healthy`
- [ ] Demo accounts work and are listed in the README; `Seed__DemoCatalog=true` only where seeded sales are wanted
      (a real cinema starts with it off)
- [ ] README badge and demo links point at the live URLs
