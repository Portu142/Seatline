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
| `Seed__DemoCatalog` | no | `true` to seed six fictional films with their posters, add Halls 2 and 3 to a cinema with a single hall, keep screenings for the last 7 and next 7 days, and fill them with seeded sales (hidden audience accounts, plus a small history for `customer@`). Runs on every start and only fills days and screenings that have nothing yet; real sales are never mixed with seeded ones. Needs `Seed__DemoUsers` for the customer history |
| `Demo__Public` | no | `false` by default. `true` runs a [public demo](#public-demo) that **erases its database** on every reset. New databases only |
| `Demo__ResetHours` | no | Hours between two resets, 1 to 168 (default 24). Only read while `Demo__Public` is `true` |
| `Demo__ResetKey` | no | Secret for a reset on demand, at least 32 characters (`openssl rand -base64 48`). Empty: there is no reset on demand |
| `Swagger__Enabled` | no | Defaults to `true` (Swagger is part of the demo) |
| `Database__MigrateOnStartup` | no | Defaults to `true`: migrations run when the container starts |
| `Screenings__DoorOpensMinutesBefore` | no | Minutes before the start that the door admits a screening (default 45); earlier scans are refused with the opening time |
| `Screenings__TimeZone` | no | The cinema's IANA time zone (default `Europe/Madrid`): cinema days, the billboard and the sales days follow it. The API refuses to start with an unknown id |
| `Cancellations__Window` | no | How long before the screening starts customer cancellations close (a full refund until then), as a `hh:mm:ss` time span, never negative (default `02:00:00`). The web copy ("cancellations close 2 hours before the screening") assumes the default 2 h |
| `Screenings__CleaningMinutes` | no | Minutes a hall stays blocked after a screening (default 15) |
| `RateLimiting__AuthRequestsPerMinute` | no | Login, register, refresh and demo reset requests per IP per minute (default 20). [Check the client address](#check-the-client-address) on the first deploy: if it is a proxy's, all visitors share the limit |
| `RateLimiting__HoldRequestsPerMinute` | no | Seat hold, quote, checkout and cancel requests per signed-in user per minute (default 30). In a [public demo](#public-demo) the three demo accounts are counted per account and client address |
| `RateLimiting__DoorRequestsPerMinute` | no | Door validations per signed-in user per minute (default 120); over it the API answers 429. Demo accounts of a public demo: as above |
| `RateLimiting__OfflineScanRequestsPerMinute` | no | Sendings of admissions made at the door without a connection, up to 200 in each, per signed-in user per minute (default 30). Demo accounts of a public demo: as above |
| `Web__BaseUrl` | yes for payments | Public web URL (no trailing slash). Stripe and the simulated payment page send the customer back here |
| `Stripe__SecretKey` | no | Stripe **test** key (`sk_test_...`). Empty = simulated payments. Any other prefix makes the API refuse to start |
| `Stripe__WebhookSecret` | if key set | Signing secret (`whsec_...`) of the webhook endpoint below |
| `Email__Enabled` | no | `false` by default outside docker-compose: tickets are issued and the email is stored (viewer on the order page) but not sent, status `NotSent`, never refunded |
| `Email__From`, `Email__FromName` | if enabled | Sender address (on a domain your SMTP provider has verified) and display name (`Seatline`). `Email__From` is only checked while `Email__Enabled` is `true` (then it must be a valid address); left unset it defaults to `tickets@seatline.dev` |
| `Email__PollSeconds` | no | How often the outbox worker looks for due emails (default 5) |
| `Smtp__Host`, `Smtp__Port` | if enabled | SMTP server, e.g. `smtp.resend.com` and `587` |
| `Smtp__Username`, `Smtp__Password` | if the server needs auth | Secrets: enter them in the dashboard, never commit them |
| `Smtp__UseSsl` | no | `true`: TLS is required, implicit TLS on port `465` and STARTTLS on any other port (`587`). `false` (default): STARTTLS when the server offers it, plain otherwise (Mailpit), except that STARTTLS is required whenever `Smtp__Username` is set, so credentials never travel in clear |

The web reads two build-time variables. Vite bakes them into the bundle, so changing one means rebuilding the web app:

| Variable | Required | Example / notes |
|---|---|---|
| `VITE_API_URL` | yes | The public API URL, no trailing slash |
| `VITE_SITE_URL` | with your own domain | The public address of the web, for link previews and the sitemap. Without it, Vercel's production domain is used |
| `VITE_DEMO_PASSWORD` | if `Seed__DemoPassword` is not `Seatline2026!` | The same value as `Seed__DemoPassword`. The demo account buttons of the sign-in page fill it in; without it they fill in `Seatline2026!` and signing in fails. It is public by nature: it ends up in the page, so never put a private password here |

`web/vercel.json` sends the addresses of the app to `index.html` and answers any other with `404.html`, adds the
security headers and caches the hashed files under `/assets/` for a year, like the nginx config of the web container.
The content policy names the API, so a new `VITE_API_URL` needs a new build, not only a restart.

## Public demo

A deployment whose demo passwords are published should run with `Demo__Public=true`. The box office account is then
anyone's, so the database is erased and seeded again every `Demo__ResetHours`, visitors' email addresses are hidden
from the box office and only the site's own posters are accepted
(details in the [README](../README.md#public-demo-mode)). The API refuses to start in this mode unless
`Seed__DemoUsers` and `Seed__DemoCatalog` are `true`, `Email__Enabled` is `false` and `Stripe__SecretKey` is empty.

- **Start on a new database.** The mode only starts on a database with no users, films or orders and no hall other than
  an untouched Hall 1 (or on one it marked itself): a hall someone drew or changed is enough to refuse. Otherwise the
  API refuses to start and leaves the data as it is.
- **One database is for one mode and one API instance.** Do not share it between a demo and a real cinema, or between
  two instances: only the instance doing a reset pauses its requests.
- **Never restore real data into a database that has been a public demo.** The database keeps its demo mark while the
  mode stays on, and the next reset would erase what you restored.
- **With `Database__MigrateOnStartup=false`, apply the migrations before starting the API in either mode:** the start
  reads the demo table.

### Reset on demand

With `Demo__ResetKey` set, this resets the demo at once, for example after someone writes something unpleasant in a film
title. Replace the two placeholders; keep the key out of scripts you commit.

```powershell
Invoke-RestMethod -Method Post -Uri "https://<api-host>/api/demo/reset" -Headers @{ 'X-Demo-Reset-Key' = '<reset-key>' }
```

```bash
curl -i -X POST "https://<api-host>/api/demo/reset" -H "X-Demo-Reset-Key: <reset-key>"
```

204 means done (PowerShell prints nothing on success). 401 is a wrong key, 404 means the mode is off or no key is set,
and 429 means too many requests: the reset shares the per-IP limit of sign-in (`RateLimiting__AuthRequestsPerMinute`).
A reset that fails halfway is retried by the API within a minute.

The call answers when the reset has finished. If the past weeks of sales are being seeded in the background (after a
start or another reset), it waits for that first, so it may take a while or time out at the host's proxy. The reset
still completes: a caller that disconnects does not cancel it, only the API stopping or restarting meanwhile does. Do
not repeat the call, which would queue a second reset. Look at `https://<api-host>/api/demo` instead: `nextResetAt`
moves forward (to `Demo__ResetHours` from then) once the demo has been erased. If it has not moved after some minutes,
call again.

### A real cinema

A real cinema starts on a **new** database with `Demo__Public` off and `Seed__DemoCatalog=false` (change both in
`render.yaml` if you deploy with it). Do not reuse the demo's database. The demo accounts are the only way to create the
first box office account, so before you share the URL:

1. Start once with `Seed__DemoUsers=true` and a private `Seed__DemoPassword` (not the published one).
2. Sign in as `admin@seatline.dev` and create your own account: **Users → Add staff member** (role *Box office*).
3. Set `Seed__DemoUsers=false` and restart the API. If you deploy with `render.yaml`, change it there too: the file
   sets it to `"true"`, and a later Blueprint sync would turn the demo users on again. The demo accounts stay in the
   database and can now be changed.
4. Sign in with your own account and deactivate the three demo accounts.

## Payments (Stripe test mode)

Without Stripe variables the API uses the simulated payment page: fine for a portfolio demo, no account needed.
Seatline only ever uses Stripe **test mode**, and a [public demo](#public-demo) does not accept it. To use it in a
deployment with `Demo__Public` off:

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

To turn sending on you need `Demo__Public` off, an SMTP provider and a verified sending domain (for example Resend's
SMTP relay). Set `Email__Enabled=true`, `Email__From`, `Smtp__Host`, `Smtp__Port`, `Smtp__Username`, `Smtp__Password`
and `Smtp__UseSsl` in the Render dashboard (`render.yaml` already lists them). Only purchases made after the switch are
emailed.
Locally, docker-compose points the API at Mailpit (UI at http://localhost:8025); to use a real SMTP server there, set `EMAIL_ENABLED`, `EMAIL_FROM`, `SMTP_HOST`, `SMTP_PORT`, `SMTP_USERNAME`, `SMTP_PASSWORD` and `SMTP_USE_SSL` in `.env`.

## Door scanning needs https

Browsers only allow camera access in a **secure context**: `https`, or `localhost` on the same machine. The door page
(`/door`) therefore works with the camera on a laptop at `http://localhost:4173`, but not on a phone opening
`http://<lan-ip>:4173`. Every deployment option below serves https, so use the deployed demo on phones. The manual code
field on `/door` works everywhere. The QR reader's WebAssembly files are served from the web app's own assets, so no
CDN entry is needed in the content policy.

### Taking the offline door off the phones

The door page saves itself on the phones that open it (`web/public/door-sw.js`). If that ever goes wrong, publish the
worker that undoes it:

1. `cp web/emergency/door-sw.js web/public/door-sw.js`
2. Commit and deploy the web. The tests need no change: those of the usual worker are skipped while this one is in its
   place.
3. Leave it there. Each phone drops the saved page and the worker when it next opens the door with a connection. The
   door goes on working online, and says that it is not ready to work offline.

Deleting `web/public/door-sw.js` is not enough: the phones would keep the worker they have. The list of tickets and the
admissions waiting to be sent are not touched. To go back, restore the file with git and deploy.

## Option A (recommended): Render + Neon + Vercel

1. **Neon**: create a project (region: Frankfurt) and copy the *pooled* connection string
   (`postgresql://...?sslmode=require`). The database must be new and empty: the blueprint deploys a
   [public demo](#public-demo).
2. **Render**: *New → Blueprint*, select the GitHub repo. Render reads `render.yaml` and asks for the
   `sync: false` values:
   - `ConnectionStrings__Default` = the Neon URL
   - `Seed__DemoPassword` = the demo password
   - `Cors__AllowedOrigins__0` = the Vercel URL (you can fill it after step 3 and redeploy)
   - `Web__BaseUrl` = the same Vercel URL (Stripe and the simulated page return customers there)
   - `Email__From`, `Smtp__Host`, `Smtp__Username`, `Smtp__Password`: they can stay empty while `Email__Enabled` is `false` (nothing is sent, and none of them is validated)

   `Jwt__SigningKey`, `Tickets__SigningKey` and `Demo__ResetKey` are generated by Render; to reset on demand, copy the
   last one from the service's environment variables. The blueprint also turns on the public demo mode
   (`Demo__Public`), the demo accounts and the demo catalogue with its seeded sales (`Seed__DemoUsers`,
   `Seed__DemoCatalog`), keeps the door window at 45 minutes and pins the cinema to `Europe/Madrid`. When the deploy is
   green, open `https://<service>.onrender.com/health` and `/swagger`.
3. **Vercel**: *Add New → Project*, import the repo, set **Root Directory = `web`** (framework preset: Vite) and add
   `VITE_API_URL=https://<service>.onrender.com`. If `Seed__DemoPassword` is not `Seatline2026!`, also add
   `VITE_DEMO_PASSWORD` with the same value (it is public: it ends up in the page). Deploy.
4. Back in Render, set `Cors__AllowedOrigins__0` to the Vercel URL if you haven't, and redeploy.
5. Smoke test: open the Vercel URL → *Sign in* → pick the box office account under "Try it without an account" →
   *Box office* → *Sales*. Then buy a seat as the customer (simulated payment) and admit it at `/door` as the validator.

## Option B: Railway (API + Postgres in one place)

Railway runs the Dockerfile and provides Postgres in the same project (paid usage after the trial credit).

1. *New Project → Deploy from GitHub repo*, set the service **Root Directory** to `api`.
2. *New → Database → PostgreSQL*. In the API service variables, set
   `ConnectionStrings__Default=${{Postgres.DATABASE_URL}}` (the API understands URLs), plus `Jwt__SigningKey`,
   `Tickets__SigningKey`, `Cors__AllowedOrigins__0`, `Web__BaseUrl`, `Seed__DemoUsers`, `Seed__DemoPassword`,
   `Seed__DemoCatalog`, and `PORT=8080`. For a [public demo](#public-demo) add `Demo__Public=true`.
3. *Settings → Networking → Generate domain*. Web on Vercel as in option A.

## Option C: Fly.io

Fly.io runs the same image close to Madrid (`mad` region) but requires a payment method.

**For a public demo, read the note below the commands first:** it needs more secrets and a different `fly deploy`.

```bash
cd api
fly launch --no-deploy --name seatline-api --region mad --internal-port 8080
fly secrets set ConnectionStrings__Default="postgresql://..." Jwt__SigningKey="$(openssl rand -base64 48)" \
  Tickets__SigningKey="$(openssl rand -base64 48)" Cors__AllowedOrigins__0="https://seatline.vercel.app" \
  Web__BaseUrl="https://seatline.vercel.app" Seed__DemoUsers=true Seed__DemoPassword="..." Seed__DemoCatalog=true
fly deploy
```

Use Neon for the database (Fly's managed Postgres is paid).

For a [public demo](#public-demo) also set the secrets `Demo__Public=true` and, to reset on demand, `Demo__ResetKey`
before deploying, and deploy with `fly deploy --ha=false`. The demo needs exactly one Machine, and `fly deploy` creates
two by default for an app with services. If the app already has two, run `fly scale count 1`.

## Check the client address

The limits per address count the **last entry of `X-Forwarded-For`**, the one the host's proxy adds. Which address that
is depends on the host, and the API does not show or log it, so check it by its effect on the first deploy. The commands
send 25 empty sign-ins, which are refused but count towards `RateLimiting__AuthRequestsPerMinute` (20 by default; send
more if you raised it).

1. On a phone with Wi-Fi off, open the web app's sign-in page and leave it ready.
2. On a computer on another network, run:

   ```bash
   for i in $(seq 25); do curl -s -o /dev/null -w "%{http_code} " -X POST "https://<api-host>/api/auth/login" -H "Content-Type: application/json" -d "{}"; done
   ```

   ```powershell
   1..25 | ForEach-Object { curl.exe -s -o NUL -w "%{http_code} " -X POST "https://<api-host>/api/auth/login" -H "Content-Type: application/json" -d "{}" }
   ```

   It should print `400` about 20 times and then `429`. If it never reaches `429`, repeat it once (the minute may have
   turned over). If it still does not, the address changes between requests, so it is not the client's.
3. Within the same minute, sign in on the phone. It must work. If it is refused for too many requests, both networks
   share the limit: the address is a proxy's.
4. Wait a minute and run the command again with a made-up address in each request: add `-H "X-Forwarded-For: 203.0.113.$i"`
   (in PowerShell, `203.0.113.$_`). It must still reach `429`. If it does not, the host passes on what the client sends and
   anyone can avoid the limit.

A host with several proxies can pass step 3 by chance, so repeat steps 2 and 3 a few times. If a step fails, no setting
fixes it: the API has to be told how many proxies to trust (`ForwardedHeadersOptions` in `Program.cs`). Until then, a
higher `RateLimiting__AuthRequestsPerMinute` keeps visitors who share an address from blocking each other.

## Upgrading to several halls

The version with several halls and the plan editor changes the tables of halls and seats. **Back up the database before
you deploy it:** its migrations keep every seat, order and ticket, but there is no way back without that copy.

- **Going back needs the backup.** An older API does not work on the new tables, and undoing the migrations loses the
  aisles, the shapes of the halls and which ones are inactive. To go back, restore the backup and deploy the older
  version; what was sold in between is not in it.
- **Two halls whose names differ only by case stop the upgrade.** Names are now unique without case, so the
  `AddHallNameIndex` migration fails, and with `Database__MigrateOnStartup` the API does not start. The app never let
  anyone create a second hall before, so this only happens if one was added by hand. Look for them, rename one and start
  the API again:

```sql
SELECT lower("Name"), count(*) FROM "Auditoriums" GROUP BY 1 HAVING count(*) > 1;
```

## Upgrading to the offline door

The version with the offline door adds one migration, `AddOfflineScans`: two columns in `Tickets` and the table
`OfflineConflicts`. It changes no existing data.

**Deploy the API first and the web after it.** The new web asks the API for the day's list and sends it the admissions
made without a connection. An earlier API has neither address, so the phones would never be ready to work offline. The
other way round nothing breaks: the earlier web works with the new API.

### Going back

Go back in the opposite order, the web first.

1. **With the door closed, check that no phone has admissions to send.** On each phone of the door
   staff, open `/door` with a connection and signed in, and wait until it no longer says that there are admissions to
   send. An earlier web cannot send them: they would stay on the phone.
2. **Deploy the earlier web together with the worker that takes the offline door off the phones.** Otherwise they keep
   the page they saved. The earlier version does not have that file, so copy `web/emergency/door-sw.js` of this version
   to its `web/public/door-sw.js` ([more about it](#taking-the-offline-door-off-the-phones)).
3. **On a public demo, undo the migration before starting the earlier API.** Its reset empties `Tickets` without knowing
   `OfflineConflicts`, which references it, and PostgreSQL refuses that even when the second table is empty, so the demo
   would no longer reset. Back up the database and stop the API: this version would apply the migration again when it
   starts. Then, with the code of **this** version (the earlier one does not know the migration) and the .NET SDK:

   ```bash
   cd api
   dotnet tool restore
   ConnectionStrings__Default='<connection string>' dotnet ef database update AddHallNameIndex --project src/Seatline.Api
   ```

   In PowerShell, set `$env:ConnectionStrings__Default = '<connection string>'` first and leave it out of the last line.
   `AddHallNameIndex` is the migration before `AddOfflineScans`. This command has not been tried on a real database yet,
   only its SQL was read: try it on a copy first.
4. Deploy the earlier API.

Undoing the migration drops the tickets let in twice or after being cancelled (`OfflineConflicts`), the id of the scan
that used each ticket, and the name of who let somebody in when another person sent the admission. The tickets stay used
and the lines in **Activity** stay.

Outside a public demo there is no reset, and the migration can stay: the earlier API ignores those columns and that
table.

## Checklist before going public

- [ ] `Jwt__SigningKey` is unique to production (never the dev key from `appsettings.Development.json`)
- [ ] `Tickets__SigningKey` is unique to production too (changing it later invalidates every issued ticket QR)
- [ ] Decide on ticket emails: `Email__Enabled=false` (demo, nothing is sent) or a verified domain plus SMTP credentials
- [ ] CORS lists only the real web origin
- [ ] The web app is served over https (phone cameras refuse the door page otherwise)
- [ ] `/health` returns `Healthy`
- [ ] The rate limits see each visitor's own address ([how to check](#check-the-client-address))
- [ ] Demo accounts work and are listed in the README; `Seed__DemoCatalog=true` only where seeded sales are wanted
      (a real cinema starts with it off)
- [ ] Published demo passwords: `Demo__Public=true` on a new database. Real cinema: `Demo__Public` off, another database
- [ ] README badge and demo links point at the live URLs
