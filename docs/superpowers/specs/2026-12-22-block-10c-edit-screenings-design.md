# Block 10c: editing screenings

Date: 22/12/2026. Part of block 10 (admin panel): 10a Overview (done), 10b activity log and failed emails (done),
**10c editing screenings**, 10d users and roles.

## Why

Today a screening can only be created or cancelled. A wrong price or a wrong time can only be fixed by cancelling the
screening, which refunds every buyer, and creating a new one. A real cinema moves screenings and corrects prices. When
it moves one, the people who already bought must be told, and must still be able to back out with their money.

## Today

- The Screenings tab (`ScreeningsPage`, `ScreeningForm`) lists one cinema day and has "Add screening" and a per-row
  Cancel. `POST /api/admin/screenings` creates; `POST /api/admin/screenings/{id}/cancel` cancels and refunds.
- A screening has a movie, an auditorium (there is one, Hall 1, 10 × 20), `StartsAt`, `EndsAt` (start + film duration
  + `ScreeningOptions.CleaningMinutes`), a `Price` and a status (Scheduled, Cancelled).
- Create serializes per hall with `AdvisoryLocks.AuditoriumSchedule` and a pre-check that returns a friendly 409
  ("Hall 1 is busy from 18:00 to 20:15 with …"); a GiST exclusion constraint is the backstop.
- An order's amount is fixed at checkout from the screening price and the ticket type discount; tickets keep their
  `PaidPrice`. A ticket's QR carries only the ticket id, so moving a screening does not invalidate any ticket.
- A customer may cancel an order online and get a full refund until `startsAt - Cancellation:Window` (2 h,
  `CancelRules.IsTooLate`). The box office may cancel any order until the screening starts.
- Emails go through the outbox (`OutgoingEmails`, `EmailOutboxSender`) with kinds Confirmation and Cancellation, retries,
  and the 10b Emails tab.
- The activity log (10b) records `screening.created` and `screening.cancelled` in the same transaction as the action.

## Goals

- An admin can edit a Scheduled screening that has not started: its time, its price and, when nothing has been sold,
  its movie.
- Moving a screening that has buyers tells every buyer with an email address, in the order's language, and keeps their
  right to cancel with a full refund.
- Every edit appears in the Activity tab as a sentence with "before → after".

## Non-goals

- Changing the auditorium (there is one hall).
- Changing the movie of a screening with sales (cancel and recreate instead; that refunds everyone).
- Changing the price of tickets already sold, or of a checkout already started. A price edit applies to sales that
  start after it.
- A special cancellation right for moved screenings (approach B, rejected). The normal 2 h window applies.
- Editing several screenings at once, or repeating a screening.

## Anti-goals

- A buyer of a moved screening who finds out at the door. Every buyer with an address gets the notice, and the admin is
  told before saving how many buyers have no address.
- A move that leaves a buyer unable to cancel and get their money back.
- A move that silently overlaps another screening.

## Approaches

- **A. Move, notify, and keep the normal cancellation window, with a 2 h rule (chosen by Portu).** A screening with
  buyers may be moved only when both its current and its new start are more than `Cancellation:Window` away. Every
  buyer is still inside the window, so they can cancel online for a full refund. Reuses the existing cancel rules.
- **B. As A, but buyers of a moved screening may cancel until the screening starts.** More generous; needs a per-order
  marker and an exception in the cancel rules. Rejected: more rules to keep right for little gain.
- **C. As A, plus no move within 24 h of the screening.** Rejected: it blocks the same-day correction a cinema most
  needs.

## What can be edited

| Screening state | Movie | Time | Price |
|---|---|---|---|
| Scheduled, not started, nothing sold | yes | yes, new start in the future | yes |
| Scheduled, not started, with sales | no | yes, only if current **and** new start are more than the window away | yes |
| Started or Cancelled | no | no | no |

- "Sales" means at least one Paid order with a ticket that is not Cancelled, online or counter. Refunded orders do not
  count. A live hold or an unpaid checkout is not a sale.
- The time rule uses `Cancellation:Window` (2 h), decided under the screening lock against the injected clock.
- A new time is checked for overlap exactly as create does (same lock, same friendly 409, same backstop). The screening
  itself is excluded from the clash check.
- `EndsAt` is recomputed from the (possibly new) movie's duration plus the cleaning minutes.
- An edit that changes nothing is a 200 with no activity entry and no emails.

## API

- `PUT /api/admin/screenings/{id}` with `{ movieId, startsAt, price }` (same validation as create: price 0.50–50.00,
  start in the future). Admin only, like the rest of the controller.
  - 200 with the updated screening.
  - 404 when it does not exist.
  - 400 for validation errors (ProblemDetails with field errors, as create).
  - 409 with a `reason` extension (as 10b): `screening_started`, `screening_cancelled`, `has_sales` (movie change on a
    screening with sales), `too_close` (move with sales when the current or the new start is within the window), and
    `overlap` (keeps create's message naming the clash).
- The admin list (`GET /api/admin/screenings?date=`) gains what the form needs to warn before saving: `soldSeats` and
  `paidOrders` exist already; add `buyersWithoutEmail` (Paid counter orders with sales and no `CustomerEmail`).
- Concurrency: the update takes the screening row `FOR UPDATE` (as cancel does) and the hall advisory lock (as create
  does), in an order that cannot form a cycle with holds, cancel or create. The builder documents the order chosen.
  A sale that commits while the admin has the form open is seen under the lock: "has sales" is decided there, not from
  what the form showed.

## The move notice

- A new outbox kind, `Rescheduled`, one row per affected order, written in the same transaction as the move. Affected
  orders: Paid orders of the screening with at least one ticket not Cancelled, online (to the account's email) and
  counter (to `CustomerEmail` when present).
- It is sent, retried and shown exactly like the other kinds. It has nothing to do with "no email, no charge": a failed
  notice never cancels or refunds anything.
- Content, in the order's language, in the same visual style as the existing emails:
  - subject: "Your screening of {film} has a new time" / "Tu sesión de {película} cambia de hora";
  - the old time struck through or labelled "before", the new date and time, the hall;
  - the tickets with their QR codes, as in the confirmation (the tickets are the same and still valid);
  - one line: you can cancel online for a full refund until {new start − window}, with a link to the order page;
    counter orders get "ask at the box office" instead, since they have no account.
- Moving the same screening twice before the first notice is sent: the unsent one is withdrawn and replaced (see
  Builder-check answers 1).
- A buyer who completes a checkout after the move gets a normal confirmation with the new time, and no notice.

## Emails tab (10b)

- Failed and retrying `Rescheduled` notices are listed like the others, with the kind "Time change notice" / "Aviso de
  cambio de hora".
- Outcome text for a failed one: "The customer has not been told the new time." / "El cliente no sabe la nueva hora."
- Retry is allowed for failed `Rescheduled` notices as for cancellation notices (the 10b rule "only cancellation
  notices" becomes "only notices": cancellation and time change). `not_a_cancellation` keeps its name for confirmations.

## Activity

- New action `screening.updated`, category screenings, written in the same transaction as the edit, with
  `{changes:[{field,before,after}], notified}`: fields `movie` (titles), `startsAt` (ISO instants), `price` (numbers);
  `notified` is the number of notices written (0 when none).
- Sentences: "{who} changed the screening of {film} on {date}" / "{who} cambió la sesión de {película} del {fecha}",
  expandable to the changes like the other `*.updated` entries; when `notified > 0`, add "and notified {n} buyers" /
  "y avisó a {n} compradores".
- Refused edits write nothing (one test per refusal reason).

## Screenings tab

- Each row of a Scheduled, not started screening gets an "Edit" button next to "Cancel". Started or cancelled rows show
  neither (as today for Cancel).
- Edit opens the same form as "Add screening", filled in, titled "Edit screening". On a screening with sales the movie
  field is disabled with the reason ("It has sales; to change the film, cancel it and create a new one").
- Before saving a time change on a screening with sales, a confirmation states what will happen: "{n} seats are sold to
  {m} buyers. {k} will get an email with the new time." and, when there are counter buyers without email, "{j} counter
  purchases have no email: tell them at the box office." When the 2 h rule would refuse, the form says so before
  saving, and the server's `too_close` remains the authority.
- A price change on a screening with sales says "The new price applies to new sales only."
- After saving, the list refreshes and a short status says what happened ("Saved. 12 buyers will be told.").
- The 409 reasons map to messages in both languages; `overlap` shows the server's message as create does today.
- Spanish and English copy for everything; 375 px works; light and dark.

## Demo data

- Nothing new is seeded. (A moved screening in the demo would need its notice rendered and its activity entry; not worth
  it.) The README section of 10b/10c says how to try a move against the demo.

## Tests the builder must include

- API: each row of the "what can be edited" table, each 409 reason, the overlap check excluding the screening itself,
  `EndsAt` recomputed, the no-change edit writes nothing, one notice per affected order with the right address (account,
  counter with email, none for counter without email, none for refunded orders), the notice in the order's language,
  activity entry with changes and `notified`, refused edits write no entry and no notice, a concurrent sale between form
  load and save is seen under the lock, admin only (customer, validator, anonymous get 401/403).
- Web: the form in edit mode, the disabled movie field, the confirmation text, the 409 messages, both languages.
- E2E: an admin edits a screening's price and time on a fresh stack and sees the activity line.

## Builder-check answers (designer's calls, marked so Portu can check them)

1. **One live notice per order, a migration for the index.** `OutgoingEmails` has a unique index on
   (OrderId, Kind, RefundId) with NULLS NOT DISTINCT. The migration narrows it to Confirmation and Cancellation rows
   (filtered index), so an order may have several `Rescheduled` rows over time. A move withdraws (status Withdrawn) any
   still-Pending `Rescheduled` row of the same order before writing the new one, and the new one's "before" is the
   withdrawn row's "before" (the time the customer last heard of). A new nullable column on the row stores that
   "before" instant (`PreviousStartsAt`); the builder names it.
2. **Body stored at write time.** The notice is rendered when it is written, like the confirmation (composer + stored
   `HtmlBody`/`TextBody`/`Subject`), from the order's live tickets at that moment and the order's language.
3. **Pending confirmation at move time.** A still-Pending confirmation of an affected order is re-rendered with the new
   time in the same transaction, and the notice is still written (it is true, and harmless). A Failed confirmation
   waiting for "no email, no charge" is left alone: that flow decides the order.
4. **Cancels withdraw a pending notice.** A whole-order cancel (customer, box office, screening cancel, no email no
   charge) withdraws that order's Pending `Rescheduled` rows, as it does for `ConfirmationInFlight`. A partial cancel
   does not.
5. **One canonical "buyer" query.** An affected order is a Paid order of the screening with at least one ticket not
   Cancelled. `has_sales`, `paidOrders`, the form's "{m} buyers / {k} emails / {j} without email" and the notices all
   use it. Refunding and Refunded orders are not buyers.
6. **Movie change also refused with live holds.** The movie can change only when the screening has no Sold and no Held
   seat reservation (reason `has_sales` covers both; the message says "It has sales or a purchase in progress").
7. **Window edge as `IsTooLate`.** A move with buyers is allowed when neither the current nor the new start is too
   late by `CancelRules.IsTooLate(start, now, window)` (exactly `start − window` is still allowed). An unsold
   screening only needs a new start in the future. The asymmetry is intended: the rule exists to protect buyers.
8. **Lock order.** Hall advisory lock first, then the screening row `FOR UPDATE`. Holds take seat advisory locks and
   then the row `FOR SHARE`, never the hall lock; create takes only the hall lock; cancel takes only the row. No cycle.
   The builder writes this in a comment.
9. **Checkouts in flight.** Checkout and order pages read the screening live, so they show the new time after the move.
   A payment completing after the move gets a confirmation rendered with the new time and no notice; the cancel
   window is always computed from the current `StartsAt`.
10. **Price- or movie-only edits** notify nobody: `notified` is 0 and the sentence has no "and notified" part.
11. **Emails tab.** The 10b outcome mapping gains `rescheduled` (kind label "Time change notice" / "Aviso de cambio de
    hora"). Retry accepts Cancellation and Rescheduled; the 409 code for a confirmation stays `not_a_cancellation`.
12. **Link in the notice.** If the email options already carry a public base URL (the confirmation's links), the
    online notice links to the order; otherwise it says "in My tickets" / "en Mis entradas". Counter orders say "ask at
    the box office". Times use the cinema time zone, as the existing renderers do.

## Left to the builder

- The exact HTML of the notice, following `TicketEmailRenderer`/`CancellationEmailRenderer`.
- File layout, names, the migration (index change and the new column).
