# API

The main endpoints by area. The full contract is in Swagger UI at http://localhost:8080/swagger.

## API endpoints

| Area | Endpoints |
|---|---|
| Auth | `POST /api/auth/register`, `login`, `refresh`, `logout`, `GET /api/auth/me` |
| Catalog (public) | `GET /api/movies`, `/api/movies/{id}`, `/api/screenings?from=&to=`, `/api/screenings/{id}`, `/api/auditoriums` |
| Seats | `GET /api/screenings/{id}/seats` (seat map, public), `POST /api/screenings/{id}/holds`, `GET /api/screenings/{id}/my-hold` and `DELETE /api/holds/{holdId}` (signed in) |
| Orders and payment | `POST /api/holds/{holdId}/checkout`, `GET /api/orders/{id}` (signed in); `POST /api/payments/stripe/webhook` (Stripe only, signed); `POST /api/orders/{id}/cancel` (owner, until 2 h before the screening: full refund); `POST /api/payments/simulated/{orderId}/pay` and `/cancel` (simulated gateway only) |
| Tickets and email | `GET /api/tickets`, `GET /api/tickets/{id}/qr.svg`, `GET /api/orders/{id}/tickets.pdf`, `GET /api/orders/{id}/email` (signed in, owner only, 404 otherwise) |
| Live seat map | SignalR hub `/hubs/seats` (`Watch` / `Unwatch`, event `SeatsChanged`); staff only: `WatchOccupancy` / `UnwatchOccupancy`, event `OccupancyChanged` |
| Door (validator or admin) | `POST /api/door/validate` (optional `scanId`: repeating it answers the same), `GET /api/door/screenings?date=`, `GET /api/door/tickets?date=` (the day's list for the phone), `POST /api/door/offline-scans` (up to 200 admissions made without a connection, one result each) |
| Counter sales (admin) | `POST /api/admin/counter-sales` (sell a held selection, cash or card), `POST /api/admin/counter-sales/quote`, `GET /api/admin/orders/{id}/tickets.pdf` |
| Public demo | `GET /api/demo` (public: whether this is a public demo and when it resets next), `POST /api/demo/reset` (header `X-Demo-Reset-Key`; 404 outside a public demo or without a key) |
| Users (admin) | `GET /api/admin/users?search=&role=&page=` (accounts, 50 per page with the total), `POST /api/admin/users` (create box office or door staff), `PUT /api/admin/users/{id}/role`, `POST /api/admin/users/{id}/deactivate`, `POST /api/admin/users/{id}/activate` |
| Halls (admin) | `GET/POST /api/admin/auditoriums` (every hall with its plan; create one), `GET/PUT/DELETE /api/admin/auditoriums/{id}`, `POST /api/admin/auditoriums/{id}/activate`, `POST /api/admin/auditoriums/{id}/deactivate`. A refusal is a 409 with a `reason`: `name_taken`, `has_screenings`, `has_upcoming_screenings`, `last_active` or `too_many` |
| Admin | `POST/PUT/DELETE /api/admin/movies`, `GET/POST /api/admin/screenings`, `PUT /api/admin/screenings/{id}`, `POST /api/admin/screenings/{id}/cancel` (with sales too, until it starts: buyers are refunded), `GET /api/admin/occupancy`, `GET /api/admin/screenings/{id}/occupancy-map`, `GET /api/admin/sales?date=`, `GET /api/admin/overview?from=&to=` (figures, previous period and per-day, per-film and per-slot aggregates for up to 366 days), `GET /api/admin/overview/seats?from=&to=&auditoriumId=` (the halls with screenings in the range, and how many of its screenings each seat of one hall was sold in; the first hall by default), `GET /api/admin/sales.csv?from=&to=` (the same range as a CSV, one row per screening), `GET /api/admin/orders?email=` or `?code=` (a customer's orders, or one purchase by its code), `POST /api/admin/orders/{id}/cancel` (box office cancel and refund of one order), `GET /api/admin/activity?from=&to=&actor=&category=&before=` (the activity log, 50 per page, newest first), `GET /api/admin/emails?before=`, `GET /api/admin/emails/count`, `GET /api/admin/emails/{id}` (the stored email) and `POST /api/admin/emails/{id}/retry` (failed and retrying emails, and the retry of a failed cancellation notice) |

Full contract in Swagger UI. Errors are RFC 7807 problem details.
