# Block 10d: Users and Roles Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Users tab where the box office creates staff, changes roles and turns accounts on or off, effective on the next request.

**Architecture:** `AppUser` gains a session version that travels in the JWT and is compared on every authenticated request. All staff changes go through one service, in a transaction under one advisory lock that also rereads the actor. The web tab follows `CouponsPage`/`CouponForm`.

**Tech Stack:** .NET 10, ASP.NET Core Identity, EF Core + Npgsql, xUnit v3 + Testcontainers; React 19, TanStack Query, react-hook-form + zod, Vitest; Playwright.

**Spec:** docs/superpowers/specs/2026-12-22-block-10d-users-roles-design.md

## Global Constraints

- No new NuGet or npm dependency. Exactly one migration.
- Roles are the constants in `Roles`: `customer`, `admin`, `validator`. An account has exactly one after a change.
- 409 bodies carry `reason`: `own_account`, `demo_account`, `email_taken`.
- Page size 50. Order: admin, validator, customer, then display name, then id.
- Passwords are never logged, returned or written to activity. Emails are not written to activity.
- Every web text exists in `en.ts` and `es.ts`. Dates in cinema time (Europe/Madrid).
- Code, docs and commits in English. Conventional Commits, no attribution trailers. New files mode 100644. No push.
- Never `docker compose down -v` on the default project; only on `seatline-e2e`.

## Review Focus

1. A person whose role changed signs in again on one device while an old device still holds its old refresh token: the new session must survive (Task 1).
2. Two admins demote each other at the same moment: exactly one succeeds and one active admin remains (Task 2).
3. A sign-in that is in flight while the account is deactivated must not write the old account state back (Task 2).
4. Searching for `%` or `_` must match those characters, not everything (Task 3).
5. An admin demoted while the panel is open lands on the sign-in page, not on a broken tab (Task 5).

---

### Task 1: Sessions that can be closed

**Files:**
- Modify: `api/src/Seatline.Api/Data/AppUser.cs`, `Auth/TokenService.cs`, `Auth/AuthContracts.cs`, `Controllers/AuthController.cs`, `Program.cs` (all under `api/src/Seatline.Api`)
- Create: `api/src/Seatline.Api/Auth/SessionValidator.cs`, migration `AddUserSessionState`
- Test: `api/tests/Seatline.Api.Tests/SessionTests.cs`

**Interfaces:**
- Produces:
  - `AppUser.SessionVersion` (`int`, default 0), `AppUser.DeactivatedAt`, `AppUser.LastSeenAt` (`DateTimeOffset?`)
  - `AuthConstants.SessionVersionClaim = "sv"`
  - `static Task<bool> SessionValidator.IsCurrentAsync(AppDbContext db, ClaimsPrincipal user, CancellationToken ct)`
  - `Task TokenService.CloseSessionsAsync(Guid userId, CancellationToken ct)`: raises `SessionVersion`, deletes the account's refresh tokens; joins the caller's transaction

- [ ] **Step 1: Write the failing tests** in `SessionTests` (throwaway users from `TestUsers`, sign-in through `factory.LoginAsync`):
  - `Closing_sessions_rejects_the_access_token_at_once`: `GET /api/auth/me` is 200, then `CloseSessionsAsync`, then 401.
  - `Closing_sessions_rejects_the_refresh_token`: `POST /api/auth/refresh` is 401.
  - `An_old_device_does_not_end_the_new_session`: sign in (A), close sessions, sign in (B), refresh with A's token is 401, refresh with B's token is 200.
  - `A_deactivated_account_cannot_sign_in`: with `DeactivatedAt` set, the right password gives 401 with title `Account deactivated`; a wrong password gives 401 with title `Invalid credentials`.
  - `A_deactivated_account_cannot_refresh_or_use_its_token`: both 401.
  - `A_token_without_a_session_version_is_rejected`: a token signed with the test key, without `sv`, gives 401.
  - `Signing_in_and_refreshing_record_the_last_access`: `LastSeenAt` is null before the first sign-in, set after it, and not earlier after a refresh.
  - `An_anonymous_endpoint_still_answers_a_closed_session`: `GET /api/movies` with the closed token is 200.
- [ ] **Step 2: Run** `cd api && dotnet test --filter-class "*SessionTests"`. Expected: FAIL (members missing).
- [ ] **Step 3: Add the columns and the migration** with `dotnet ef migrations add AddUserSessionState -o Data/Migrations`. `SessionVersion` has database default 0.
- [ ] **Step 4: Implement.**
  - `BuildResponse` adds the `sv` claim. In `IssueAsync` and `RefreshAsync` the version must be read before the roles, so a concurrent change yields a rejected token and never an old role with the new version.
  - `JwtBearerEvents.OnTokenValidated` calls `SessionValidator.IsCurrentAsync` and `context.Fail(...)` when false. One no-tracking query by primary key.
  - `RefreshAsync` returns null when `DeactivatedAt` is set. `Login` checks it after the password succeeded.
  - `LastSeenAt` is written with `ExecuteUpdateAsync` on that column only.
- [ ] **Step 5: Run** the class, then the whole suite with `dotnet test`. Expected: PASS.
- [ ] **Step 6: Commit** `feat(api): close a user's sessions at once and block deactivated accounts`

### Task 2: Staff changes

**Files:**
- Create: `api/src/Seatline.Api/Users/UserContracts.cs`, `api/src/Seatline.Api/Users/StaffAccounts.cs`, `api/src/Seatline.Api/Controllers/AdminUsersController.cs`
- Modify: `Activity/ActivityActions.cs`, `Reservations/AdvisoryLocks.cs`, `Program.cs`, `Controllers/AdminActivityController.cs` (category list in the doc comment)
- Test: `api/tests/Seatline.Api.Tests/AdminUsersTests.cs`, `RoleAccessTests.cs`

**Interfaces:**
- Consumes: `TokenService.CloseSessionsAsync`, `AppUser.DeactivatedAt`.
- Produces:
  - `record AdminUserDto(Guid Id, string DisplayName, string Email, string Role, bool Active, DateTimeOffset CreatedAt, DateTimeOffset? LastSeenAt, string? Locked)`; `Locked` is `"self"`, `"demo"` or null, `self` first
  - `record CreateStaffRequest(string Email, string Password, string DisplayName, string Role)` with the limits of `RegisterRequest`; `record ChangeRoleRequest(string Role)`
  - `POST /api/admin/users` 201, `PUT /api/admin/users/{id}/role` 200, `POST /api/admin/users/{id}/deactivate` and `/activate` 200, each returning `AdminUserDto`
  - `AdvisoryLocks.StaffChanges()`
  - Actions `user.created`, `user.role_changed`, `user.deactivated`, `user.activated`; category `users`
  - `StaffAccounts.LockFor(Guid actorId, AppUser user)` returning the `Locked` value, reused by Task 3

- [ ] **Step 1: Write the failing tests** in `AdminUsersTests`:
  - `Creates_door_staff_who_can_sign_in_and_validate`: 201, role `validator`, active; the new account signs in and `POST /api/door/validate` gives 404 (past authorization).
  - `Creating_refuses` (theory): role `customer` 400, role `boss` 400, password `short` 400, password `alllowercase1` 400, invalid email 400; an existing email in another case 409 `email_taken`.
  - `Changing_the_role_applies_on_the_next_request`: a signed-in customer promoted to `admin` gets 401 with the old token; after signing in again, `GET /api/admin/screenings` is 200 and `Roles` is exactly `["admin"]`.
  - `Deactivating_and_reactivating`: old token 401 and sign-in 401 while off; sign-in 200 after `activate`; orders of the account are unchanged.
  - `Nobody_changes_their_own_account`: role and deactivate give 409 `own_account`.
  - `Demo_accounts_are_locked` (theory over the three): a created admin gets 409 `demo_account` for role, deactivate and activate.
  - `Repeating_a_change_does_nothing`: same role, and deactivate twice: 200, no second activity entry, and for the same role the person's token still works.
  - `Two_admins_demoting_each_other_leave_one`: two created admins, both `PUT .../role` in parallel, repeated 10 times with new pairs. Exactly one is 200; the other is 401 or 403; exactly one of the pair is still admin.
  - `A_stale_identity_save_cannot_undo_a_deactivation`: load the user through a `UserManager` in one scope, deactivate through the API, then `UpdateAsync` the loaded copy: it fails with `ConcurrencyFailure` and `DeactivatedAt` stays set.
  - `Each_change_writes_one_entry`: the four codes with data `{role}`, `{from,to}`, `{}`, `{}`, label = display name, actor = the admin; no entry contains the email or the password; category `users` returns them.
  - `An_unknown_account_is_404` for the three id routes.
  - `RoleAccessTests`: all four routes give 403 to customer and validator, 401 without a token.
- [ ] **Step 2: Run** `dotnet test --filter-class "*AdminUsersTests"`. Expected: FAIL (404).
- [ ] **Step 3: Implement `StaffAccounts`.** Every change, creation included: begin transaction, take `StaffChanges()`, reread the actor (active and admin, otherwise 403), load the target, apply locks (`own_account` before `demo_account`), change, `CloseSessionsAsync` for role change and deactivation, add the activity entry, commit.
  - Identity saves whole rows guarded by `ConcurrencyStamp`, so every write to `DeactivatedAt` or `SessionVersion` also renews `ConcurrencyStamp`. Put the renewal in `CloseSessionsAsync` too.
  - Creation uses `UserManager` inside the transaction. `DuplicateUserName`/`DuplicateEmail` and a unique violation map to `email_taken`; other Identity errors to a 400 validation problem.
  - Demo emails come from `DatabaseInitializer.DemoAccounts`, compared by normalized email, only when `Seed:DemoUsers` is on.
- [ ] **Step 4: Run** the class, `RoleAccessTests`, then the whole suite. Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): create staff, change roles and deactivate accounts`

### Task 3: The list

**Files:**
- Create: `api/src/Seatline.Api/Users/UserQueries.cs`
- Modify: `Users/UserContracts.cs`, `Controllers/AdminUsersController.cs`, `Program.cs`
- Test: `api/tests/Seatline.Api.Tests/AdminUserListTests.cs`, `RoleAccessTests.cs`

**Interfaces:**
- Consumes: `AdminUserDto`, `StaffAccounts.LockFor`.
- Produces: `GET /api/admin/users?search=&role=&page=` returning `record AdminUserPageDto(IReadOnlyList<AdminUserDto> Users, int Total, int Page, int PageSize)`. `page` starts at 1 and defaults to 1.

- [ ] **Step 1: Write the failing tests** (scope each with a unique marker in the display name and search for it):
  - `Lists_staff_first_then_by_name`: a customer "A", a validator "B" and an admin "C" come back C, B, A.
  - `Searches_name_and_email_ignoring_case_and_outer_spaces`.
  - `Percent_and_underscore_are_plain_characters`: `100%` finds only the account containing it; `a_b` does not find `axb`.
  - `Filters_by_role`; an unknown role is 400.
  - `Pages_by_50`: 51 accounts give 50 and 1 with total 51 and no repeats; page 0 is 400; a page past the end is empty with the right total.
  - `Marks_own_and_demo_accounts`: the caller `admin@seatline.dev` is `self`, `validator@seatline.dev` is `demo`, others null.
  - `Shows_state_and_last_access`: inactive account `Active` false; never signed in `LastSeenAt` null.
  - `RoleAccessTests`: 200 admin, 403 customer and validator, 401 without a token.
- [ ] **Step 2: Run** `dotnet test --filter-class "*AdminUserListTests"`. Expected: FAIL.
- [ ] **Step 3: Implement `UserQueries.PageAsync(Guid actorId, string? search, string? role, int page, CancellationToken ct)`.** `EF.Functions.ILike` with `\`, `%` and `_` escaped; a constant number of queries per page.
- [ ] **Step 4: Run** the class, then the whole suite. Expected: PASS.
- [ ] **Step 5: Commit** `feat(api): list accounts with search and role filter`

### Task 4: Activity and sign-in texts

**Files:**
- Modify: `web/src/lib/activity.ts`, `web/src/lib/errors.ts`, `web/src/pages/LoginPage.tsx`, `web/src/i18n/en.ts`, `web/src/i18n/es.ts`
- Test: `web/src/lib/activity.test.ts`, `web/src/lib/errors.test.ts`

**Interfaces:**
- Consumes: the four action codes with their data, and title `Account deactivated`.
- Produces: `users` in `ACTIVITY_CATEGORIES`; `t.errors.deactivated`; sentence arguments `role`, `from`, `to` as translated role names. `to` is already used by `email.*` entries as an address: translate it only for `user.role_changed`.

- [ ] **Step 1: Write the failing tests** with these exact sentences (roles from `t.roles`):

| Code | Spanish | English |
|---|---|---|
| `user.created` | `Daniel dio de alta a Ana (Control de acceso)` | `Daniel added Ana (<t.roles.validator>)` |
| `user.role_changed` | `Daniel cambió el rol de Ana: Cliente → Taquilla` | `Daniel changed Ana's role: <customer> → <admin>` |
| `user.deactivated` | `Daniel desactivó la cuenta de Ana` | `Daniel deactivated Ana's account` |
| `user.activated` | `Daniel reactivó la cuenta de Ana` | `Daniel reactivated Ana's account` |

  An unknown role code is shown as logged. `email.retried` still shows its address. The kind filter reads `Usuarios` / `Users`. A 401 titled `Account deactivated` gives `Esta cuenta está desactivada. Habla con la taquilla.` / `This account is deactivated. Ask the box office.` on the sign-in page.
- [ ] **Step 2: Run** `cd web && npx vitest run src/lib`. Expected: FAIL.
- [ ] **Step 3: Implement.** `loginErrorMessage` handles the title next to `Account locked`.
- [ ] **Step 4: Run** `npx vitest run && npx tsc -b && npx oxlint`. Expected: PASS, no warnings.
- [ ] **Step 5: Commit** `feat(web): show account changes in the activity log`

### Task 5: The Users tab

**Files:**
- Create: `web/src/lib/users.ts`, `web/src/pages/admin/UsersPage.tsx`, `web/src/pages/admin/StaffForm.tsx`, `web/src/pages/admin/RoleForm.tsx`
- Modify: `web/src/App.tsx`, `web/src/pages/admin/AdminLayout.tsx` (last tab), `web/src/i18n/en.ts`, `web/src/i18n/es.ts`
- Test: `web/src/lib/users.test.ts`, `web/src/pages/admin/UsersPage.test.tsx`, `web/src/pages/admin/UsersPage.es.test.tsx`, `web/src/lib/api.test.ts`

**Interfaces:**
- Consumes: the endpoints of Tasks 2 and 3.
- Produces: `usersApi.{list, create, changeRole, deactivate, activate}`, `userQueryKeys`, `staffSchema`, `userRefusal(error): 'own_account' | 'demo_account' | 'email_taken' | null`; route `/admin/users`; `t.users`, `t.admin.users`.

- [ ] **Step 1: Write the failing tests:**
  - Rows show name, email, translated role, state, creation date and last access; null last access reads `Nunca` / `Never`; dates are cinema time.
  - A `self` row shows `Tu cuenta` / `Your account` and a `demo` row `Cuenta de demo` / `Demo account`; neither has buttons.
  - Typing in the search asks the API once after 300 ms and returns to page 1; the role filter returns to page 1; no results shows a message and a button that clears both.
  - With 51 accounts, Next and Previous move between pages and are disabled at the ends.
  - The staff form offers only the two staff roles, states the password rules, refuses `alllowercase1` before sending, and on `email_taken` shows `Ya hay una cuenta con ese email. Búscala en la lista y cámbiale el rol.` / `An account with this email already exists. Find it in the list and change its role.`
  - The role dialog warns that the person will be signed out; choosing box office adds that it gives full access to the panel; Save is disabled while the role is unchanged.
  - Deactivating asks for confirmation (signed out, cannot sign in, tickets stay valid); refusing sends nothing.
  - A refusal shows its translated message and the list is read again.
  - `api.test.ts`: a 401 whose refresh is also 401 clears the session and notifies the listener, so `RequireAuth` goes to `/login`. If this is already covered, note it in the report instead of duplicating it.
- [ ] **Step 2: Run** `npx vitest run src/lib/users.test.ts src/pages/admin/UsersPage`. Expected: FAIL.
- [ ] **Step 3: Implement**, following `CouponsPage` and `CouponForm` (cards below `md`, table from `md`, `Dialog`, `LoadError`, labelled row buttons). The password input uses `autoComplete="new-password"`. Mutations invalidate the users list and `activityKeys.all`.
- [ ] **Step 4: Run** `npx vitest run && npx tsc -b && npx oxlint`. Expected: PASS, no warnings.
- [ ] **Step 5: Look at the tab** in the running app at 1280 px and 375 px, in Spanish and English; save screenshots for the report. No horizontal page scroll; long emails wrap.
- [ ] **Step 6: Commit** `feat(web): add the Users tab`

### Task 6: End-to-end test and README

**Files:**
- Create: `e2e/tests/users.spec.ts`
- Modify: `README.md`

- [ ] **Step 1: Write the test** `admin adds door staff, who loses access as soon as the account is deactivated`: the admin creates an account with a unique email in the Users tab; in a second browser context that person signs in and opens `/door`; the admin deactivates the account; the person's next door validation ends on the sign-in page; signing in shows `This account is deactivated. Ask the box office.`; the Activity tab shows both entries.
- [ ] **Step 2: Run** the whole e2e suite on a fresh `seatline-e2e` stack as the README describes, then take that stack down. Expected: PASS.
- [ ] **Step 3: Update the README**: a "Users and roles" section (rules, locks, how a change takes effect, the live connection limit, no password reset), "How auth works" (`sv` check), the endpoints and admin pages lists, and the roadmap (10d and block 10 done with the date).
- [ ] **Step 4: Commit** `test(e2e): cover staff accounts` and `docs: describe users and roles`
