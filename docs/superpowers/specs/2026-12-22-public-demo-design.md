# Public demo protection: design

Date: 2026-12-22. Approach and behaviour chosen by Portu ("Reinicio diario"). Nothing here deploys anything.

## Intent

Seatline is a portfolio project. A recruiter should be able to open it and try everything in a few minutes, box office
included, without signing up. The password of the box office demo account is public, so the demo must recover by itself
from whatever a visitor does, and must not expose what other visitors typed.

## What is true today

- The demo box office account can cancel every screening, deactivate accounts and tariffs, create box office accounts
  and delete films without screenings. A restart undoes none of it: the seeders only fill what is missing.
- Any https address is accepted as a poster, so a visitor can put any image on the public billboard.
- Emails other people entered are visible in Users, Orders and Emails. The web has **no sign-up page**; addresses come
  from `POST /api/auth/register` (public, listed in Swagger), staff accounts and counter sales.
- Five wrong passwords lock an account for 5 minutes. Anyone can keep the three demo accounts locked.
- With `Email:Enabled`, a counter sale sends an email to any address typed by the visitor.
- The demo fortnight is only topped up when the API starts, so a server that never restarts runs out of screenings.
- Render's free service sleeps without visits, so a job at a fixed hour may never run.

## Goals

1. **One switch, off by default:** `Demo__Public`. With it off nothing in this document applies.
2. **Daily reset.** When `Demo__ResetHours` (default 24, 1 to 168) have passed since the last one, everything visitors
   can change is erased and seeded again. It is checked when the API starts, before it serves requests, and every
   minute while it runs.
3. **It can never erase a real cinema** (see "Safety").
4. **Reset on demand** for the owner: `POST /api/demo/reset` with the secret `Demo__ResetKey` in the
   `X-Demo-Reset-Key` header. It is not in the panel, because every visitor has the box office account.
5. **Hidden emails** in every box office answer: `m•••@gmail.com`.
6. **Only the site's own posters** (`/posters/<name>.svg`).
7. **Demo accounts cannot be locked out** by wrong passwords. The limit per IP stays.
8. **The web says so:** a strip on every page with what the demo is and when it resets, and a warning next to the
   fields where a visitor types an email or a password for someone.

## Non-goals

- A private copy per visitor, or a read-only panel (rejected approaches).
- Filtering text: a rude film title is visible until the next reset. The on-demand reset is the answer to that.
- Hiding names, email verification, a sign-up page, a captcha.
- Several API instances. The reset takes a database lock, but only the instance doing it pauses requests.
- Deploying.

## Approaches

1. **Daily reset and hidden emails: chosen by Portu.** Everything can be tried. Damage can last up to a day.
2. Read-only panel: nothing can break, but the best part of the project cannot be tried.
3. One copy per visitor: safest, and a rewrite of most of the data layer.

## Safety: what stops it erasing real data

- A one-row table `DemoState` marks a database as disposable. The API writes it only when `Demo:Public` is on **and the
  database has no users, movies or orders**, right after the migrations and before seeding.
- `Demo:Public` on, no mark and any such row: **the API refuses to start** and says why. It never erases that database.
- With `Demo:Public` off, the API deletes the mark on start. Turning the switch on again later over data kept since is
  refused.
- The reset itself rereads the mark inside its transaction and does nothing without it.
- The API also refuses to start with `Demo:Public` on and `Seed:DemoUsers` or `Seed:DemoCatalog` off, `Email:Enabled`
  on, `Stripe:SecretKey` set, `ResetHours` out of range or a `ResetKey` shorter than 32 characters.

`Stripe:SecretKey` is refused because a reset would erase orders whose Stripe test payment is still open.

## The reset

1. Only one at a time in the process, and never during the history seeding.
2. Requests are answered 503 with `Retry-After: 10` and title "Demo restarting", except `/health` and `GET /api/demo`.
3. One transaction with a database lock: check the mark (and, for the scheduled one, that it is still due), empty every
   table a visitor can fill, restore the two default tariffs, note the time. The hall, its seats and the roles stay.
   It waits at most 10 s for other transactions; if it cannot, it is logged and tried again a minute later.
4. Seed as on a first start: accounts, films, fortnight and sales. Then requests are served again.
5. In the background, as on a first start: the 16 weeks of history and the activity log.

If the API stops between 3 and 4, the next start seeds anyway. If step 4 fails while running, the next minute retries
it (the row remembers that seeding is pending).

Everybody is signed out by a reset, because their account no longer exists and the session check refuses them. Links to
old screenings and orders answer "not found". Both follow from what the app already does.

## What visitors see

- **Strip** above the header, all pages, not dismissible:
  - EN "Public demo: try anything you like. Everything resets every day. Next reset: 23 Dec, 14:05."
  - ES "Demo pública: prueba lo que quieras. Todo se reinicia cada día. Próximo reinicio: 23 dic, 14:05."
  - With other hours than 24: "every N hours" / "cada N horas". The time is the visitor's own.
- **Warning** in "Add staff member" and by the email field of a counter sale:
  - EN "Public demo: do not enter real emails or passwords you use elsewhere."
  - ES "Demo pública: no pongas emails reales ni contraseñas que uses en otros sitios."
- **Film form:** the poster field says it only takes the site's posters and gives one as an example.

## Emails

The three demo accounts and the seeded `@seatline.invalid` addresses are shown whole. Any other is its first character,
`•••` and the domain (`•••@domain` when there is only one character).

Searching must not reveal them either: in Users, a hidden address is only found by typing it whole. Orders already works
that way. A person still sees their own address in their account and in their own orders.

## Left to the builder

File layout, the class that pauses requests, and the wording of logs and startup errors, which must name the setting to
change.
