# Block 10d: Users and roles — design

Status: approach and behaviour approved by Portu in conversation (22/12/2026). Lines marked **(call)** are details
settled while writing this document.

## Intent

The last part of block 10. The box office manages who is a customer, who works at the box office and who works the
door, from the panel, so the portfolio shows complete access control and not only roles set by a seeder.

## Today

- Three fixed roles: `customer`, `admin` (box office), `validator` (door).
- Staff accounts exist only because the demo seeder creates them. `POST /api/auth/register` always makes a customer.
- The role travels in the access token (15 minutes). Refresh tokens last 7 days and rotate; presenting a revoked one
  revokes every session of that user.
- Demo credentials are published in the README and on the sign-in page. There is no public deployment yet, but one is
  prepared.

## Goals

- **A Users tab** ("Usuarios" / "Users") with a search by name or email and a role filter. Each account shows name,
  email, role, active or not, creation date and last access.
- **Create staff**: name, email, role (box office or door) and an initial password. No email is sent.
- **Change the role** of any account, promoting a customer included. Its sessions close.
- **Deactivate and reactivate** an account. A deactivated account cannot sign in and its sessions close. Accounts are
  never deleted: orders and activity keep pointing at them.
- **Protections**: nobody changes their own role or deactivates themselves, the cinema never runs out of box office
  staff, and the three demo accounts cannot be touched (they show a note).
- **Activity**: every creation, role change, deactivation and reactivation writes its line.

## Non-goals

- Custom roles or per-permission settings, several roles per account, editing names or emails.
- Changing or resetting passwords, invitations by email, two-factor sign-in.
- Creating customers from the panel (customers register themselves), deleting accounts.
- Accent-insensitive search.

## Approaches

1. **A session version checked on every request (chosen).** The token carries a number; the API compares it with the
   account's on each authenticated request. A change takes effect on the next request. Cost: one primary-key read per
   authenticated request.
2. Only drop the refresh tokens. No extra read, but a dismissed employee keeps box office access for up to 15 minutes,
   which contradicts "its sessions close".
3. Server-side sessions instead of tokens. Also immediate, but rewrites authentication for no further gain here.

## Behaviour

### Sessions

- `AppUser` gains `SessionVersion` (int, default 0), `DeactivatedAt` and `LastSeenAt` (nullable instants).
- The access token carries `sv`. A token whose `sv` is missing or differs, or whose account is missing or deactivated,
  is not authenticated (401). The web already refreshes once on a 401, so tokens issued before the upgrade recover.
- Closing sessions raises `SessionVersion` and **deletes** the account's refresh tokens. They are not marked revoked:
  an old device presenting a revoked token would trigger the theft rule and end the person's new session too.
- Sign-in with the right password on a deactivated account answers 401 "Account deactivated"; with a wrong password
  it answers the usual 401, so the state is not revealed. Refresh on a deactivated account answers 401.
- `LastSeenAt` is written at sign-in, registration and refresh **(call)**. An account that never signed in shows
  "Never".
- An already open live connection keeps receiving seat and occupancy updates until it reconnects **(call)**: it
  carries no personal data, and every other request of that session fails at once.

### Rules

- Every change runs in one transaction under a single "staff changes" lock. Inside it the API rereads the actor and
  refuses with 403 when they are no longer an active admin. With "nobody touches themselves", this guarantees that
  at least one active admin always remains, two admins demoting each other at the same moment included.
- Refusals are 409 with a `reason`: `own_account`, `demo_account`, `email_taken`.
- Demo accounts are locked only while demo users are seeded (`Seed:DemoUsers`). The seeded audience is not locked.
- Saving the role an account already has, or repeating a deactivation or reactivation, changes nothing, closes no
  session and writes no entry. A role can be changed while the account is deactivated **(call)**.
- A role change leaves exactly one role.
- A deactivated customer's tickets stay valid at the door and their orders are untouched **(call)**; the confirmation
  says so.

### API (admin only)

| Endpoint | Does |
|---|---|
| `GET /api/admin/users?search=&role=&page=` | 50 per page with the total. Staff first (box office, door, customers), then by name **(call)** |
| `POST /api/admin/users` | Creates staff (`admin` or `validator`; `customer` is 400) |
| `PUT /api/admin/users/{id}/role` | Sets the role |
| `POST /api/admin/users/{id}/deactivate`, `/activate` | Turns the account off or on |

Each account carries `locked`: `self`, `demo` or null, so the web shows why there are no actions. Passwords follow the
existing rules (8 or more, with an upper-case letter, a lower-case letter and a digit) and are never logged.

### Activity

`user.created` `{role}`, `user.role_changed` `{from, to}`, `user.deactivated`, `user.activated`; the subject label is
the display name. Emails are not copied into the append-only log **(call)**. New kind filter: "Usuarios" / "Users".

### Web

```
Usuarios                                            [Añadir empleado]
[Buscar por nombre o email        ]  [Todos los roles v]

Nombre          Email                    Rol       Estado   Alta     Último acceso
Daniel Ruiz     admin@seatline.dev       Taquilla  Activa   27/11    hoy 10:12   Tu cuenta
Sara Núñez      validator@seatline.dev   Control…  Activa   27/11    Nunca       Cuenta de demo
Ana García      ana@cine.es              Control…  Activa   22/12    Nunca       Cambiar rol · Desactivar
```

- Cards on a phone, a table from `md`, like the Coupons tab. Dates in cinema time.
- Role change is a dialog that warns that the person will be signed out. Giving the box office role says it grants
  full access to the panel. Deactivating asks for confirmation.
- Empty search results say so and offer to clear the filters.
- The sign-in page translates "Account deactivated". All texts in Spanish and English.

## Constraints

No new dependency. One migration. Spanish and English texts. README updated. Tests: API integration tests, web unit
tests and one end-to-end test.
