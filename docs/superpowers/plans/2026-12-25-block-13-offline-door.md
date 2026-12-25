# Offline Door Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The door keeps checking tickets without a connection and sends its admissions, exactly once, when it returns.

**Architecture:** The phone keeps today's tickets as hashes in IndexedDB and applies the server's rules to them when the server cannot answer. Every scan has an id, so the server recognises an admission it already has. A service worker limited to `/door` reopens the page without a connection.

**Tech Stack:** ASP.NET Core .NET 10, EF Core + Npgsql, xUnit v3 + Testcontainers; React 19, TanStack Query, Vitest; IndexedDB, Web Locks, Web Crypto, a hand-written service worker; Playwright.

**Spec:** `docs/superpowers/specs/2026-12-25-block-13-offline-door-design.md`

## Global Constraints

- An admission is stored on the phone before the green screen, and leaves it only on a result for that scan. An error for a whole sending keeps them all.
- The order of checks is the server's: cancelled, other screening, already used, door not open yet, valid.
- No answer means: network failure, 5xx, nothing in 4 seconds, or a 401 because the session could not be renewed for lack of connection. Any other 4xx is an answer.
- List every 60 seconds while visible; server retried every 10 seconds while offline and on the browser's `online` event; at most 200 scans per sending.
- The list carries no customer name, email, order or price. The signing key never leaves the server. A code is stored only while its admission waits.
- Renewal grace: 60 seconds, only while the replacement has not been used.
- Door staff and admins only. Everything received is verified again on the server.
- Every user text in English and Spanish; hall names through `hallName()`. No new package, in production or for tests. One additive migration.
- Online behaviour of the door does not change except where the spec says so.
- Conventional Commits in English, no attribution trailers, new files mode 100644. Never push, never switch branch. Never `docker compose down -v` on the dev project; never rebuild it.

## Review Focus

1. The server admitted a scan, the answer was lost, and the guest shows the ticket again: not "already used" by a stranger (Tasks 2, 4, 5).
2. The connection comes and goes every few seconds: no admission lost or sent as two, no flapping verdicts (Tasks 4, 5).
3. The phone's clock is an hour wrong, or it is midnight: opening times and the list still hold (Task 4).
4. A new version of the site is published while a phone has the old one saved: the door opens offline with one whole version (Task 6).
5. The staff member signs out, or the session ends, with admissions waiting: nothing disappears and the next person sees them (Task 5).

---

### Task 1: Renewing a session whose answer was lost

**Files:** Modify `Auth/TokenService.cs`, `AuthTests.cs`.

- [ ] **Step 1: Failing tests** with the test clock:
  - renewing twice with the same token within 60 s gives two pairs and the second one works; the replacement it supersedes counts as rotated from then on, with its own 60 s;
  - after 60 s, or once the replacement has renewed, the old token is refused and every session of that person closes, as now;
  - a token revoked by logout gets no grace; nor does one of a deactivated, locked or closed account;
  - ten renewals at once with the same token: all answer 200, and one usable refresh token is left.
- [ ] **Step 2:** Implement in `RefreshAsync`: lock the row while deciding. Grace when `RevokedAt` is at most 60 s old, `ReplacedByTokenHash` is set and that replacement is active; the replacement is then revoked, with the new one as its `ReplacedByTokenHash`, and so is the old token's. The shared demo account exception stays.
- [ ] **Step 3:** Auth tests, then the whole suite. Commit `fix(auth): accept a repeated renewal when its answer was lost`.

### Task 2: The day's list and scan ids

**Files:**
- Create: `Door/DoorTickets.cs`, migration `AddOfflineScans`, `DoorTicketsTests.cs`
- Modify: `Tickets/Ticket.cs`, `Data/AppDbContext.cs`, `Door/{DoorContracts,DoorValidation,OccupancyQueries}.cs`, `Controllers/DoorController.cs`, `Demo/DemoReset.cs`, `DoorValidationTests.cs`

**Interfaces, produces:**
- `Ticket.UsedScanId` (`Guid?`) and `Ticket.UsedReportedBy` (`string?`, 100): the name the phone gave when somebody else sent the scan.
- Table `OfflineConflicts`: `Id` (the scan), `TicketId`, `ScreeningId`, `Kind` (`repeated` or `cancelled`), `ScannedAt`, `ScannedBy`, `SentByUserId`, `ReceivedAt`. Emptied by the demo reset.
- `GET /api/door/tickets?date` → `DoorTicketsDto(DateTimeOffset AsOf, DateOnly Date, IReadOnlyList<DoorScreeningDto> Screenings, IReadOnlyList<DoorTicketDto> Tickets)`; `DoorTicketDto(string CodeHash, Guid ScreeningId, Guid SeatId, string Row, int Number, string Status, string TypeName, bool RequiresProof, DateTimeOffset? UsedAt, string? UsedBy, Guid? UsedScanId)`. `CodeHash` is lower-case hex SHA-256 of the code.
- `DoorScreeningDto` gains `Cancelled` (false in `/api/door/screenings`, which still leaves cancelled ones out).
- `ValidateTicketRequest` gains an optional `ScanId`.

- [ ] **Step 1: Failing tests:** the list has tickets of every status of that cinema day, cancelled screenings included, and no other day; the hash matches the code of the QR; the JSON has no email, customer name, order id, price or code; roles; the default day. A check with a `ScanId` stores it; the same id again answers Valid with the same ticket, not "already used"; another id answers "already used"; without id all is as before. `usedBy` prefers `UsedReportedBy`.
- [ ] **Step 2:** Implement. Read `AsOf` before the tickets, so a change in between is newer than the list.
- [ ] **Step 3:** Migration up and down on a database with tickets. Whole suite. Commit `feat(api): give the door its list of today's tickets`.

### Task 3: Receiving offline admissions

**Files:**
- Create: `Door/OfflineScans.cs`, `OfflineScansTests.cs`
- Modify: `Door/DoorContracts.cs`, `Controllers/DoorController.cs`, `Activity/ActivityActions.cs`, `Program.cs`

**Interfaces, produces:**
- `POST /api/door/offline-scans` with `OfflineScanDto(Guid Id, Guid ScreeningId, string Code, DateTimeOffset ScannedAt, Guid ScannedById, string ScannedByName)[]`, 1 to 200; answers one `OfflineScanResultDto(Guid Id, string Result, SeatRefDto? Ticket, string? MovieTitle, DateTimeOffset ScannedAt, string ScannedBy, DateTimeOffset? UsedAt, string? UsedBy)` per scan, in order. `Result`: `Admitted`, `Repeated`, `Cancelled`, `Rejected`.
- Activity `door.repeated` and `door.cancelled` (one line per conflict: seat, film, both times, both people) and `door.sent_for` (one per sending on behalf of somebody: name and count). Category `door`.

- [ ] **Step 1: Failing tests:** each row of the spec's results table; the same scans sent twice give the same results and add no line; a scan already accepted online with the same id is `Admitted`; two phones sending the same ticket at once give one `Admitted` and one `Repeated`; a ticket cancelled after being let in online stays `Admitted` for its own scan; the spec's time rules, a screening moved to a later day included; sent by another account: `UsedByUserId` is the sender, `UsedReportedBy` the name; one bad scan does not stop the others; 0 and 201 scans → 400; roles; occupancy is notified once per screening.
- [ ] **Step 2:** Implement: each scan in its own transaction, with its conflict and its activity line. The scan's own id is looked up first, before any status. Rate limit of its own, 30 sendings a minute per user.
- [ ] **Step 3:** Whole suite. Commit `feat(api): receive the admissions made offline`.

### Task 4: The phone's list and its decisions

**Files:** Create `web/src/lib/offlineDoor/{types,decide,store,memoryStore,idbStore,sync}.ts` and tests; modify `web/src/lib/{api,door}.ts` and tests.

**Interfaces, produces:**
- `decide(list, code, screeningId, serverNow): Promise<LocalVerdict>`: a `TicketVerdict`, or reason `not_in_list` with `listAt`. A text without the shape `SL1.` + 32 hex + `.` + 43 base64url characters that `TicketCodes` writes is `forged`.
- `DoorStore`: `readList`, `saveList(list, clockOffset)` (merges as the spec says, in one transaction), `admit(scan)` (marks used and queues in one transaction; answers "already used" if it was), `markUsed(scan)`, `scanIdFor(code, screeningId)` and `forgetScanId`, `waiting()`, `settle(results)`, `clearList()`. Two implementations: `idbStore`, and `memoryStore` for tests. One contract test file runs on `memoryStore`; Task 7 runs the cases of two tabs on the real one.
- `sendWaiting(store, api)`: in order, in groups of 200, one sender at a time per phone (Web Locks).
- In `api.ts`: `isNoAnswer(error)`; `apiFetch` takes an `AbortSignal` that never aborts a renewal; one renewal at a time per browser through Web Locks, reading the stored token again inside the lock. Without Web Locks it works as now.

- [ ] **Step 1: Failing tests:** every verdict in the order of the constraints; a clock an hour ahead and behind; an old list arriving after an admission; a list that shows this phone's own scan as used; the day's change at midnight; `settle` removes only what has a result; a whole-sending 400, 401, 403, 429 and 500 remove nothing; the scan id is the same until `forgetScanId`; each case of `isNoAnswer`.
- [ ] **Step 2:** Implement; vitest, tsc, lint, format. Commit `feat(web): let the phone decide with today's list`.

### Task 5: The door page without a connection

**Files:** Create `web/src/lib/offlineDoor/useOfflineDoor.ts`, `web/src/components/DoorConnection.tsx`, tests; modify `pages/DoorPage.tsx`, `components/{VerdictOverlay,Layout}.tsx`, `lib/{door,activity}.ts`, the activity sentences, `i18n/{en,es}.ts`.

- [ ] **Step 1: Failing tests:** the rows of "With a connection", "Losing it", "The connection returns" and "Signing out" of the spec, one test each, in both languages where there is text. Among them: 4 s without answer; at once from then on; 404 and 429 are answers; storage failure is never green; a copy scanned after reconnecting and before sending is caught by the phone; the counter adds waiting admissions once and not again after the next list; conflicts stay until closed; another person sees and sends Sara's admissions; no list → today's error plus the reason; the duplicate filter works as online.
- [ ] **Step 2:** Implement. The connection notice is a status region, announced on change and not on every retry; amber with an icon and words, never colour alone. The new amber verdict stays until tapped, because it has to be read. Sign-out asks only when admissions wait.
- [ ] **Step 3:** vitest, tsc, lint, format. Commit `feat(web): keep the door working offline`.

### Task 6: Reopening the door without a connection

**Files:** Create `web/public/door-sw.js`, `web/build/doorAssets.ts` (Vite plugin), tests; modify `web/vite.config.ts`, `auth/{AuthContext,context,RequireAuth}`, `lib/offlineDoor/useOfflineDoor.ts`, `web/{nginx.conf,vercel.json}`.

- [ ] **Step 1:** The plugin writes `door-assets.json` at build time: the entry, the door's chunks and styles, fonts, the ZXing chunk and its `.wasm`, and a version made from their names. Test it on a real build: every file exists and the reader is there.
- [ ] **Step 2:** The worker is registered by the door page with scope `/door`, production builds only. It saves one whole version (page and files) in its own cache, checks status and content type, and only then deletes the older one. Page: network first with 4 s, then the saved one. Files: saved first. API requests are never touched. `door-sw.js` and `door-assets.json` are served `no-cache`.
- [ ] **Step 3: Failing tests:** a failed or `text/html` file leaves the old version in place; "ready" needs list, storage, page and reader, and names what is missing; the page asks for persistent storage once.
- [ ] **Step 4:** Remember the door's user (id, name, roles, session end) while a door role is signed in. When the renewal at start gets no answer, only `/door` opens, as that person; when the connection returns the session is renewed, and a rejected one signs out as now. Signing out or the end of the session forgets it. Other pages behave as now.
- [ ] **Step 5:** vitest, tsc, lint, format, build. Commit `feat(web): reopen the door offline`.

### Task 7: End to end, browser and docs

**Files:** Create `e2e/tests/offline-door.spec.ts`; modify `README.md`.

- [ ] **Step 1:** `offline-door.spec.ts`: buy; open the door and wait for "ready"; cut the network; admit; reload; the same code is "already used"; reconnect; the server has it used once with the time of the scan. Two contexts offline with one ticket: both green, then one conflict on the door and in Activity. Two tabs of one context: one green.
- [ ] **Step 2:** Whole e2e suite on a fresh `seatline-e2e` stack.
- [ ] **Step 3:** By script on a throwaway stack: lost answer of a check and of a renewal; the network on and off every 2 seconds during 20 scans, compared with the server's count; a new build published with the old one saved; midnight; the size and time of the list on the demo's fullest day. Screenshots of each state, light and dark, 375 px and 1280 px, both languages; look at each one.
- [ ] **Step 4:** README: feature tour, routes, limits, roadmap line, the "Next" list, and a short guide for the test by hand on Android and iPhone in flight mode. Commit `docs: describe the offline door`.
