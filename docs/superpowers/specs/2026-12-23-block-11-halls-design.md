# Block 11, several halls and a plan editor: design

Date: 2026-12-23. Approach chosen by Portu ("Salas y editor"). Two parts, each useful alone: **11a** several halls,
**11b** the editor. Points marked *(call)* are choices made while writing this, not Portu's words.

## Intent

A real cinema has several halls of different shapes. Seatline has one, fixed in code. The box office should schedule
films in any hall and draw new halls without touching code, and customers and staff should always see the right plan.
It is a portfolio project: the editor has to be easy to understand and to show in a minute.

## What is true today

- `Seats` and `Screenings` already carry `AuditoriumId`. The overlap check, its lock and the database constraint are
  per hall, so two halls can run at the same time.
- A seat has a row letter and a number, no position. `SeatMap` and `OccupancyMap` draw rows of consecutive seats with
  one aisle after half of them.
- Capacity is computed as `Rows * SeatsPerRow` in the sales, overview and occupancy queries; `ScreeningsPage` has a
  constant 200.
- `ScreeningForm` always uses the first hall. The home and screening pages say "Hall 1" as fixed text.
- Hall 1 and its 200 seats come from the migrations. The demo seeders address its seats by computed ids.
- A public demo reset erases what visitors can change and keeps `Auditoriums` and `Seats`.

## Goals

1. Any number of halls (up to 20), each with its own plan: rows of different lengths, aisles, gaps, accessible seats.
2. The box office picks the hall when it creates a screening.
3. Everyone sees the hall: billboard, seat map, tickets, email, PDF, door, counter, occupancy, sales, orders.
4. The demo cinema has three different halls with screenings and sales.
5. A **Halls** tab ("Salas") to create, edit, duplicate, deactivate and delete halls, with a visual editor.
6. A sold seat can never move, change or disappear.

## Non-goals

- Assigning door staff to a hall. Seat prices by zone. Wheelchair companion seats, sofas or other seat kinds.
- Moving a screening to another hall: the hall of a screening is fixed, as today.
- A chart per hall in the overview, and the map of best-selling seats (the next extra; it will build on this).
- Free drawing: seats sit on a grid. No curves, angles or background images.

## Approaches

1. Fixed halls in code: shortest, but a new hall needs a developer. Rejected by Portu.
2. **Halls and an editor on a grid: chosen by Portu.**
3. Free-form drawing: far more work, harder on a phone and with a keyboard, and little gain for a cinema.

## The plan

A plan is a grid of lines (front to back) and columns (left to right as the customer sees it, facing the screen). It
travels as a list of strings of the same length, one per line, with one character per cell:

- `S` a seat, `A` an accessible seat, `_` nothing (aisle or gap).

Rules, enforced by the server and mirrored in the editor:

- 1 to 20 lines, 1 to 30 columns, 1 to 400 seats.
- Empty lines and columns around the outside are removed when saving.
- **Names are given by the server.** Lines with at least one seat get consecutive letters from the front, A to T. An
  empty line is an aisle and takes no letter. In each row seats are numbered from 1, left to right, skipping gaps.

### Data

- `Seat` gains `Line` and `Column` (from 0, its grid position). Unique per hall: (`Line`, `Column`), and the existing
  (`Row`, `Number`).
- `Auditorium`: `Rows` and `SeatsPerRow` become `Lines` and `Columns`; it gains `Capacity` (number of seats, written
  together with them) and `Active`. Every capacity in the API reads `Capacity`.
- Hall names are 1 to 40 characters and unique without regard to case or outer spaces, with a database index behind it.
- **Numbered names** *(call)*: "Hall 4" and "Sala 4" are the same name. Both are stored as "Hall 4" and shown as "Hall 4"
  in English and "Sala 4" in Spanish everywhere, the editor's name field included. Any other name is shown as typed:
  today's rule, which also turns "Hall Dorada" into "Sala Dorada", is narrowed to names that are "Hall" and a number.
- The migration places Hall 1's seats on the grid with an empty column after seat 10, so it looks almost as today, and
  keeps every seat id, letter and number. No order, ticket or reservation changes.

## 11a. Several halls

**Drawing.** `SeatMap` and `OccupancyMap` draw each seat at its grid position, through one shared layout. The minimum
width on a phone grows with the columns, so a seat keeps the size it has now; a small hall fits without scrolling and
then the "swipe" hint is not shown. The staff map scrolls in the same way *(call)*; today it shrinks to fit, which would
be unreadable with 30 columns. On a large screen a seat is never drawn bigger than Hall 1's are today. Keyboard: left and right go to the next seat of the row, across gaps; up and down go
to the nearest seat by column in the next row that has seats; Home and End go to the ends of the row. The label of a
seat does not change.

**Scheduling.** The screening form gets a "Hall" select with the active halls. With only one it is shown as text. When
editing, the hall is text. The end time and overlap messages name the chosen hall. The day's list shows the hall of
each screening and measures sales against its capacity.

**Where the hall is shown.** Screening answers gain the hall's name.

- Billboard: under each time *(call)*, because the same film can start at the same time in two halls.
- Screening page: in the title line and as the name of the map.
- Counter sale, occupancy list and sales list: next to the time. The sales CSV gains a "Hall" column at the end.
- Tickets, account, the door's screening list, orders, emails and PDF already use the name.
- The home page text stops naming Hall 1: "Pick your seat on a live map of the hall…", "Elige tu butaca en el mapa en
  directo de la sala…".
- **Door:** the verdict for a ticket of another screening also names that screening's hall. With several halls, walking up
  to the wrong one is the usual mistake, and the same film can start in both at the same time.

**Demo halls.** Hall 1 stays as it is. The demo catalogue adds two:

```
Hall 2 (104 seats, 8 rows)      Hall 3 (46 seats, 6 rows)
____SSSSSSSS____                __SSSSS__
SSS_SSSSSSSS_SSS                _SSSSSSS_
SSS_SSSSSSSS_SSS                SSSSSSSSS
SSS_SSSSSSSS_SSS                SSSSSSSSS
________________                SSSSSSSSS
SSS_SSSSSSSS_SSS                AA_SSS_AA
SSS_SSSSSSSS_SSS
SSS_SSSSSSSS_SSS
AA__SSSSSSSS__AA
```

- They are added when the demo catalogue is on and the database has only one hall, so a deleted one does not return.
- Hall 1 keeps its four times a day. Halls 2 and 3 get two each at other times. No film runs in two halls at once in the
  seeded programme. All three get the past fortnight, the coming week, the 16 weeks of history and sales.
- The sales seeder reads each hall's seats from the database instead of assuming 10 rows of 20, which means a new seat
  picker. Hall 1 keeps the sales it gets today.
- Upcoming screenings keep 15 % of the seats free instead of 30 seats: the same in Hall 1, and Hall 3 can fill up.
- A hall that is not active gets no new screenings from the daily top-up, only its past ones.
- The activity history includes the creation of halls 2 and 3.
- A development database that already has history gets the new halls' screenings and sales on the next start.
- Seeding the history may take at most twice as long as today. Measure before and after; if it takes longer, halls 2
  and 3 get history for fewer weeks.

## 11b. The editor

**Halls tab**, only for the box office, after Screenings. Each hall shows a small drawing of its plan, name, capacity,
whether it is active, and how many upcoming screenings it has. Actions: Edit, Duplicate, Deactivate or Activate, Delete.

**The editor** is a page, not a dialog, for creating and editing:

- Name, number of rows and number of columns (aisles included). A new hall starts with 8 rows of 12 seats and a central
  aisle, so 13 columns.
- The plan, with the screen on top, row letters and seat numbers updated live, and the capacity.
- Three tools: Seat, Accessible, Empty. Click or drag to paint cells. Clicking a line's or column's header makes it an
  aisle, or fills it with seats if it is already empty.
- Changing the size keeps what is painted. New cells are seats, except along an existing aisle, which stays an aisle.
- Keyboard: the plan is one tab stop, arrows move, Space or Enter applies the tool, and the headers are buttons. Every
  cell says its row, number and kind.
- On a phone the plan scrolls sideways and cells are at least 24 px. A drag paints with a mouse or pen; with a finger,
  tapping paints and dragging scrolls *(call)*.
- Leaving with unsaved changes asks first.

**What can change**

| | Never had a screening | Has or had screenings |
|---|---|---|
| Plan | yes | no: shown read-only, with the reason and a "Duplicate" button |
| Name | yes | only without upcoming screenings *(call)*, so no ticket names a hall that is not on the door |
| Deactivate, activate | yes | yes; screenings already scheduled go on as normal, and it is not offered for new ones |
| Delete | yes | no: deactivate it |

- "Has or had" counts cancelled and past screenings, because their orders and tickets point to the seats.
- "Upcoming" is scheduled and not ended, so a hall is not renamed while its audience is walking in. Cancelled screenings
  do not count.
- The last active hall cannot be deactivated or deleted. A cinema can have 20 halls at most *(call)*.
- Duplicate opens the editor for a new hall with the same plan and a free name ("Hall 4").

**API**, box office role only:

- `GET /api/admin/auditoriums` and `GET /api/admin/auditoriums/{id}`: name, plan, capacity, active, `upcomingScreenings`,
  `planLocked`.
- `POST /api/admin/auditoriums` and `PUT /api/admin/auditoriums/{id}` with `name` and `plan`.
- `POST …/{id}/deactivate`, `POST …/{id}/activate`, `DELETE …/{id}`.
- A broken rule is a 400 on its field. A refusal is a 409 with a `reason`: `name_taken`, `has_screenings`,
  `has_upcoming_screenings`, `last_active`, `too_many`. The web has a text for each one in both languages.
- The public `GET /api/auditoriums` keeps working and gains the new fields; `rows` and `seatsPerRow` become `lines` and
  `columns`. Creating a screening in an inactive hall is refused.

**Races.** Editing, deactivating and deleting a hall, and creating a screening in it, take the hall's existing schedule
lock and check again inside it. So a plan cannot change while its first screening is being created. Rules about all the
halls (the last active one, at most 20, unique names) need one more lock for the whole cinema, taken first by every change
to a hall; creating a screening does not take it. When two people edit the same hall, the last one to save wins.

**Activity log.** Hall created, updated, activated, deactivated and deleted, in the same transaction as the change, with
the name and the capacity. The Activity filter gets a "Halls" category. Saving without changes writes nothing.

## Public demo

- A reset erases `Auditoriums` and `Seats` too and inserts the three demo halls in the same transaction, so whatever a
  visitor did to them is undone. Hall 1 keeps its ids.
- The mark that makes a database erasable is refused also when it has any hall other than an untouched Hall 1. Before
  this block a hall could not be anyone's work; now it can.
- A visitor can write a rude hall name. It lasts until the next reset, like film titles.

## Errors

- Opening the editor of a hall that no longer exists says so and links to the list.
- A 409 when saving keeps what is painted and shows the reason next to the button.
- A hall whose plan got locked while someone was editing it: the save is refused and "Duplicate" keeps the drawing.

## Testing

- **Plan rules:** letters across an empty line, numbers across gaps, trimming, limits, unknown characters, uneven lines.
- **Migration:** from a database at 4423217 with orders: seat ids, letters, numbers, tickets and capacity unchanged.
- **API:** every refusal; the races (plan, deactivation and deletion against the first screening; two people deactivating
  the last two active halls; two halls created as the 20th); numbered names in both languages; two halls at the same time;
  capacity in sales, overview, CSV and occupancy with halls of different sizes.
- **Maps:** gaps drawn, keyboard across gaps and between rows of different length, small and large halls at 375 px.
- **Editor:** painting, headers, resizing, live names, keyboard, unsaved changes, read-only state, both languages.
- **Public demo:** a visitor's hall disappears and an altered demo hall returns after a reset; the mark is refused with
  a hand-made hall.
- **End to end:** the box office draws a hall, schedules a film in it, a customer buys a seat there and the door admits
  it. No page overflows at 375 px, the editor included.

## Left to the builder

Component and file names, how the plan is stored in the form, the exact start times and prices of halls 2 and 3, the
number of history sales per hall, and texts not quoted here, in English and Spanish and in the tone of the existing ones.
