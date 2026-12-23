# Public Demo Protection Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let Seatline run as a public demo that resets itself every day and hides what other visitors typed.

**Architecture:** A `Demo` options section, off by default. A one-row `DemoState` table marks a database as disposable; a singleton `DemoReset` erases and seeds it again at startup when due, once a minute while running, and on a keyed request. Small rules (hidden emails, own posters, no lockout of demo accounts) read the same options. The web learns the mode from `GET /api/demo`.

**Tech Stack:** ASP.NET Core .NET 10, EF Core + Npgsql, xUnit v3 + Testcontainers; React 19, TanStack Query, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-22-public-demo-design.md`

## Global Constraints

- Everything applies only while `Demo:Public` is true; it defaults to false and the existing tests must pass unchanged.
- A database without the `DemoState` row is never erased.
- Settings: `Demo:Public` (bool), `Demo:ResetHours` (int, 1–168, default 24), `Demo:ResetKey` (optional, ≥ 32 characters).
- Exact visitor texts, in both languages, as in the spec's "What visitors see".
- Hidden email: first character + `•••@` + domain; one-character local part: `•••@domain`.
- Code, docs and commits in English; Conventional Commits, no attribution trailers; new files mode 100644.
- No new dependency. No push. The dev compose project is never reset or rebuilt; `down -v` only on throwaway projects.

## Review Focus

1. The switch turned on by mistake over a database with real data: the API must refuse to start and leave every row (Task 1).
2. A table added later and forgotten by the reset: a test must fail until it is classified (Task 2).
3. A reset while people are buying: no deadlock left behind, no half-erased state, requests resume (Task 2).
4. Guessing a hidden email letter by letter with the Users search (Task 3).
5. The API unreachable or old when the web asks for `/api/demo`: no strip, nothing else changes (Task 4).

---

### Task 1: Public demo mode and its safety mark

**Files:**
- Create: `api/src/Seatline.Api/Demo/DemoOptions.cs`, `Demo/DemoState.cs`, `Controllers/DemoController.cs`, migration `AddDemoState`
- Modify: `Data/AppDbContext.cs`, `Data/DatabaseInitializer.cs`, `Program.cs`
- Test: `api/tests/Seatline.Api.Tests/PublicDemoTests.cs`

**Interfaces — Produces:**
- `sealed class DemoOptions { const string SectionName = "Demo"; bool Public; int ResetHours = 24; string? ResetKey; }`
- `sealed class DemoState { int Id /* always 1, check constraint */; DateTimeOffset LastResetAt; bool SeedingPending; }`, `AppDbContext.DemoStates`
- `DatabaseInitializer.SeedDemoAsync(IServiceProvider sp, CancellationToken ct)`: today's demo users, catalogue and sales seeding, extracted unchanged
- `GET /api/demo` (anonymous) → `DemoStatusDto(bool PublicDemo, int? ResetEveryHours, DateTimeOffset? NextResetAt)`; the last two are null when it is off

- [ ] **Step 1: Write the failing tests.** Each uses its own new database and `FakeTimeProvider`, as `DemoHistoryTests` does.
  - `Off_by_default_and_the_status_says_so`: `{ publicDemo: false, resetEveryHours: null, nextResetAt: null }`, no `DemoStates` row.
  - `An_empty_database_is_marked_on_first_start`: one row, `LastResetAt` = clock now; the status gives now + 24 h.
  - `A_restart_keeps_the_mark_and_its_time`.
  - `A_database_with_data_and_no_mark_is_refused`: start with the mode off, register `ana@example.com`, start again with it on → startup throws, message contains `Demo:Public`; Ana, the demo users and the row counts of every table are unchanged.
  - `Turning_the_mode_off_removes_the_mark_and_turning_it_on_again_is_refused`.
  - `[Theory] Unsafe_settings_are_refused`: `Seed:DemoUsers=false`, `Seed:DemoCatalog=false`, `Email:Enabled=true` (with a valid sender), `Stripe:SecretKey=sk_test_x`, `ResetHours` 0 and 169, `ResetKey` of 31 characters. Each message names its setting.
- [ ] **Step 2: Run them:** `dotnet test --filter-class "*PublicDemoTests"` in `api/`. Expected: FAIL (no `/api/demo`).
- [ ] **Step 3: Implement.** Validation through an `IValidateOptions<DemoOptions>` with `ValidateOnStart`. The mark is handled in `InitializeAsync` after the migrations and before the backfill and any seeding. "Has data" means any row in `Users`, `Movies` or `Orders`.
- [ ] **Step 4: Run** the class, then the whole API suite. Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): add a public demo mode that marks disposable databases`

### Task 2: The reset

**Files:**
- Create: `Demo/DemoReset.cs`, `Demo/DemoResetService.cs` (timer), `Demo/DemoPause.cs` (middleware and its state)
- Modify: `Data/DatabaseInitializer.cs`, `Data/DemoHistoryService.cs`, `Reservations/AdvisoryLocks.cs` (`DemoReset()`), `Controllers/DemoController.cs`, `Program.cs`
- Test: `api/tests/Seatline.Api.Tests/DemoResetTests.cs`

**Interfaces:**
- Consumes: Task 1's options, state and `SeedDemoAsync`; `DemoHistoryService.SeedAsync`.
- Produces: singleton `DemoReset` with `Task<bool> RunIfDueAsync(CancellationToken ct)` and `Task RunNowAsync(CancellationToken ct)`; `static readonly string[] DemoReset.ErasedTables` and `KeptTables`; `POST /api/demo/reset`.

- [ ] **Step 1: Write the failing tests**
  - `Every_table_is_either_erased_or_kept`: the EF model's table names equal `ErasedTables` ∪ `KeptTables`, with no overlap. Kept: `Auditoriums`, `Seats`, `AspNetRoles`, `AspNetRoleClaims`, `DemoState`.
  - `A_reset_undoes_what_a_visitor_did`: as the demo admin, create a box office account, rename a film, cancel a screening, deactivate and rename the Reduced tariff, add a tariff and a coupon, sell at the counter; register a customer. After `RunNowAsync`: only the 3 demo and the 12 audience accounts exist, the 6 original films with their titles, no cancelled screening by staff, exactly `DefaultTicketTypes.All()` field by field, only `ESTRENO10`, and the demo admin can sign in.
  - `The_history_and_the_activity_log_come_back`: after the background part, past screenings and activity entries exist.
  - `Nothing_happens_before_it_is_due`: at 23 h 59 min `RunIfDueAsync` returns false and a visitor's film is still there; at 24 h it returns true.
  - `A_start_after_the_time_resets_before_serving` and `A_start_before_the_time_keeps_the_data`.
  - `A_reset_without_the_mark_erases_nothing`: delete the row, call `RunNowAsync` → throws, counts unchanged.
  - `A_seeding_that_failed_is_retried`: `SeedingPending = true` and the demo users missing → the next `RunIfDueAsync` seeds and clears it without erasing.
  - `Old_sessions_end`: a token from before the reset gets 401 on `/api/auth/me`.
  - `Two_resets_at_once_run_one_after_the_other_and_leave_one_clean_demo`.
  - `A_reset_during_purchases_leaves_a_clean_demo`: 20 parallel holds while it runs; each answers without hanging, and afterwards no reservation or order refers to an erased user.
  - `Requests_wait_outside_while_it_resets`: with the pause on, `/api/movies` is 503 with `Retry-After: 10`; `/health` and `/api/demo` are 200; after it, 200. The pause ends too when the reset throws.
  - `[Theory] The_key_is_required`: mode off → 404; no key set → 404; missing or wrong header → 401; right key → 204 and the data is reset. The endpoint uses the auth rate limit policy.
- [ ] **Step 2: Run** `dotnet test --filter-class "*DemoResetTests"`. Expected: FAIL to build (`DemoReset` missing).
- [ ] **Step 3: Implement.** One `SemaphoreSlim` in `DemoReset` serialises resets and the history seeding. The erase is one transaction: `SET LOCAL lock_timeout = '10s'`, the advisory lock, the mark re-read (`FOR UPDATE`), one `TRUNCATE` naming every erased table (no `CASCADE`, so a forgotten reference fails), insert `DefaultTicketTypes.All()`, set `LastResetAt` and `SeedingPending = true`. Use a new scope per phase so no tracked entity survives. The key is compared with `CryptographicOperations.FixedTimeEquals` over SHA-256 hashes. The timer ticks every minute; a failure is logged and never stops the host.
- [ ] **Step 4: Run** the class, then the whole API suite. Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): reset the public demo every day and on demand`

### Task 3: Rules for visitors

**Files:**
- Create: `Demo/DemoPrivacy.cs`
- Modify: `Users/StaffAccounts.cs`, `Users/UserQueries.cs`, `Controllers/AdminOrdersController.cs`, `Emails/AdminEmailQueries.cs`, `Controllers/AdminMoviesController.cs`, `Controllers/AuthController.cs`
- Test: `api/tests/Seatline.Api.Tests/DemoVisitorTests.cs`

**Interfaces — Produces:** singleton `DemoPrivacy` with `[return: NotNullIfNotNull] string? Show(string? email)`; the same address when the mode is off.

- [ ] **Step 1: Write the failing tests**
  - `[Theory] Hides`: `marta@gmail.com` → `m•••@gmail.com`; `m@gmail.com` → `•••@gmail.com`; `admin@seatline.dev`, `ADMIN@seatline.dev` and `audience-1@seatline.invalid` unchanged; null → null.
  - `No_box_office_answer_contains_a_visitor_email`: a registered customer with an online order, a staff account and a counter sale with an email. The raw bodies of `GET users`, `POST users`, `PUT users/{id}/role`, `GET orders?email=`, `GET orders?code=`, `POST orders/{id}/cancel`, `GET emails`, `GET emails/{id}`, `GET activity`, `GET sales.csv` contain none of the three addresses.
  - `Searching_part_of_a_hidden_email_finds_nothing`: `marta@g` → no account; the whole address (any case) → the account; `Marta` by name → the account; `admin@` → the demo admin.
  - `With_the_mode_off_emails_are_whole`, through the same endpoints.
  - `Only_site_posters`: an https poster → 400 on create and update; `/posters/glass-orchard.svg` → 201; with the mode off https → 201.
  - `Wrong_passwords_never_lock_a_demo_account`: 6 wrong for `admin@seatline.dev`, then the right one → 200. A registered visitor's account still locks after 5, and with the mode off the demo account does too.
- [ ] **Step 2: Run** `dotnet test --filter-class "*DemoVisitorTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.** Hide at the point where each DTO is built. Demo accounts are `DatabaseInitializer.DemoAccounts`.
- [ ] **Step 4: Run** the class, then the whole API suite. Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): hide visitor emails and limit what a public demo accepts`

### Task 4: The web tells visitors

**Files:**
- Create: `web/src/lib/demo.ts`, `web/src/components/DemoStrip.tsx`, `web/src/components/DemoDataWarning.tsx`
- Modify: `components/Layout.tsx`, `pages/admin/StaffForm.tsx`, `pages/admin/SellPage.tsx`, `pages/admin/MovieForm.tsx`, `i18n/en.ts`, `i18n/es.ts`
- Test: `lib/demo.test.ts`, `components/DemoStrip.test.tsx`, `DemoStrip.es.test.tsx`, and the three forms' tests

**Interfaces:**
- Consumes: `GET /api/demo`.
- Produces: `useDemo(): { publicDemo: boolean; resetEveryHours: number | null; nextResetAt: string | null }`; everything false or null while loading and on error.

- [ ] **Step 1: Write the failing tests**
  - The strip shows the exact EN and ES sentences for 24 h, and "every 12 hours" / "cada 12 horas" for 12.
  - It renders nothing when the mode is off, while loading, and when the request fails.
  - It is a labelled region before the header; the "Skip to content" link is still the first focusable element.
  - `StaffForm` and the counter sale email field show the exact warning only in the public demo, associated through `aria-describedby`.
  - `MovieForm` in the public demo rejects an https poster with "Poster must be one of the site's own, such as /posters/glass-orchard.svg" / "El póster debe ser uno de la web, por ejemplo /posters/glass-orchard.svg"; otherwise https is still accepted.
- [ ] **Step 2: Run** `npx vitest run` in `web/`. Expected: the new tests FAIL.
- [ ] **Step 3: Implement.** The query refetches once when `nextResetAt` passes, so the strip never shows a past time for long. No red or animated banner: quiet text on the page's own colours.
- [ ] **Step 4: Run** `npx vitest run`, `npx tsc -b`, `npm run lint`, `npm run format:check`. Expected: all pass.
- [ ] **Step 5: Commit** `feat(web): tell visitors about the public demo and its reset`

### Task 5: Configuration, docs and a full rehearsal

**Files:**
- Create: `docker-compose.demo.yml` (project `seatline-demo`)
- Modify: `docker-compose.yml`, `.env.example`, `render.yaml`, `docs/deployment.md`, `README.md`

- [ ] **Step 1: Configuration.** `docker-compose.demo.yml` sets `Demo__Public: "true"`, `Demo__ResetKey: ${DEMO_RESET_KEY:-}`, `Email__Enabled: "false"`, empty Stripe keys. `render.yaml`: `Demo__Public "true"`, `Demo__ResetHours "24"`, `Demo__ResetKey generateValue: true`; remove the Stripe keys, which the mode refuses. The default compose file does not change behaviour.
- [ ] **Step 2: Rehearse** on the throwaway stack (dev stopped with `docker compose stop`, started again after; `-p seatline-demo down -v` at the end), in the browser:
  1. First start: strip visible; the three demo accounts sign in.
  2. As the box office: cancel a screening, create a staff account, rename a film.
  3. Reset with the key; the film, the screening and the accounts are back, and the browser lands on sign-in at the next action.
  4. Set `LastResetAt` 25 h back in the database and restart: the log shows a reset before the API serves.
  5. Note how long the reset pauses requests. Screenshots at 1280 and 375 px, light and dark, of home and "Add staff member".
- [ ] **Step 3: Docs.** README: "Public demo mode" (what resets, what is hidden, how to rehearse it), endpoints, settings; keep "There is no public demo" until there is one. `docs/deployment.md`: the three settings, that the database must be new, how to reset on demand with one command, and replace the "public by design" warning and the move-to-real-staff steps with: a real cinema starts on a new database with `Demo__Public` off.
- [ ] **Step 4: Run** the end-to-end suite on a fresh `seatline-e2e` stack. Expected: 10 passed (the mode is off there).
- [ ] **Step 5: Commit** `docs: describe the public demo mode` and `chore: prepare the public demo configuration`
