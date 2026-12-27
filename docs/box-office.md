# Box office

What staff can do in `/admin`, and the rules behind it.

## Admin pages

`/admin` has thirteen tabs: **Overview** (the landing tab: headline figures, four charts and the CSV export for the
last 7 or 30 days or 8 weeks), **Sell** (sell seats at the counter), **Movies** (list, create, edit, delete),
**Screenings** (list by day, create in the hall you choose with computed end time and inline overlap errors, cancel with
confirmation, refunding any buyers), **Halls** (draw, duplicate, deactivate), **Occupancy** (live sold / inside / held
per screening), **Sales** (tickets, revenue and occupancy per day and per screening, updated live), **Purchases** (find
a customer's orders by email, or any purchase by its code, and cancel it with a refund), **Activity** (who did what),
**Emails** (failed and retrying emails), **Tariffs**, **Coupons** and **Users** (staff accounts and roles). Door staff
use `/door`.

![Box office sales for one day: tickets, revenue and average occupancy, with one bar per screening](media/sales.png)

## Overview

![Box office overview: revenue, tickets sold, occupancy and counter share for 30 days above a chart of revenue by day](media/overview.png)

The tab opens on four headline figures (revenue, tickets sold, average occupancy and counter share, each against the
previous period of the same length) and four charts: revenue by day split online and at the counter, occupancy per film,
a day-by-time heatmap of which slots fill up, and the plan of each hall with every seat darker the more often it sells.
The period is the last 7 or 30 days or 8 weeks, ending yesterday.

- **Charts.** Hand-written SVG with no chart library, readable with a keyboard and a screen reader, each with a "View
  data" table.
- **Export CSV.** One row per screening for the period, in English or Spanish to match the site. The Spanish file uses
  ";" and decimal commas, and cells that look like formulas are neutralised.

## Ticket types and discount codes

Each held seat gets a ticket type (General, or Reduced, 25 % off by default, with proof asked at the door) and the order
can carry one discount code. The box office edits both in the **Tariffs** and **Coupons** tabs. The server prices
everything, so nothing the browser sends can lower the total, and every ticket keeps the type and the price actually
paid. How a code is kept within its limit is in [How a purchase works](purchases.md#how-a-purchase-works).

## Halls and the plan editor

![Plan editor with the drawing tools above a hall drawn cell by cell](media/hall-editor.png)


A cinema has one or more halls, each with its own name, plan and seats. The **Halls** tab lists them with a miniature of
each plan, the number of seats and the upcoming screenings; a screening is scheduled in one of the active halls, and two
halls can show films at the same time.

- **Drawing.** Choose the size (up to 20 rows and 30 columns, aisles included) and a tool (seat, accessible seat or
  empty), then click or tap cells, or drag with the mouse or a pen. A letter or a number at the edge turns its whole row
  or column into an aisle, or fills it with seats. With a finger, dragging scrolls the plan. The keyboard works too:
  arrow keys move between cells, and Enter or Space paints.
- **Names.** Rows with seats are lettered from the screen (A to T) and seats numbered from the left, skipping the
  aisles. The empty rows and columns around the drawing are cut off when it is saved. A hall has 1 to 400 seats, its
  name is unique (capitals do not make another one, and invisible characters are refused) and at most 40 characters
  long, and a cinema has at most 20 halls.
- **Unsaved drawings.** A draft is kept in the browser tab, so a reload or an ended session does not lose it, and
  leaving the editor with changes asks first, with the browser's back button too.
- **What locks.** Tickets point at seats, so once a hall has had a screening its plan cannot change and it cannot be
  deleted (409 `has_screenings`): duplicate it to draw a new one from its plan. Its name cannot change while it has
  upcoming screenings (409 `has_upcoming_screenings`), because it is on tickets already sent.
- **Deactivating.** An inactive hall takes no new screenings; those already scheduled go on. The last active hall can be
  neither deactivated nor deleted (409 `last_active`).
- **Where the hall shows.** On the billboard and the seat map, on the payment and purchase pages, in My tickets, the PDF
  and the emails, at the door, in the Screenings, Sell, Occupancy, Sales and Purchases tabs of the box office, in the
  screening entries of its Activity tab, in the seat map of its Overview tab and in the last column of the sales CSV.
- **Activity.** Creating, editing, activating, deactivating and deleting a hall writes its entry, under the **Halls**
  kind of the Activity tab.
- **Demo halls.** Hall 1 (200 seats) comes with the database. `Seed__DemoCatalog` adds Hall 2 (104) and Hall 3 (46),
  with their screenings and sales, to a cinema with a single hall. An existing database gets them on its next start,
  and the seats and tickets of Hall 1 stay as they were.

## Editing screenings

The **Screenings** tab has an **Edit** button on every screening that has not started. What can change depends on
whether anyone has bought a seat (a Paid order with at least one live ticket, online or at the counter) or holds one:

| Screening | Film | Time | Price |
|---|---|---|---|
| Not started, nothing sold or held | yes | yes (new start in the future) | yes |
| Not started, with buyers | no (cancel it and create a new one) | yes, under the 2 h rule | yes |
| Started or cancelled | no | no | no |

- **The 2 h rule.** With buyers, a screening moves only if neither its current start nor the new one is closer than
  the cancellation window (2 hours, `Cancellation:Window`; exactly 2 h before is allowed). Every buyer is then still
  inside their own cancellation window, so a customer who does not like the new time can still cancel online for a
  full refund. The form shows the refusal; the API answers 409 `too_close`.
- **Sales in progress.** A time change is refused (409 `sale_in_progress`) while a sale for that screening is being
  completed; try again in a moment.
- **Cinema time.** The Screenings list and the edit form show cinema time (Europe/Madrid), whatever the admin's device
  uses, and saving unchanged sends the same instant.
- **Time change notice.** Moving a screening with buyers writes one `Rescheduled` email per buyer who has an address,
  in the same transaction as the move: online buyers at their account address, counter buyers at the email left at the
  counter (none when they left none: the confirmation dialog counts them so the box office can tell them in person).
  The email shows the old and new time in cinema time, the hall, the live tickets with their QR codes and, for online
  buyers, the deadline for a full refund. The buyer keeps the normal right to cancel; nothing is cancelled or refunded
  automatically, and a failed notice never undoes the move.
- **Withdrawals.** A move withdraws the order's notices that are still pending, so a customer who has not yet been told
  about move A hears only about the final time, and the "before" in that email is the time they last knew. A
  whole-order cancel withdraws pending notices too; cancelling some of the seats does not. A pending confirmation is
  re-rendered with the new time.
- **Retry.** A notice that cannot be delivered shows up in the **Emails** tab as a "Time change notice" and can be
  retried there, like a cancellation notice.
- **Price.** A price change applies to new sales only; tickets already sold keep the price they were sold at.
- **Activity.** Each real change writes a `screening.updated` entry with the fields that changed and how many buyers
  were told. Saving without changing anything writes nothing and sends nothing, so a double click is harmless.
- **Try it against the demo.** In the Screenings tab pick a screening with sales more than 2 hours away, change its
  time, accept the confirmation ("Saved. N buyers will be told."), then open Mailpit at http://localhost:8025 for the
  emails and the **Emails** and **Activity** tabs of the box office for the rest.

## Activity log and emails

The **Activity** and **Emails** tabs of the box office answer "who changed this?" and "which customer never got their
email?".

- **What is recorded.** Creating, editing and deleting films; creating, editing and cancelling screenings; creating,
  editing, activating, deactivating and deleting halls; creating, editing, activating and deactivating tariffs and
  coupons; box office cancels of an order; counter sales; creating staff accounts, changing roles, deactivating and
  reactivating accounts; the order cancels the system makes when a confirmation email cannot be delivered; email
  retries; and, from the door without a connection, tickets let in twice or although cancelled, and admissions sent by
  somebody other than who made them. Each entry stores who (the staff member's name at that moment, or the system),
  what, the subject's label (a film title, a coupon code, an order code, a person's name but never their email) and, for
  edits, each field's before and after value. Long texts (synopsis, poster) are listed as changed, not shown.
- **What is not.** Reads, sign-ins, customer purchases and customer cancels (those are orders, visible in Purchases),
  and a save that changes nothing. Entries are append-only: no endpoint edits or deletes them.
- **Same transaction.** An entry is added to the same `DbContext` as the change it describes and committed with it, so a
  refused or failed action leaves no entry and a committed one can never lack its entry.
- **Reading it.** Newest first, 50 per page, filtered by day range (cinema days, up to 366), person and kind. The web
  turns each entry into a sentence in Spanish or English and shows the edited fields on request.
- **Emails tab.** Lists every email that is `Failed` and every one still `Pending` after at least one attempt, with the
  attempts, the last error, what happened to the purchase and the stored email when it was rendered. There are three
  kinds: confirmation, cancellation notice and **time change notice**. Its label counts the failed cancellation and
  time change notices. A failed time change notice reads "The customer has not been told the new time." (`notToldTime`).
  Retry exists only for a `Failed` **cancellation notice** or **time change notice**; a confirmation that fails has
  already been settled by "no email, no charge" (refunded, or kept when the screening had started or it was a counter
  sale), so retrying it is refused with 409 `not_a_cancellation`. Retry is also refused with 409 `email_disabled` while
  sending is off (`Email__Enabled=false`) and, when two admins press it together, succeeds once (the other gets
  `email_not_failed`). Each retry writes an `email.retried` entry.
- **Demo content.** The seeded demo has two failed emails and a log built from the seeded sales, tariffs and coupons
  (see [Developing](development.md#developing)), so both tabs have something to show from the first start.

## Users and roles

The **Users** tab of the box office decides who is a customer, who works at the box office and who works the door. It
lists every account (name, email, role, active or deactivated, creation date and last access), staff first, 50 per
page, with a search by name or email and a role filter. Last access is the last sign-in, registration or token refresh;
an account that has never signed in shows "Never". Dates are in cinema time.

- **Roles.** There are three fixed roles: customer, box office (`admin`) and door staff (`validator`). A role change
  leaves exactly one of them on the account.
- **Adding staff.** Name, email, role (box office or door) and an initial password of 8 to 128 characters with an
  upper-case letter, a lower-case letter and a digit. No email is sent, so hand the password over yourself. Customers
  register themselves, through the API for now: the site has no sign-up page yet.
- **Changing a role.** Any account can be changed, a customer included. The box office role gives full access to the
  panel. Anyone can register any email with a password of their own and emails are never verified, so before giving a
  customer account a staff role, check with the person that the account is theirs.
- **Deactivating and reactivating.** A deactivated account cannot sign in. Accounts are never deleted, because orders
  and the activity log point at them. A deactivated customer's tickets stay valid at the door and their orders are
  untouched.
- **No password change or reset.** The panel cannot change or reset a password, and neither can any other page.
- **Locks.** Nobody can change their own role or deactivate themselves (409 `own_account`). Every change runs in one
  transaction under a single lock that rereads who is asking, so two admins demoting each other at the same moment
  cannot both succeed and at least one active box office account always remains. While demo users are seeded
  (`Seed__DemoUsers`), the three demo accounts cannot be changed (409 `demo_account`). Creating staff with an email that
  is already registered answers 409 `email_taken`.
- **When a change takes effect.** On the person's next request. A role change, a deactivation or a reactivation closes
  their sessions (see [How auth works](security.md#how-auth-works)), and the web signs them out on their next request that needs
  signing in. Saving the role an account already has, or repeating a deactivation or reactivation, changes nothing.
- **The live connection limit.** An already open SignalR connection is not cut: it keeps receiving seat updates (and,
  for staff, the notice that a screening's occupancy changed) until it reconnects. Those messages carry no personal
  data, and the counts behind the notice need a request, which is refused.
- **Activity.** Every account created, role change, deactivation and reactivation writes its line, under the **Users**
  kind of the Activity tab.
