# The door

How tickets are checked, with and without a connection.

## Door validation and occupancy

At the door, staff scan the QR with the phone camera (or type the code) and get a full-screen verdict: **Valid**,
**Already used** or **Not valid** (with the reason: forged, unknown, cancelled, or a ticket for another screening, which
names that screening and its hall).

- **Atomic, one-time acceptance.** Accepting is a single conditional update,
  `UPDATE "Tickets" SET "Status"='Used' ... WHERE "Id"=@id AND "Status"='Valid' AND "ScreeningId"=@screening`. Whoever
  gets one row back is the one that admitted the guest. When zero rows change, a follow-up read explains why, in this
  order: unknown ticket, cancelled, other screening, already used. No lock, no read-then-write gap: 20 parallel scans
  of one code produce exactly one `Valid`. Only one other path marks a ticket used: receiving the admissions a phone made
  [without a connection](#checking-tickets-without-a-connection), which locks the ticket's row.
- **Door opening time.** Tickets of a screening can be scanned from 45 minutes before it starts
  (`Screenings:DoorOpensMinutesBefore`); an earlier scan answers "too early" with the opening time and changes nothing.
- **One door, one hall.** The page opens on the screening it most likely wants and moves on to the next one of the same
  hall by itself, never to another hall; staff can choose any screening of the day.
- **Used tickets are never refunded**, except when the box office cancels the screening. An order with a `Used` ticket
  is never cancelled or refunded by a customer cancel, a box office single-order cancel or "no email, no charge": the
  cancel only touches `Valid` tickets inside the order lock and rolls back if any ticket is `Used`, and the sweep skips
  such orders.
- **Live occupancy, staff only.** `/admin` has an **Occupancy** tab: per screening, sold (valid + used), inside (used),
  held (live holds) and a seat map showing who is inside. It updates without reloading through the existing SignalR hub:
  staff call `WatchOccupancy` / `UnwatchOccupancy` (policy `Door`), join group `occupancy:{id}` and receive
  `OccupancyChanged` after every change to the counts (an accepted scan, a payment, a "no email, no charge" cancel,
  hold and seat changes, swept holds, a cancelled screening). The public seat map's group never hears door activity. The JWT travels as `access_token` in the
  query string only on `/hubs/seats`.
- **Camera.** QR reading uses [`barcode-detector`](https://github.com/Sec-ant/barcode-detector): the browser's native
  `BarcodeDetector` where it exists and zxing-wasm otherwise, served from our own assets (`html5-qrcode` was not used:
  last release in 2023). The camera starts only when staff tap the button and stops when they leave the page or the tab
  is hidden. Repeated reads of the same code within 3 seconds are ignored. Cameras need a **secure context**: `https`,
  or `localhost` on the same machine. A phone therefore needs an https deployment or, on Android, the USB cable, which makes
  the computer's site `localhost` on the phone too ([how](#android-over-the-usb-cable)). `http://<lan-ip>:4173` does not
  work for the camera; the manual code field works everywhere. With reduced motion the verdict is colour only.
- **Endpoints.** `POST /api/door/validate`, `GET /api/door/screenings`, `GET /api/door/tickets` and
  `POST /api/door/offline-scans` (validator or admin);
  `GET /api/admin/occupancy` and `GET /api/admin/screenings/{id}/occupancy-map` (admin). Every verdict is a 200;
  validate answers 404 for an unknown or cancelled screening and 400 for a malformed body, and is rate-limited per
  user (`RateLimiting:DoorRequestsPerMinute`, default 120 per minute).

Full reasoning and alternatives: [ADR 0005](adr/0005-door-validation.md).

### Checking tickets without a connection

The door must have been opened once with a connection that day. It is prepared when it says **Ready to work offline**
with the time of its list; until then it says what is missing.

- **What the phone keeps.** The day's tickets, downloaded when the door opens and every minute while it is on screen:
  seat, type, status, who let each one in, and a SHA-256 of its code. No customer names, emails or prices, and no QR can
  be made from it. The fullest day of the demo cinema, 702 tickets, is 213 KB, sent compressed as under 40 KB each time.
- **When the phone decides.** When the server cannot be reached, fails (5xx) or takes more than 4 seconds. The phone then
  applies the server's rules in the server's order, by the server's clock even if its own is wrong, and tries the server
  again every 10 seconds. A ticket it does not have is "Not on this phone's list" and is not let in.
- **Reloading.** A small service worker, limited to `/door`, opens the door page again without a connection. The other
  pages need one and say so. The saved page also opens when the host answers with an error or a notice of its own. It
  opens only while the session of the person who signed in is valid: 7 days from the last
  time the phone had a connection and renewed it, or until they sign out.
- **Coming back.** The phone goes on deciding until its admissions are sent, in order, except that those of a ticket
  that is locked in the database are left for the end. Each is recorded with the time of the scan and the name of who
  made it. Every scan has its own id, so when an answer is lost and the scan is sent again
  it still counts once.
- **Admissions to check.** A ticket that another phone also let in, or that had been cancelled, is shown at the door
  until staff press "Got it", and stays in **Activity** (kind: Door).
- **Signing out.** The list is deleted. Admissions not sent yet stay on the phone, with a warning, and the next member of
  the door staff who signs in on it can send them; they keep the name of who made them.

**Limits**

- Phones without a connection do not know what the others let in: a copied QR can get in once through each. It is
  reported afterwards, not prevented. A phone catches a repeat of its own,
  except in the cases below.
- One rare case with a connection: the server admits a ticket but the answer is lost, and the phone cannot decide either
  (it has no list yet, or the ticket is newer than its list). The next time that code is shown on that phone it is let
  in, since it is normally the same guest trying again. A copy shown first would get in once.
- When the phone's storage cannot be read, not even at a second try, the server decides, and it does not know what the
  phone has not sent. A copy of a ticket let in without a connection before a reload, or in another tab, can then get
  in. It is reported later as let in twice. The page warns when it noted that admissions were waiting.
- If the connection is lost just as the phone renews its session and does not come back within 60 seconds, the next
  renewal is refused and closes every session of that account, on all its phones. Signing out on that phone after those
  60 seconds does the same. No admissions are lost: sign in again on each phone and they are sent. Give each person at
  the door an account of their own, so that one phone does not sign out the others.
- Tickets bought or cancelled after the time of the list are not known until the connection returns.
- If you work past midnight: until the last screening of the evening has ended, the phone only has the evening's tickets.
  A screening that starts after midnight needs a connection until then, even though the page says "Ready to work offline".
- A phone that is lost, broken or wiped before it sends its admissions loses them.
- Safari can delete what a site stored when it has not been used for about a week, admissions included. The page asks the
  browser to keep it, which is not a guarantee. Send them the same night.
- Tested in Chromium only. Safari, Firefox and real phones have not been tried: do the test below first.

To take this off the phones if it ever goes wrong, see
[Taking the offline door off the phones](deployment.md#taking-the-offline-door-off-the-phones).

### Trying it on a phone, in flight mode

You need a computer and a phone. Getting ready takes a while the first time; the [steps](#the-test) take about 10
minutes for each phone. Nobody has done this test on a real phone yet, so trust what you see more than what is written
here.

#### Before you start

Do this once, on the computer:

1. **Start Seatline** with `docker compose up --build`, if it is not running, and open http://localhost:4173.
2. **Let the door open at any hour.** Normally it admits people from 45 minutes before the screening. In the project
   folder, put this line in the file `.env`:

   ```
   DOOR_OPENS_MINUTES_BEFORE=1440
   ```

   If there is no `.env`, create it with only that line. Do not copy `.env.example` for this: it has another database
   password, and a database that already exists would refuse it. Then run `docker compose up -d`, or nothing changes. When
   you have finished testing, delete the line and run it again.
3. **Know the accounts.** You will use two of the [demo accounts](../README.md#demo-accounts): the customer on the computer and the
   door staff on the phone. In a real cinema the box office creates the door account in **Users**, with **Add staff
   member**.
4. **Have a screening for today that has not started.** If it is late and there is none left, sign in as the box office,
   open **Box office**, then **Screenings**, and add one that starts later today with **Add screening**.
5. **Buy two seats for it.** Sign in as the customer, buy them (no real money is charged) and open **My tickets**. Each
   ticket has a **Show QR** button. Leave this page open.

#### Android, over the USB cable

With the cable, the address `localhost` on the phone reaches your computer, so nothing has to be published.

1. On the computer, install Google's
   [platform-tools](https://developer.android.com/tools/releases/platform-tools), which contain `adb`. On Windows, unzip
   them and open PowerShell in that folder; there, write `.\adb` where this guide says `adb`.
2. On the phone, turn on **Developer options**: in Settings, find **Build number** (usually in About phone) and tap it 7
   times. Then turn on **USB debugging** in Developer options.
3. Connect the cable. The phone asks whether to allow USB debugging from this computer: accept. Run `adb devices`: you
   should see one line that ends in `device`. If it ends in `unauthorized`, look at the phone and accept.
4. Run both commands. The first is for the site and the second for its API:

   ```bash
   adb reverse tcp:4173 tcp:4173
   adb reverse tcp:8080 tcp:8080
   ```

5. Open `http://localhost:4173` in Chrome on the phone. You should see the films.

**On Windows with Docker inside WSL**, run the `docker compose` commands in WSL and `adb` in PowerShell, on Windows, where
the phone is connected. Windows passes both ports on to WSL, so the commands are the same. To check it, open
http://localhost:4173 and http://localhost:8080/health in a browser on Windows: both must open.

In the test:

- **Cut the connection** means: turn on flight mode **and** unplug the cable. With the cable in, the phone still reaches
  the computer.
- **Bring it back** means: plug the cable in, turn off flight mode and run the two `adb reverse` commands again. They are
  forgotten when the cable is unplugged.

#### iPhone

**This cannot be done yet.** An iPhone needs Seatline published on the internet with `https`, and it is not published.
That is a job of its own: [docs/deployment.md](deployment.md). A tunnel to your computer is not a shortcut: the site
is built with the API's address inside and the API only accepts the site's own address, so both would have to change.

Once it is published, open the address of the **web** (not the API's), for example `https://<your-site>.vercel.app`, in
Safari. Buy the tickets at that same address, and set `Screenings__DoorOpensMinutesBefore` to `1440` in the API's settings
instead of step 2 of "Before you start". **Cut the connection** means flight mode with Wi-Fi off too; **bring it back**
means turning flight mode off.

#### The test

1. **On the phone, sign in as the door staff and open Door** (in the menu). Choose your screening under "Screening".
   You see: "Ready to work offline. List of" and the time, within a few seconds. If it says "Not ready to work offline
   yet. Missing:", wait a little; if it does not change, stop here and note what is missing.
2. **Press "Start camera"** and allow the camera. You see: the camera's picture and "Point the camera at the QR code on
   the ticket."
3. **On the computer, press "Show QR" on the first ticket and scan it.** You see: a green screen, "Valid", with the row
   and the seat.
4. **Cut the connection. Then show the second ticket's QR and scan it.** You see: green, "Valid", after 4 seconds at most.
   Behind it, the page says "Offline: this phone decides." and "1 admission to send."
5. **Scan both tickets again.** You see: an amber screen, "Already used", with "Let in at", the time and the name of the
   door staff. The phone remembers both.
6. **Close the browser completely** (remove it from the recent apps), open it again and type the same address with `/door`
   at the end: on Android, `http://localhost:4173/door`. You see: the Door page, still with "Offline: this phone decides."
   and "1 admission to send."
7. **Choose your screening again, press "Start camera" and scan the second ticket.** You see: "Already used".
8. **Bring the connection back** and wait about 10 seconds. You see: "All sent." or "Ready to work offline.", and no
   admissions to send.
9. **On the computer, reload My tickets.** You see: both tickets say "Used".

If you see something else, write down the number of the step, what the phone said, its model and the version of its
browser.
