# Public demo mode

`Demo__Public=true` lets strangers share one Seatline, box office included, and recover by itself from whatever they
do. It is off by default, including in `docker compose up`.

- **What resets.** Every 24 hours (`Demo__ResetHours`) everything visitors can change is erased and seeded again:
  accounts and sessions, films, screenings, halls (back to the three demo halls with their own plans), purchases and
  tickets, coupons, ticket types (back to the two defaults), emails and the activity log. Only the roles stay. The API
  checks when it starts, before serving requests, and every minute while it runs. During a reset requests answer 503
  "Demo restarting" (2.5 seconds in a local rehearsal) and everybody is signed out; the past weeks of sales come back in
  the background.
- **What is hidden.** The box office sees other people's email addresses as `m•••@example.com`, and Users only finds
  one when it is typed whole. The demo accounts and the made-up addresses of the seeded sales are shown in full.
- **What is limited.** A film's poster must be one of the site's own (`/posters/<name>.svg`), wrong passwords never
  lock the demo accounts, and the API refuses to start with email sending on, a Stripe key or the demo data off.
- **What visitors do not share.** The demo accounts are everyone's, so a reused refresh token of one is refused without
  ending the other sessions, and the purchase and door limits count each client address apart (an IPv6 /64 network
  counts as one address).
- **What visitors see.** A strip on every page with the next reset, and a warning next to the fields that would take
  a real email or password.
- **Safety.** The mode only starts on a database with no users, films or orders and no hall other than an untouched
  Hall 1, or on one it marked itself, so turning it on over data you already have erases nothing: the API refuses to
  start.

Rehearse it on a throwaway stack (its own project name and database volume; it uses the same ports as the development
one):

```bash
docker compose stop
export DEMO_RESET_KEY="$(openssl rand -base64 48)"
docker compose -f docker-compose.yml -f docker-compose.demo.yml up -d --build --wait
```

Once http://localhost:4173 is up and lists the films, reset on demand from the same terminal:

```bash
curl -i -X POST http://localhost:8080/api/demo/reset -H "X-Demo-Reset-Key: $DEMO_RESET_KEY"
```

When you finish, throw the stack away and start the development one again:

```bash
docker compose -p seatline-demo down -v && docker compose start
```

Running it online: [docs/deployment.md](deployment.md#public-demo).
