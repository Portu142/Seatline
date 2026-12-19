# Block 10b Activity Log and Failed Emails Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An admin Activity tab that lists who created, changed or cancelled what, and an admin Emails tab that lists
failed and retrying emails and retries failed cancellation notices, both with demo content.

**Architecture:**
- The API gets an append-only `ActivityEntry` table. Each recorded action adds its entry to the same `DbContext`
  before its own `SaveChanges`/commit, through one helper (`ActivityLog`). The order cancels write theirs inside
  `PaymentEventHandler.CancelPaidAsync`.
- Two read endpoints (`/api/admin/activity`, `/api/admin/emails`) with keyset paging, a view endpoint and a retry
  endpoint for emails.
- The web gets `ActivityPage` and `EmailsPage`, which turn stored data into sentences in Spanish or English.
- A demo step seeds two failed emails and activity entries that match seeded rows.

**Tech Stack:** .NET 10, EF Core and Npgsql, xUnit v3 with Testcontainers; React 19, TypeScript, TanStack Query,
Vitest with `adminTestKit`; Playwright.

**Spec:** `docs/superpowers/specs/2026-12-19-block-10b-activity-emails-design.md`

## Global Constraints

- **No new NuGet or npm dependency.** One EF migration (`AddActivityLog`).
- **Atomicity:** an entry commits in the same transaction as the change it describes; a refused or failed action
  writes none; a save that changes nothing writes none. Entries are never updated or deleted (no endpoint does it).
- **Actor:** `ActorId` = staff user id, `ActorName` = their `DisplayName` at that moment; the system is `ActorId =
  null`, `ActorName = ""`.
- **Action codes (exact):** `movie.created`, `movie.updated`, `movie.deleted`, `screening.created`,
  `screening.cancelled`, `tariff.created`, `tariff.updated`, `tariff.activated`, `tariff.deactivated`,
  `coupon.created`, `coupon.updated`, `coupon.activated`, `coupon.deactivated`, `order.cancelled`, `counter.sold`,
  `order.auto_cancelled`, `email.retried`.
- **Categories (query value → codes):** `films` → `movie.*`; `screenings` → `screening.*`; `tariffs` → `tariff.*`;
  `coupons` → `coupon.*`; `orders` → `order.*` and `counter.*`; `emails` → `email.*`.
- **`Data` JSON (camelCase, exact keys):**
  - `*.updated`: `{ "changes": [ { "field", "before", "after" } ] }`; `before`/`after` are string, number, bool or
    null; for `synopsis` and `posterUrl` (and any long text) both are null. `field` is the request DTO property name
    in camelCase.
  - `movie.created`, `movie.deleted`, `tariff.*` (non-updated), `coupon.*` (non-updated): `{}` (the name is
    `SubjectLabel`).
  - `screening.created`: `{ "startsAt": ISO instant, "auditorium": name }`, label = film title.
  - `screening.cancelled`: `{ "startsAt", "orders": int, "amount": number }`, label = film title.
  - `order.cancelled`: `{ "seats": int, "amount": number, "whole": bool }`, label = order code.
  - `counter.sold`: `{ "seats": int, "amount": number, "method": "cash" | "card" }`, label = order code.
  - `order.auto_cancelled`: `{ "amount": number }`, label = order code.
  - `email.retried`: `{ "to": string }`, label = order code.
- **Order code:** `OrderCode.For(orderId)`.
- **Ranges:** `from`/`to` are inclusive cinema days (`ScreeningOptions.TimeZone`, via `CinemaDays`); 400 unless
  `from ≤ to` and at most 366 days (reuse `SalesRange.TryCreate`). Web default: the last 30 days ending today.
- **Paging:** 50 per page, newest first, keyset on `(At, Id)` / `(CreatedAt, Id)`; `next` is an opaque cursor string
  or null; `before=<cursor>` fetches the next page; a malformed cursor is a 400.
- **Emails list:** every `Failed` row and every `Pending` row with `Attempts ≥ 1`. Retry only a `Failed`
  `Cancellation` row: 204; 404 unknown id; 409 `email_not_failed`, `not_a_cancellation`, `email_disabled`
  (`EmailOptions.Enabled == false`).
- **Admin only:** `[Authorize(Policy = AuthPolicies.Admin)]` on every new endpoint; `RoleAccessTests` covers them.
- **Tabs:** "Actividad" / "Activity" at `/admin/activity` and "Correos" / "Emails" at `/admin/emails`, right after
  Orders, both lazy-loaded. The Emails tab label shows the failed-notice count when > 0.
- **Copy:** Spanish and English strings in `web/src/i18n/{es,en}.ts`; money via the existing euro formatter; times in
  cinema time.
- **Tests share one database** (`ApiCollection`): every API assertion on entries filters by `SubjectId` (or a fresh
  subject), never "the latest entry".
- **Process:** code, docs and commits in English; Conventional Commits with no trailers; new files mode 100644; no
  `git stash`; never `docker compose down -v` on the default project.

## Review Focus

1. Two admins press Retry on the same notice at once: exactly one 204, the other 409 `email_not_failed`, one
   `email.retried` entry (Task 4).
2. An admin saves a film, tariff or coupon without changing anything: no entry (Task 1).
3. The box office presses Cancel twice on the same screening: one `screening.cancelled` entry (Task 2).
4. The sweeper reports the same undeliverable confirmation twice: one `order.auto_cancelled` entry (Task 2).
5. An action at 23:30 Madrid time on the last day of a range is listed when that day is `to`, including across the
   October DST change (Task 3).

---

### Task 1: Activity entry, helper and catalog actions

**Files:**
- Create: `api/src/Seatline.Api/Activity/ActivityEntry.cs`, `api/src/Seatline.Api/Activity/ActivityLog.cs`,
  `api/src/Seatline.Api/Activity/ActivityActions.cs`, migration `AddActivityLog`
- Modify: `Data/AppDbContext.cs`, `Controllers/AdminMoviesController.cs`, `Controllers/AdminTicketTypesController.cs`,
  `Controllers/AdminCouponsController.cs`
- Test: `api/tests/Seatline.Api.Tests/ActivityCatalogTests.cs`

**Interfaces:**
- Produces:
  - `ActivityEntry { Guid Id; DateTimeOffset At; Guid? ActorId; string ActorName; string Action; Guid? SubjectId;
    string SubjectLabel; string Data /* jsonb */ }`, `DbSet<ActivityEntry> ActivityEntries`, indexes on `At` and
    `(ActorId, At)`.
  - `ActivityActions` constants for every code in Global Constraints, plus
    `IReadOnlyList<string> ForCategory(string category)` (null for an unknown category).
  - `record ActivityActor(Guid? Id, string Name)` with `static ActivityActor System`.
  - `static Task<ActivityActor> ActivityLog.ActorAsync(AppDbContext db, ClaimsPrincipal user, CancellationToken ct)`
    (reads `DisplayName` of `user.GetUserId()`).
  - `static void ActivityLog.Add(AppDbContext db, ActivityActor actor, string action, Guid? subjectId,
    string subjectLabel, object? data, DateTimeOffset at)` (serializes `data` camelCase; `{}` when null).
  - `static IReadOnlyList<ActivityChange> ActivityLog.Diff(params (string Field, object? Before, object? After,
    bool Redact)[] fields)` returning only fields whose values differ; `record ActivityChange(string Field,
    object? Before, object? After)`.

- [ ] **Step 1: Write failing tests** in `ActivityCatalogTests` (read entries with `factory.WithDbAsync`, filtered by
  `SubjectId`):
  - `Creating_a_movie_records_movie_created` — one entry, `Action == "movie.created"`, `ActorName == "Daniel Ruiz"`,
    `SubjectLabel` = the title, `ActorId` = the admin's id.
  - `Updating_a_movie_records_only_changed_fields` — change title and duration: `changes` has exactly `title` and
    `durationMinutes` with before/after values; changing the synopsis adds `{ field: "synopsis", before: null,
    after: null }`.
  - `Saving_a_movie_unchanged_records_nothing`.
  - `Deleting_a_movie_records_movie_deleted`.
  - `Refused_movie_create_records_nothing` (invalid request → 400, no entry with that title).
  - Same four shapes for tariffs (`tariff.created/updated/activated/deactivated`, unchanged save → nothing) and
    coupons (`coupon.*`, label = upper-case code).
- [ ] **Step 2: Run** `dotnet test --filter ActivityCatalogTests` → fails to compile (`ActivityEntries` missing).
- [ ] **Step 3: Implement** the entity, migration, helper and the calls in the three controllers, each `Add` before
  the existing `SaveChangesAsync`. Activate/deactivate that does not change the flag writes nothing.
- [ ] **Step 4: Run** `ActivityCatalogTests` and `SchemaTests` → pass; full API suite green.
- [ ] **Step 5: Commit** `feat(api): record catalog changes in an activity log`.

### Task 2: Screening, counter and order actions

**Files:**
- Modify: `Controllers/AdminScreeningsController.cs`, `Payments/CounterSaleService.cs`,
  `Payments/PaymentEventHandler.cs`, `Controllers/AdminOrdersController.cs`
- Test: `api/tests/Seatline.Api.Tests/ActivityOrderTests.cs`

**Interfaces:**
- Consumes: Task 1's `ActivityLog`, `ActivityActor`, `ActivityActions`.
- Produces: `PaymentEventHandler.CancelByBoxOfficeAsync(Guid orderId, IReadOnlyCollection<Guid>? ticketIds,
  ActivityActor actor, CancellationToken ct)` and the whole-order overload `CancelByBoxOfficeAsync(Guid orderId,
  ActivityActor actor, CancellationToken ct)`: the box office path always has an actor, so both overloads gain the
  parameter and every caller (controller, tests) passes one. `CancelPaidAsync` gains `ActivityActor? actor` (null
  for customer and screening cancels).

- [ ] **Step 1: Write failing tests** in `ActivityOrderTests`:
  - `Creating_a_screening_records_screening_created` — label = film title, `data.startsAt`, `data.auditorium`.
  - `Cancelling_a_screening_records_orders_and_amount` — screening with 2 Paid online orders and 1 counter order:
    `data.orders == 3`, `data.amount` = sum of their not-cancelled tickets' `PaidPrice`.
  - `Cancelling_a_screening_twice_records_one_entry`.
  - `Counter_sale_records_counter_sold` — label = order code, `seats`, `amount`, `method == "cash"`.
  - `Box_office_whole_cancel_records_order_cancelled` — `whole == true`, `amount` = the refund record's amount.
  - `Box_office_partial_cancel_records_seats` — `whole == false`, `seats == 1`.
  - `Refused_box_office_cancel_records_nothing` (screening started → 409).
  - `Customer_cancel_records_nothing`.
  - `Undeliverable_email_records_one_system_entry_even_when_reported_twice` — call
    `HandleEmailUndeliverableAsync` twice: one `order.auto_cancelled`, `ActorId == null`.
  - `Undeliverable_email_of_a_counter_order_records_nothing`.
- [ ] **Step 2: Run** `dotnet test --filter ActivityOrderTests` → fails.
- [ ] **Step 3: Implement.** Screening entries in the existing transactions of `Create` and `Cancel` (the cancel's
  snapshot counts Paid orders of the screening, online and counter, before the background cascade starts; only the
  call that changes the status writes). Counter entry inside `SellAsync`'s transaction. In `CancelPaidAsync`, add
  the entry just before its commit when the order moves out of Paid and the reason is `BoxOfficeCancelled` (with
  the passed actor) or `EmailUndeliverable` (system); `amount` = the refund record's `Amount`.
- [ ] **Step 4: Run** the new tests plus `BoxOfficeOrderCancelTests`, `EmailUndeliverableTests`,
  `ScreeningCancelRefundTests`, `CounterSaleTests`, `SweeperTests` → pass; full suite green.
- [ ] **Step 5: Commit** `feat(api): record screening, counter and order actions`.

### Task 3: Activity list endpoint

**Files:**
- Create: `api/src/Seatline.Api/Activity/ActivityQueries.cs`, `ActivityContracts.cs`,
  `Controllers/AdminActivityController.cs`
- Modify: `api/tests/Seatline.Api.Tests/RoleAccessTests.cs`
- Test: `api/tests/Seatline.Api.Tests/ActivityListTests.cs`

**Interfaces:**
- Produces: `GET /api/admin/activity?from&to&actor&category&before` →
  `ActivityPageDto(IReadOnlyList<ActivityEntryDto> Entries, string? Next, IReadOnlyList<ActivityActorDto> Actors)`;
  `ActivityEntryDto(Guid Id, DateTimeOffset At, Guid? ActorId, string ActorName, string Action, Guid? SubjectId,
  string SubjectLabel, JsonElement Data)`; `ActivityActorDto(Guid? Id, string Name)`. `actor` is a user id or
  `system`; `Actors` lists distinct actors in the range ignoring the actor/category filters, system included when
  present.

- [ ] **Step 1: Write failing tests** (each creates its own entries directly in the DB with a unique far-past date
  range so the shared database does not interfere):
  - `Lists_newest_first_and_pages_by_50` — 51 entries: first page 50 with `Next`, second page 1 with `Next == null`,
    no duplicates or gaps, entries with the same `At` ordered by `Id`.
  - `Filters_by_actor_including_system`, `Filters_by_category` (`orders` returns `order.*` and `counter.sold`).
  - `Includes_the_last_cinema_day_late_evening` — entry at 2026-10-25 23:30 Europe/Madrid listed for
    `to=2026-10-25`, excluded for `to=2026-10-24`.
  - `Actors_list_ignores_actor_and_category_filters`.
  - `Keeps_the_name_at_the_time` — rename the user after the entry; `ActorName` unchanged.
  - `Rejects_bad_ranges_categories_and_cursors_with_400`.
  - `RoleAccessTests`: door and customer get 403 on `/api/admin/activity`.
- [ ] **Step 2: Run** → fails (404).
- [ ] **Step 3: Implement** the query and controller.
- [ ] **Step 4: Run** → pass; full suite green.
- [ ] **Step 5: Commit** `feat(api): list the activity log with filters`.

### Task 4: Admin emails API

**Files:**
- Create: `api/src/Seatline.Api/Emails/AdminEmailQueries.cs`, `AdminEmailContracts.cs`,
  `Controllers/AdminEmailsController.cs`
- Modify: `RoleAccessTests.cs`
- Test: `api/tests/Seatline.Api.Tests/AdminEmailsTests.cs`

**Interfaces:**
- Consumes: Task 1's `ActivityLog`.
- Produces:
  - `GET /api/admin/emails?before` → `AdminEmailPageDto(IReadOnlyList<AdminEmailDto> Emails, string? Next,
    int FailedNotices)`.
  - `AdminEmailDto(Guid Id, DateTimeOffset CreatedAt, string To, string Kind /* confirmation|cancellation */,
    string State /* failed|retrying */, int Attempts, int MaxAttempts, DateTimeOffset? NextAttemptAt,
    string? LastError, Guid OrderId, string OrderCode, string Outcome /* refunded|kept|notTold|retrying */)`.
    Outcome: retrying when Pending; failed confirmation → `refunded` if the order is Refunding/Refunded/Cancelled,
    else `kept`; failed cancellation → `notTold`.
  - `GET /api/admin/emails/count` → `{ failedNotices: int }` (Failed cancellation rows).
  - `GET /api/admin/emails/{id}` → the existing `OrderEmailDto` shape for any row with a rendered body (QR
    placeholders replaced as in `OrdersController.Email`; extract that replacement into a shared helper); 404 when
    unknown or body null.
  - `POST /api/admin/emails/{id}/retry` → 204 / 404 / 409 codes from Global Constraints.

- [ ] **Step 1: Write failing tests:**
  - `Lists_failed_and_retrying_but_not_sent_notsent_or_withdrawn`.
  - `Outcome_reflects_the_order` — failed confirmation of a Refunded order → `refunded`; of a Paid counter order →
    `kept`; failed cancellation → `notTold`; Pending with 2 attempts → `retrying` with `NextAttemptAt`.
  - `Count_is_failed_cancellation_notices_only`.
  - `View_serves_any_kind_with_qr_images` and `View_of_an_unrendered_row_is_404`.
  - `Retry_resets_the_row_and_records_email_retried` — Status Pending, Attempts 0, NextAttemptAt ≈ now,
    LeaseUntil null; one `email.retried` with `data.to`.
  - `Retry_of_a_confirmation_is_409_not_a_cancellation`, `Retry_of_a_non_failed_row_is_409_email_not_failed`,
    `Retry_with_email_disabled_is_409_email_disabled` (factory override `Email:Enabled=false`),
    `Retry_of_unknown_id_is_404`.
  - `Concurrent_retries_succeed_once` — two parallel POSTs: one 204, one 409, one entry.
  - `RoleAccessTests`: door/customer 403 on the four endpoints.
- [ ] **Step 2: Run** → fails.
- [ ] **Step 3: Implement.** The retry is one transaction: conditional `ExecuteUpdate` where `Status == Failed &&
  Kind == Cancellation`; zero rows → read the row to choose 404 / 409 code; one row → add the entry and commit.
- [ ] **Step 4: Run** → pass; full suite green.
- [ ] **Step 5: Commit** `feat(api): list failed emails and retry cancellation notices`.

### Task 5: Demo failed emails and activity

**Files:**
- Create: `api/src/Seatline.Api/Data/DemoActivitySeeder.cs`
- Modify: `Data/DemoHistoryService.cs` (run it after the history step), README demo-data paragraph
- Test: `api/tests/Seatline.Api.Tests/DemoActivityTests.cs`

**Interfaces:**
- Consumes: Task 1 helper; the seeded data of `DemoCatalogSeeder` / `DemoSalesSeeder`.
- Produces: `DemoActivitySeeder.SeedAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)` returning the
  number of entries written; a no-op when any `ActivityEntry` already exists.

- [ ] **Step 1: Write failing tests** (seed the demo into a fresh database as `DemoHistoryTests` does):
  - `Seeds_one_failed_confirmation_with_its_refunded_order` — a past online order: confirmation `Failed`,
    `Attempts == 6`, `LastError` starts with `550`, order Refunded with a Succeeded refund record of reason
    `EmailUndeliverable`, its tickets Cancelled, and one `order.auto_cancelled` system entry at the failure time.
  - `Seeds_one_failed_cancellation_notice_on_a_customer_cancelled_order`.
  - `Every_seeded_entry_matches_a_row` — each `counter.sold` / `order.cancelled` / `order.auto_cancelled` label is a
    real order's code in the last 14 days, `screening.cancelled` a real cancelled screening, `tariff.created` /
    `coupon.created` a real tariff/coupon; actor of staff entries is the seeded admin.
  - `Seeding_twice_writes_nothing_new`.
  - `Overview_figures_are_unchanged_except_that_order` (revenue of the auto-cancelled order's day drops by its
    amount only).
- [ ] **Step 2: Run** → fails.
- [ ] **Step 3: Implement** the seeder; keep fresh-database startup near 4 s (it runs in the background service).
- [ ] **Step 4: Run** → pass; full suite green; `docker compose up -d --build --wait` and confirm via
  `GET /api/admin/emails` (2 rows) and `/api/admin/activity` (non-empty).
- [ ] **Step 5: Commit** `feat(api): seed demo activity and failed emails`.

### Task 6: Activity tab

**Files:**
- Create: `web/src/lib/activity.ts`, `web/src/lib/activity.test.ts`, `web/src/pages/admin/ActivityPage.tsx`,
  `ActivityPage.test.tsx`, `ActivityPage.es.test.tsx`
- Modify: `App.tsx` (route), `AdminLayout.tsx` (tab), `i18n/{es,en}.ts`, `OrdersPage.tsx` (`?code=` prefills and
  runs the code lookup)

**Interfaces:**
- Consumes: Task 3's DTOs.
- Produces: `activityApi.list(params) → Promise<ActivityPage>`, `describeEntry(entry, t, zone) → string`,
  `describeChange(change, t) → string`, `activityRange(days)`.

- [ ] **Step 1: Write failing tests:**
  - `activity.test.ts`: one sentence per action code in English (e.g. `screening.cancelled` →
    "Daniel Ruiz cancelled the 20/12 20:00 screening of Dune: 34 orders to refund, €412.50"), system actor →
    "System …", `describeChange` for a value change and for a redacted field ("changed the synopsis").
  - `ActivityPage.test.tsx`: renders rows newest first; selecting a person and a kind refetches with `actor` and
    `category`; "Load more" appends the next page; an edit row expands to "before → after"; the order code links to
    `/admin/orders?code=…`; loading, error-with-retry, empty and "no results, clear filters" states.
  - `ActivityPage.es.test.tsx`: Spanish sentence and euro format ("412,50 €").
  - `OrdersPage` test: `/admin/orders?code=ABC123` runs the code search.
- [ ] **Step 2: Run** `npx vitest run src/lib/activity.test.ts src/pages/admin/ActivityPage` → fails.
- [ ] **Step 3: Implement.** 375 px: rows stack, filters in one disclosure.
- [ ] **Step 4: Run** vitest, `npx tsc -b`, `npm run lint` → clean.
- [ ] **Step 5: Commit** `feat(web): add the activity tab`.

### Task 7: Emails tab

**Files:**
- Create: `web/src/lib/adminEmails.ts`, `adminEmails.test.ts`, `web/src/pages/admin/EmailsPage.tsx`,
  `EmailsPage.test.tsx`, `EmailsPage.es.test.tsx`
- Modify: `App.tsx`, `AdminLayout.tsx` (tab with count), `components/EmailViewerDialog.tsx` (accept a loader so
  the admin endpoint can feed it), `i18n/{es,en}.ts`

**Interfaces:**
- Consumes: Task 4's endpoints.
- Produces: `adminEmailsApi.list/count/view/retry`, `adminEmailQueryKeys`.

- [ ] **Step 1: Write failing tests:**
  - rows show recipient, kind, order code link, "3 of 6", last error shortened with full text on demand, and the
    outcome text for each of `refunded`, `kept`, `notTold`, `retrying` (with the next attempt time);
  - Retry only on failed cancellation rows; success refetches list and count; 409 `email_disabled` shows the
    "this installation does not send email" message; other 409s show "already retried";
  - "View email" opens the viewer with the admin endpoint;
  - the tab label shows "Correos (2)" / "Emails (2)" when count is 2 and no number at 0;
  - empty, loading and error states; Spanish copy.
- [ ] **Step 2: Run** → fails.
- [ ] **Step 3: Implement.** The count query refetches on window focus; no polling interval.
- [ ] **Step 4: Run** vitest, tsc, lint → clean; screenshots of both tabs at desktop and 375 px with the dev stack.
- [ ] **Step 5: Commit** `feat(web): add the emails tab with retry`.

### Task 8: README and end-to-end test

**Files:**
- Create: `e2e/tests/activity.spec.ts`
- Modify: `README.md` (section "Activity log and emails", roadmap line 10b done 19/12/2026 or the merge date)

- [ ] **Step 1: Write** `activity.spec.ts`: admin creates a coupon in the Coupons tab, opens Activity and sees
  "created the coupon <CODE>"; opens Emails and sees the empty state.
- [ ] **Step 2: Run** the e2e suite on a fresh `seatline-e2e` stack (procedure in the environment notes) → all pass;
  remove that project afterwards.
- [ ] **Step 3: Write** the README section (what is recorded, what is not, same-transaction rule, emails tab and
  retry rules, demo content) wrapped to the file's ~120 columns.
- [ ] **Step 4: Commit** `docs: describe the activity log and emails tabs` and `test(e2e): cover the activity tab`.
