# Block 13: checking tickets at the door without a connection

Status: draft, waiting for Portu's approval. Date: 2026-12-25. Size: medium, one plan.

## Why

Every scan at the door asks the server. If the connection fails, the door only shows an error and the queue stops with the film about to start. The door must keep deciding who goes in, and tell the server when the connection returns.

## Goals

1. A phone that had the door open with a connection keeps checking today's tickets without one, also after a reload or a locked screen.
2. Every admission made offline reaches the server by itself, exactly once.
3. What went wrong meanwhile (a ticket let in twice, a ticket cancelled) is shown to the staff member and kept in Activity.

**Non-goals:** selling without a connection; starting the day on a phone that never opened the door online; the rest of the site offline; phones telling each other; a screening that starts after midnight, which the door's day list does not show before midnight today either.

**It would be a failure if** an admission made offline were lost, if a slow network invented false duplicates, if the staff could not tell that they are offline, or if a phone left behind gave away customers' data or let somebody make a ticket.

## The limit, accepted by Portu

Two phones without a connection cannot warn each other, so a copied QR can get in once through each. Chosen: **all phones keep checking and the repeats are reported afterwards**. The other way, one phone per screening allowed offline, avoids it but brings the queue back when that phone fails or there are two doors. One phone always catches a repeat of its own.

## How the phone decides

| Approach | Trade-off |
|---|---|
| **A list of today's tickets on the phone (chosen)** | Knows cancelled, used and other-screening tickets as of its last update; tickets sold later are missing |
| Signatures the phone can verify | Needs new QR codes for tickets already sold, and says nothing of cancelled or used ones |

The QR is signed with a secret that only the server has, and that stays so.

## Behaviour

Items marked *(call)* are my decisions; the rest was agreed in the conversation.

### With a connection

- The server decides, as now.
- The door page downloads the day's list when it opens, every minute while it is visible, and when the connection returns *(call)*.
- It says "Ready to work offline. List of 19:42" only when the list is stored and the page and its reader are saved on the phone too; otherwise it says what is missing *(call)*.
- Every online "Valid" also marks that ticket used on the phone, so a cut right after it does not forget it.
- A downloaded list never clears a ticket that waits to be sent, or that this phone admitted after the time of that list.

### Losing it

- A check that cannot reach the server, gets a 5xx, or has no answer in 4 seconds is decided by the phone *(call)*. From then on the phone decides at once, and tries the server again every 10 seconds and when the browser says it is online. A 4xx answer is an answer, not an outage, with one exception: a 401 because the session could not be renewed for lack of connection counts as an outage. Only a renewal that the server rejects signs out.
- A fixed notice says "Offline: this phone decides, with the list of 19:42", and how many admissions wait to be sent.
- Same full-screen verdicts and the same order of checks as the server: cancelled, other screening, already used, door not open yet, valid (with "ask for proof" when it applies). The times are those of the server: the phone keeps the difference between both clocks from the last update *(call)*.
- A code with the shape of a Seatline ticket that is not in the list gets a new amber verdict: "Not on this phone's list. It may be for another day, have been bought after 19:42, or not be valid. Check it at the box office." It admits nobody. Any other text is "Not valid", as now.
- An admission is stored on the phone before the green screen shows. If it cannot be stored, the check fails with an error, never green.
- The inside counter adds the phone's own admissions not sent yet.
- At midnight the phone keeps the list it has until the last screening on it ends.
- With no list, the door shows today's error plus the reason: this phone has no list for today.

### Reloading without a connection

- The door page opens again from the phone, with its camera reader. Other pages do not work offline and say so *(call)*.
- The signed-in staff member is remembered for the door only, while the session would still be valid. An account that the server rejects when the connection returns is signed out as now.

### The connection returns

- The phone keeps deciding until its own admissions are sent *(call)*. Otherwise a copy of a ticket it let in a minute ago would get in again.
- Waiting admissions are sent automatically in the order they were made, also when the page is opened later. The door says "3 admissions to send", then "All sent".
- Each one ends as one of these:

| What the server finds | Result |
|---|---|
| Valid ticket | Used, with the time of the scan and who scanned it |
| This same scan already recorded | Nothing: it is not a repeat |
| Used by another scan | Conflict "let in twice": both times, both people |
| Cancelled ticket or screening | Conflict "let in although cancelled"; ticket and refund stay as they are |
| Ticket that no longer exists (demo reset) or a code the server does not accept | Dropped from the phone; the door says so |

- The recorded entry of a ticket used twice is the one the server got first; the conflict names the other *(call)*.
- The door shows its conflicts until the staff member closes them. Activity gets one line per conflict, in a new category "Door".
- A slow network must not invent repeats. Every scan carries its own identifier, also in online checks. It is saved before asking and used again for the same code and screening until a real answer arrives. The list says which scan used each ticket, so the phone recognises its own.
- Only a result for that scan takes an admission off the phone. An error for the whole sending keeps them all.
- A lost answer must not sign the staff out either. Today, renewing the session twice with the same token counts as theft and closes all the sessions of that person. The server will accept the same token again for 60 seconds while the replacement has not been used, and one phone renews once at a time, also with two tabs *(call)*.

### Signing out and leaving the phone

- Signing out deletes the list. If admissions are waiting, it warns first: they stay on the phone, and it says so to the next person who signs in to the door there.
- **Proposed, for Portu to confirm:** any door account can send the admissions waiting on that phone: "3 admissions by Sara are waiting. Send". The server records who sent them, and the original name as reported by the phone. The other way, only Sara can send them, loses them if her account is closed or changes role.
- The list is deleted once its day's last screening has ended. Another account that signs in gets its own.

## Privacy and security

- The list has, per ticket: a SHA-256 of its code, screening, row and number, type, whether it needs proof, status, and when and by whom (staff) it was used, and by which scan. It includes the tickets of today's cancelled screenings, which the selector does not offer, so the phone can say "cancelled". No customer name, email, order or price. A QR cannot be made from it.
- The code itself is stored only for admissions waiting to be sent, and deleted once sent.
- The server verifies again the signature, screening and permissions of everything it receives. A wrong scan time never rejects the admission: one in the future becomes now, and one before the door opened becomes the opening, unless that is still to come *(call)*.
- Door staff and admins only, for the list and the sending.

## Parts

**API**

- `GET /api/door/tickets?date`: server time, the day's screenings as in `/api/door/screenings`, and the tickets above.
- `POST /api/door/offline-scans`: up to 200 scans (`id`, `screeningId`, `code`, `scannedAt`), one result per scan, with the original account when it is not the sender's. Sending the same ones again gives the same results.
- `POST /api/door/validate` accepts an optional scan `id`. Repeating it with the same id answers Valid again.
- `POST /api/auth/refresh`: the 60 seconds above.
- Storage: the id of the scan that used a ticket, and a table of offline conflicts. One migration, additive.

**Web**

- The list and the waiting admissions in IndexedDB. Marking a ticket used and queueing its admission is one transaction, so two tabs of one phone cannot admit it twice.
- A small hand-written service worker for the door page, its reader and the shared files. It never stores API answers nor an error page in place of a file, and a new version of the site is picked up on the next load with a connection. No new packages.

## Known limits, for the README

- Safari can delete what a site stored after about a week without visiting it, waiting admissions included. The page asks the browser to keep it, but that is not a guarantee.
- A phone that is lost or wiped before the connection returns takes its admissions with it.

## Tests

- **API:** each row of the results table; the same batch twice; two phones with the same ticket at once; lost answer of an online check; clamped times, also with a screening moved meanwhile; a renewal repeated within and after 60 seconds; admissions sent by another account; permissions; more than 200; the list has no customer data; screenings and days in cinema time.
- **Web:** each offline verdict in both languages; timeout, 5xx and 4xx; storage failure; two tabs; clock difference; reload offline; sign-out with waiting admissions; another account; a copy scanned before the waiting admissions are sent; an old list arriving late; midnight; a session that cannot be renewed; sending in order and retrying.
- **End to end:** load the door, cut the network, admit, reload, scan again, reconnect, and see it used on the server; two browsers with the same ticket and the conflict in Activity.
- **By hand, by Portu, before relying on it:** a real phone in flight mode, Android and iPhone. The camera and the service worker need HTTPS.
- README: the feature, the routes and its limits.
