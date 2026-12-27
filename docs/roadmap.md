# Roadmap

- [x] **1. Foundation**: monorepo, Docker Compose, CI, accounts with roles
- [x] **2. Core** (done 28/11/2026, CI runs on first push): movies, hall, screenings, seat holds, concurrency tests, admin pages
- [x] **3. Purchase** (done 29/11/2026): billboard, live seat map (SignalR), holds with countdown, Stripe test payments (or simulated) with idempotent webhooks, late-payment sale-or-refund
- [x] **4. Tickets** (done 2/12/2026): signed QR codes, "My tickets", PDF, transactional email outbox with retries and an in-app viewer, no email no charge
- [x] **5. Door & box office** (done 4/12/2026): QR scanning with animated verdicts, atomic one-time acceptance, live occupancy tab for staff
- [x] **6. Polish** (done 7/12/2026): a demo cinema with original posters, a past week and seeded sales, box office sales tab, mobile layouts, clearer tickets and account pages, end-to-end tests in CI, Lighthouse ≥ 90 in every category on the measured pages, this README with screenshots and a GIF, deployment prepared
- [x] **7. Ticket types and coupons** (done 9/12/2026): General and Reduced tickets chosen per seat, discount codes with a use limit and expiry, prices computed and quoted by the server, tariffs and coupons tabs in the box office, tickets and sales showing the price actually paid
- [x] **8. Cancellations and refunds** (done 10/12/2026): customers cancel a whole purchase until 2 hours before the screening and get a full refund, the box office can cancel a screening with sales and refund every buyer, a cancellation email, used tickets never refunded by a customer, a sweeper backstop
- [x] **9. Counter sales** (done 12/12/2026): box office staff sell seats at the counter on the live map, paid in cash or by card outside any gateway, print the tickets PDF or email it, and find and cancel those sales by purchase code like any other order; sales and screening cancels show the counter share
- [x] **10. Admin panel** (done 22/12/2026)
  - [x] **10a. Overview** (done 18/12/2026): headline figures with previous-period deltas, three hand-written SVG charts and a CSV export of sales, over 16 weeks of seeded demo history
  - [x] **10b. Activity log and emails** (done 19/12/2026): an append-only log of what staff do, written in the same transaction as each change, an Activity tab with filters and an Emails tab that lists failed emails and retries failed cancellation notices, with demo content
  - [x] **10c. Editing screenings** (done 22/12/2026): admins edit the time and price of a screening, and the film while nothing is sold, with the 2 h rule and a time change email for every buyer
  - [x] **10d. Users and roles** (done 22/12/2026): the box office creates staff, changes roles and deactivates accounts, effective on the next request, with demo accounts locked and every change in the activity log
- [x] **11. Several halls and plan editor** (done 23/12/2026): as many halls as the cinema has, each with its own plan, drawn cell by cell in the box office; screenings, seat maps, tickets, the door and the sales figures know their hall, and the demo cinema has three
- [x] **12. Best-selling seats map** (done 23/12/2026): the overview draws the plan of each hall with every seat as dark as the share of the period's screenings it was sold in, with the rows that sell most and least, a detail per seat and a table
- [x] **13. Offline door** (done 26/12/2026): the door goes on checking tickets without a connection from the day's list on the phone, opens again after a reload, sends each admission once when the connection returns and reports the tickets let in twice

## Next (phase 2 and later)

Deliberately left out of the blocks above, so the demo does not offer them yet:

- Door staff assigned to one hall.
- Several API instances (SignalR backplane, distributed locks for the background workers).
