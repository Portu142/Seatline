# Security and privacy

How accounts and sessions are protected, and what the site sends and stores.

## How auth works

- `POST /api/auth/register` creates a **customer**, `POST /api/auth/login` returns a 15-minute access token (JWT) and
  a 7-day refresh token.
- Refresh tokens are stored **hashed** (SHA-256) and `POST /api/auth/refresh` rotates them: each one is used once, with
  one exception. For 60 seconds, and only while its replacement has not been used, the old token is accepted again.
  Without it, a phone that loses the answer to a renewal would look like a thief and be signed out in the middle of a
  shift. The cost is that a token stolen in that minute could also be renewed. Any other re-use of a rotated token is
  treated as theft and revokes every refresh token of the account (except for the shared accounts of a [public
  demo](public-demo.md)).
- The minute only covers a brief loss of connection. If the answer to a renewal is lost and the phone stays without a
  connection for longer, its next renewal is refused and closes every session of that account: this phone is signed out
  at once and the others within 15 minutes, when their access tokens expire. Signing out on that phone after the minute
  does the same. At the door nobody's admissions are lost: they stay on each phone and are sent after signing in again.
- Login, register and refresh are rate-limited per IP, and 5 wrong passwords lock the account for 5 minutes. Door
  validation is rate-limited per user (120 per minute by default), and holds, quotes and checkouts share a per-user
  limit (30 per minute by default), which also stops coupon codes being guessed through checkout's 409 reasons.
  The per-IP address is the last entry of `X-Forwarded-For`:
  [check it on the first deploy](deployment.md#check-the-client-address), because if that is a proxy's address, all
  visitors share the limit.
- Role checks are policies: `/api/admin/*` needs `admin`; `/api/door/*` accepts `validator` or `admin`.
- The access token carries the account's **session version** (`sv`). On every authenticated request the API compares it
  with the account's, and checks that the account exists and is not deactivated (one primary-key read). A token that
  fails the check is not authenticated, so a closed session ends on its next request instead of when the token expires.
- Closing an account's sessions raises the version and deletes its refresh tokens. They are deleted, not revoked, so an
  old device presenting one is not treated as theft and does not end the person's next session.
- Signing in to a deactivated account with the right password answers 401 "Account deactivated"; with a wrong password
  it answers the usual 401.

## Headers, search engines and the cookie notice

- **Content policy.** The build writes it in the page (`web/build/pageHead.ts`), because only the build knows the API's
  address and the hash of the one inline script. The page can only load its own scripts and talk to its API.
- **Headers.** `web/security-headers.conf` (nginx) and `web/vercel.json` send the same ones: no framing, no type
  guessing, a short referrer, and the camera for this site only. A test keeps both files alike. The API sends its own.
- **Unknown addresses.** Both hosts answer 404 with the page that says so. They need the list of addresses of the app
  for that: a new route in `App.tsx` goes in both files too, and `web/build/hosts.test.ts` fails until it does.
- **Titles.** `web/src/lib/pageMeta.ts` gives each address its title and description in the visitor's language. Only
  the billboard, the screenings, sign-in and the cookie page are for search engines; the rest say `noindex`.
- **Link previews.** Sites that show previews do not run the page, so they get the English texts and image of
  `index.html`, with absolute addresses when the build knows [`VITE_SITE_URL`](development.md#settings).
- **Cookie notice.** The site sets no cookies and has no analytics. It keeps in the browser what it needs to work and,
  only for who accepts, the light or dark theme. `/cookies` lists it all and lets the visitor change the answer. Anything
  new that is kept in the browser belongs in that list, and behind the answer if the site works without it.
