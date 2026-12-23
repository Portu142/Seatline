# Block 12: best-selling seats map

Status: approved by Portu. Date: 2026-12-23. Size: small, one plan of about three tasks.

## Why

The overview says how full the cinema is, by day, film and time. It does not say *where* in a hall people sit. The box office wants to see at a glance which parts of each hall fill up and which stay empty, for example to think about prices or redraw a hall.

## Goals

1. In the Overview tab, a map of one hall where a seat is darker the more often it sells.
2. It follows the period already chosen there (7, 30 or 56 days) and has its own hall selector.
3. The figures use the same sale rule as the rest of the overview.

**Non-goals:** revenue per seat, filters by film or time, prices by zone, comparison with the previous period, a CSV of seats, live updates.

**It would be a failure if** the map disagreed with the occupancy figures above it, or if colour were the only way to read it.

## Approaches

| Approach | Trade-off |
|---|---|
| **A chart in Overview (chosen by Portu)** | Shares the period and sits next to the other figures; the page gets longer |
| A page per hall, from the Halls tab | More room, next to the plan; hidden, and needs its own period selector |
| A new tab | There are already thirteen; rejected |

## What it shows

Items marked *(call)* are my decisions; the rest was agreed in the conversation.

- **Place:** the last chart of the Overview tab, full width. Title "Which seats sell best?" / "¿Qué butacas se venden más?", a question like the other charts.
- **Measure:** the share of the hall's screenings in the period in which that seat was sold. Screenings and sales are those of `SaleRows`: Scheduled screenings, tickets that are not Cancelled, of Paid orders, online and at the counter.
- **Hall selector:** the halls with screenings in the period, in natural order, the first one chosen. An inactive hall appears if it had screenings. With a single hall its name is shown as text *(call)*. If a new period leaves out the chosen hall, the first one is shown and the selector says so *(call)*.
- **Colour:** the ink scale of the weekday and time chart, with the same steps for every hall, so two halls can be compared. A seat never sold has only its outline.
- **Summary above the map:** the row that sells most and the one that sells least, with their average, and beside the hall the number of screenings: "Row B sells best, in 80% of screenings, and row F least, in 14%". One row, or all rows equal: only the average *(call)*. Nothing sold, or so little that every row rounds to 0%: it says so. With one screening the sentence speaks of the row's seats ("with 80% of its seats sold").
- **Detail:** hovering, focusing or tapping a seat shows "Row C, seat 5" and "Sold in 81 of 100 screenings (81%)". Accessible seats keep their mark and say so.
- **Keyboard:** one tab stop; the arrows move between seats as on the customer map.
- **Table view**, like the other charts: one line per seat with row, seat, percentage and screenings sold.
- **Phone:** the map scrolls inside its box, never the page, starts at its middle and shows the "Swipe sideways" hint of the customer map.
- **States:** its own loading, error with retry, and empty state, so a failure here does not hide the other charts *(call)*.

## API

`GET /api/admin/overview/seats?from&to&auditoriumId`, admin only, with the range rules of `/overview` (inclusive cinema days, at most 366, 400 otherwise).

- It answers the halls with screenings in the period (`id`, `name`, `screenings`), and for one hall: its `id`, `lines`, `columns`, `screenings` and its seats (`row`, `number`, `line`, `column`, the kind of seat as the other maps send it, and `sold`).
- Without `auditoriumId`, or with one that has no screenings in the period, the first hall. No screenings at all: an empty list and no hall.
- One grouped query over the tickets of that hall's screenings. No migration.

A plan is locked from the hall's first screening, so the seats of a hall with sales never change and any period can be compared.

## Tests

- **API:** cancelled tickets, refunded orders and cancelled screenings do not count; counter sales do; the edges of the period in cinema time; the sum of all seats equals the tickets sold that `/overview` gives for the same range; hall order and fallback; permissions; bad range.
- **Web:** colour steps, summary cases (ties, one row, nothing sold), detail text in both languages, keyboard, table, hall change, period change, loading, error and empty.
- **Browser:** the three demo halls, light and dark, 1280 and 375 px. The Overview tab in the e2e layout test.
- README: the feature and the route.
