using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Emails;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tickets;

namespace Seatline.Api.Data;

/// <summary>
/// Sells seats in the demo halls (<see cref="DemoHalls"/>) so every screen (seat map, occupancy, sales, "My tickets",
/// door) shows a cinema in use. It writes exactly the rows a confirmed purchase produces (a Paid simulated order with
/// its seats, one Sold reservation and one ticket per seat) but never an email to send. Buyers are hidden audience
/// accounts, plus a small history for <c>customer@</c>, whose two orders get a
/// <see cref="OutgoingEmailStatus.NotSent"/> email row (composed like <see cref="TicketBackfill"/> does, never claimed
/// by the sender) so the in-app viewer can show it.
/// On a first fill, <see cref="CancelledOrders"/> orders of upcoming screenings are shown as cancelled by their
/// customer (Refunded, tickets Cancelled, seats free, a NotSent confirmation and cancellation row each). A screening
/// is filled only while it has no order (any status) and no reservation, so real sales are never mixed with seeded
/// ones. Each screening is one transaction: the unique indexes still apply, and a violation rolls back that screening
/// only. On every run, tickets of seeded orders whose screening has since started are marked Used by the same
/// per-order rule (see <c>AgeAsync</c>), so a long-lived database keeps looking used. One more upcoming screening
/// gets <see cref="PartlyCancelledOrders"/> order that stays Paid but whose last seat was cancelled (a Refunded
/// record that does not close the order, that ticket Cancelled, its seat free, a NotSent cancellation row). One more
/// upcoming screening gets <see cref="CounterOrders"/> counter sales by <c>admin@</c> (cash and card, with and without
/// an address for the tickets): Paid, no customer, tickets Valid, and never an email row. All these special orders are
/// in Hall 1, which is filled first: it sells the same with the other halls as without them.
/// </summary>
public static class DemoSalesSeeder
{
    public const int AudienceCount = 12;

    /// <summary>How many seeded orders are customer-cancelled (one in each of that many upcoming screenings).</summary>
    public const int CancelledOrders = 3;

    /// <summary>How many seeded orders are partly cancelled: Paid, with one seat cancelled and refunded.</summary>
    public const int PartlyCancelledOrders = 1;

    /// <summary>How many seeded orders are counter sales: cash with and without an email, card with and without.</summary>
    public const int CounterOrders = 4;

    /// <summary>Share of the hall every upcoming screening keeps free, so the demo can always buy.</summary>
    public const int FreePercentUpcoming = 15;

    /// <summary>
    /// Payment ids of seeded orders start with this, unlike real simulated payments (<c>sim_pay_</c>) and Stripe
    /// (<c>pi_</c>): <see cref="TicketBackfill"/> uses it to leave them without a confirmation email row.
    /// </summary>
    public const string PaymentIdPrefix = "sim_seed_";

    /// <summary>One order in this many of the history is a counter sale (about 15 % of the tickets).</summary>
    public const int HistoryCounterEvery = 7;

    /// <summary>Counter sales are paid between this many and <see cref="CounterLatest"/> minutes before the start.</summary>
    private const int CounterLatest = 90;
    private const int CounterEarliest = 50;

    private const string CustomerEmail = "customer@seatline.dev";
    private const string ValidatorEmail = "validator@seatline.dev";
    private const string AdminEmail = "admin@seatline.dev";
    private const double MinFill = 0.15;
    private const double MaxFill = 0.85;
    private const double NoShowChance = 0.1;
    private const double ReducedChance = 0.2;
    private const double CouponChance = 0.15;

    private static readonly string[] AudienceNames =
    [
        "Marta Gil", "Javier Soler", "Carmen Vidal", "Pablo Herrero", "Elena Campos", "Sergio Pastor",
        "Irene Molina", "Álvaro Castro", "Nuria Prieto", "Hugo Serrano", "Alba Lozano", "Diego Cano",
    ];

    /// <summary>The counter sales seeded in order: payment method and the address given for the tickets, if any.</summary>
    private static readonly (string Method, string? Email)[] CounterSales =
    [
        (PaymentMethods.Cash, "walkin-1@seatline.invalid"),
        (PaymentMethods.Cash, null),
        (PaymentMethods.Card, "walkin-2@seatline.invalid"),
        (PaymentMethods.Card, null),
    ];

    public static string AudienceEmail(int n) => $"audience-{n}@seatline.invalid";

    /// <summary>The seats an upcoming screening keeps free in a hall of that capacity, rounded up (30 in Hall 1).</summary>
    public static int FreeSeatsUpcoming(int capacity) => (capacity * FreePercentUpcoming + 99) / 100;

    public static string PaymentId(Guid orderId) => $"{PaymentIdPrefix}{orderId:N}";

    /// <summary>
    /// Share of the hall (0.15-0.85) sold for a screening: low on weekday afternoons, higher in the evening and from
    /// Friday to Sunday, with a deterministic per-screening variation.
    /// </summary>
    public static double TargetFill(Guid screeningId, DateTimeOffset startsAt, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(startsAt, zone);
        var time = local.TimeOfDay;
        var fill = time < new TimeSpan(17, 0, 0) ? 0.22
            : time < new TimeSpan(20, 0, 0) ? 0.38
            : time < new TimeSpan(22, 30, 0) ? 0.58
            : 0.48;
        if (local.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            fill += 0.17;
        }

        fill += (new Random(Seed(screeningId)).NextDouble() * 2 - 1) * 0.12;
        return Math.Clamp(fill, MinFill, MaxFill);
    }

    /// <summary>
    /// Fills every eligible screening of the demo fortnight and returns how many were filled, then lets the tickets of
    /// seeded orders whose screening has started be used.
    /// </summary>
    public static async Task<int> SeedAsync(
        AppDbContext db,
        UserManager<AppUser> users,
        TicketDocuments documents,
        TicketEmailComposer composer,
        TimeProvider clock,
        ScreeningOptions options,
        CancellationToken ct)
    {
        var filled = await FillEligibleAsync(db, users, documents, composer, clock, options, ct);
        var validator = (await users.FindByEmailAsync(ValidatorEmail))?.Id;
        var customer = (await users.FindByEmailAsync(CustomerEmail))?.Id;
        await AgeAsync(db, clock.GetUtcNow(), validator, customer, ct);
        return filled;
    }

    /// <summary>
    /// Sells the past screenings of the demo history (<see cref="DemoCatalogSeeder.HistoryWeeks"/> weeks ending
    /// yesterday, minus the demo fortnight's own past week, which <see cref="SeedAsync"/> keeps seeding as before).
    /// Same rules as the fortnight: only screenings with no order and no reservation, one transaction each, the same
    /// fill model and pricing (without coupons, so the demo coupon keeps its uses). Every ticket is Used. One order in
    /// <see cref="HistoryCounterEvery"/> is a whole counter sale by <c>admin@</c> (cash and card alternating, no
    /// customer, no address, never an email row). Afterwards the days the fortnight seeder filled get their counter sales
    /// by converting orders (see <see cref="ConvertPastFortnightToCounterAsync"/>). Returns how many screenings were
    /// filled.
    /// </summary>
    public static async Task<int> SeedHistoryAsync(
        AppDbContext db,
        UserManager<AppUser> users,
        TimeProvider clock,
        ScreeningOptions options,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var windowStart = DemoCatalogSeeder.ToUtc(today.AddDays(-DemoCatalogSeeder.HistoryWeeks * 7), TimeSpan.Zero, zone);
        var windowEnd = DemoCatalogSeeder.ToUtc(today.AddDays(-DemoCatalogSeeder.DaysBack), TimeSpan.Zero, zone);

        var screenings = await db.Screenings.AsNoTracking()
            .Where(s => DemoHalls.Ids.Contains(s.AuditoriumId)
                && s.Status == ScreeningStatus.Scheduled
                && s.StartsAt >= windowStart
                && s.StartsAt < windowEnd
                && !db.Orders.Any(o => o.ScreeningId == s.Id)
                && !db.SeatReservations.Any(r => r.ScreeningId == s.Id))
            .OrderBy(s => s.StartsAt)
            .Select(s => new Candidate(s.Id, s.AuditoriumId, s.StartsAt, s.Price))
            .ToListAsync(ct);
        var admin = (await users.FindByEmailAsync(AdminEmail))?.Id;
        var filled = 0;
        if (screenings.Count > 0)
        {
            var audience = await EnsureAudienceAsync(users, clock, ct);
            var validator = (await users.FindByEmailAsync(ValidatorEmail))?.Id;
            var pricing = await PricingPlan.LoadAsync(db, today, ct);
            var halls = await HallSeats.LoadAsync(db, ct);
            foreach (var screening in HallOneFirst(screenings, s => s.HallId))
            {
                if (await FillAsync(
                    db, null, null, screening, halls[screening.HallId], audience, null, validator, pricing, now, zone,
                    false, false, admin, ct, history: true))
                {
                    filled++;
                }
            }
        }

        if (admin is { } seller)
        {
            var customer = (await users.FindByEmailAsync(CustomerEmail))?.Id;
            await ConvertPastFortnightToCounterAsync(db, seller, customer, now, windowStart, ct);
        }

        return filled;
    }

    /// <summary>
    /// Gives the days the fortnight seeder filled (its past week, and on a long-lived database every day it filled
    /// earlier) their counter sales: in each started screening that has seeded orders and no counter order, every
    /// <see cref="HistoryCounterEvery"/>-th Paid seeded order (by id) without a refund, a coupon or <c>customer@</c>
    /// becomes a whole counter order, cash and card in turn. Seats, tickets and revenue stay as they were. A screening
    /// with fewer such orders than that gets none, on a later run either; in the others that run finds a counter order
    /// and changes nothing.
    /// </summary>
    private static async Task ConvertPastFortnightToCounterAsync(
        AppDbContext db, Guid sellerId, Guid? customerId, DateTimeOffset now, DateTimeOffset windowStart, CancellationToken ct)
    {
        var screenings = await db.Screenings.AsNoTracking()
            .Where(s => DemoHalls.Ids.Contains(s.AuditoriumId)
                && s.StartsAt >= windowStart
                && s.StartsAt < now
                && db.Orders.Count(o => o.ScreeningId == s.Id && o.ProviderPaymentId!.StartsWith(PaymentIdPrefix))
                    >= HistoryCounterEvery
                && !db.Orders.Any(o => o.ScreeningId == s.Id && o.Provider == PaymentProviders.Counter))
            .OrderBy(s => s.StartsAt)
            .Select(s => new { s.Id, s.AuditoriumId })
            .ToListAsync(ct);
        var method = PaymentMethods.Cash;
        foreach (var screeningId in HallOneFirst(screenings, s => s.AuditoriumId).Select(s => s.Id))
        {
            var orders = await db.Orders
                .Where(o => o.ScreeningId == screeningId
                    && o.Status == OrderStatus.Paid
                    && o.Provider == PaymentProviders.Simulated
                    && o.CouponId == null
                    && o.UserId != customerId
                    && o.ProviderPaymentId!.StartsWith(PaymentIdPrefix)
                    && !db.Refunds.Any(r => r.OrderId == o.Id))
                .OrderBy(o => o.Id)
                .ToListAsync(ct);
            var chosen = orders.Where((_, i) => (i + 1) % HistoryCounterEvery == 0).ToList();
            if (chosen.Count == 0)
            {
                continue;
            }

            var holds = chosen.Select(o => o.HoldId).ToList();
            var reservations = await db.SeatReservations.Where(r => holds.Contains(r.HoldId)).ToListAsync(ct);
            var chosenIds = chosen.Select(o => o.Id).ToList();
            var tickets = (await db.Tickets.Where(t => chosenIds.Contains(t.OrderId)).ToListAsync(ct)).ToLookup(t => t.OrderId);
            var startsAt = await db.Screenings.AsNoTracking().Where(s => s.Id == screeningId).Select(s => s.StartsAt).SingleAsync(ct);
            foreach (var order in chosen)
            {
                order.SoldById = sellerId;
                order.UserId = null;
                order.CustomerEmail = null;
                order.PaymentMethod = method;
                order.Provider = PaymentProviders.Counter;
                order.ProviderSessionId = null;
                order.Language = OrderLanguages.Spanish;
                // Paid at the box office just before the film, not at the hour the web order was placed.
                var paidAt = CounterPaidAt(startsAt, now, (int)((uint)Seed(order.Id) >> 1));
                order.PaidAt = paidAt;
                order.CreatedAt = paidAt.AddMinutes(-(1 + (int)((uint)Seed(order.Id) >> 1) % 4));
                foreach (var ticket in tickets[order.Id])
                {
                    ticket.CreatedAt = paidAt;
                }
                method = method == PaymentMethods.Cash ? PaymentMethods.Card : PaymentMethods.Cash;
            }

            var createdById = chosen.ToDictionary(o => o.HoldId, o => o.CreatedAt);
            foreach (var reservation in reservations)
            {
                reservation.UserId = sellerId;
                reservation.CreatedAt = createdById[reservation.HoldId];
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// Hall 1's first, then the rest, each part in the order given: what is handed out while seeding (coupon uses,
    /// cash and card in turn) reaches Hall 1 as if it were alone.
    /// </summary>
    private static IEnumerable<T> HallOneFirst<T>(IEnumerable<T> screenings, Func<T, Guid> hallId) =>
        screenings.OrderBy(s => hallId(s) != HallLayout.AuditoriumId);

    private static async Task<int> FillEligibleAsync(
        AppDbContext db,
        UserManager<AppUser> users,
        TicketDocuments documents,
        TicketEmailComposer composer,
        TimeProvider clock,
        ScreeningOptions options,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var windowStart = DemoCatalogSeeder.ToUtc(today.AddDays(-DemoCatalogSeeder.DaysBack), TimeSpan.Zero, zone);
        var windowEnd = DemoCatalogSeeder.ToUtc(today.AddDays(DemoCatalogSeeder.DaysAhead), TimeSpan.Zero, zone);

        var screenings = await db.Screenings.AsNoTracking()
            .Where(s => DemoHalls.Ids.Contains(s.AuditoriumId)
                && s.Status == ScreeningStatus.Scheduled
                && s.StartsAt >= windowStart
                && s.StartsAt < windowEnd
                && !db.Orders.Any(o => o.ScreeningId == s.Id)
                && !db.SeatReservations.Any(r => r.ScreeningId == s.Id))
            .OrderBy(s => s.StartsAt)
            .Select(s => new Candidate(s.Id, s.AuditoriumId, s.StartsAt, s.Price))
            .ToListAsync(ct);
        if (screenings.Count == 0)
        {
            return 0;
        }

        var audience = await EnsureAudienceAsync(users, clock, ct);
        var validator = (await users.FindByEmailAsync(ValidatorEmail))?.Id;
        var pricing = await PricingPlan.LoadAsync(db, today, ct);

        var halls = await HallSeats.LoadAsync(db, ct);

        // The special orders are Hall 1's. customer@ gets a tidy history (one upcoming order, one past order with used
        // tickets) only on a clean account.
        var hallOne = screenings.Where(s => s.HallId == HallLayout.AuditoriumId).ToList();
        var customer = await users.FindByEmailAsync(CustomerEmail);
        Candidate? customerUpcoming = null;
        Candidate? customerPast = null;
        if (customer is not null && !await db.Orders.AnyAsync(o => o.UserId == customer.Id, ct))
        {
            var upcoming = hallOne.Where(s => s.StartsAt > now).ToList();
            customerUpcoming = upcoming.FirstOrDefault(s => s.StartsAt > now.AddDays(1)) ?? upcoming.LastOrDefault();
            var past = hallOne.Where(s => s.StartsAt < now).ToList();
            customerPast = past.LastOrDefault(s => s.StartsAt < now.AddHours(-3)) ?? past.FirstOrDefault();
        }

        var cancelling = await CancellationScreeningsAsync(db, hallOne, now, ct);
        var partly = await PartialCancellationScreeningAsync(db, hallOne, cancelling, now, ct);
        var admin = (await users.FindByEmailAsync(AdminEmail))?.Id;
        var counter = admin is null ? null : await CounterScreeningAsync(db, hallOne, cancelling, partly, now, ct);
        var filled = 0;
        foreach (var screening in HallOneFirst(screenings, s => s.HallId))
        {
            Guid? customerId = screening == customerUpcoming || screening == customerPast ? customer!.Id : null;
            if (await FillAsync(
                db, documents, composer, screening, halls[screening.HallId], audience, customerId, validator, pricing, now, zone,
                cancelling.Contains(screening), screening == partly, screening == counter ? admin : null, ct))
            {
                filled++;
            }
        }

        return filled;
    }

    /// <summary>
    /// The upcoming screenings that get one customer-cancelled order: evenly spread over the upcoming ones (a quarter,
    /// a half and three quarters of the way), and none once a seeded cancellation exists, so a later run for newly
    /// created screenings does not add more.
    /// </summary>
    private static async Task<HashSet<Candidate>> CancellationScreeningsAsync(
        AppDbContext db, IReadOnlyList<Candidate> screenings, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.Orders.AnyAsync(
                o => o.RefundReason == RefundReasons.CustomerCancelled
                    && o.ProviderPaymentId != null && o.ProviderPaymentId.StartsWith(PaymentIdPrefix), ct))
        {
            return [];
        }

        var upcoming = screenings.Where(s => s.StartsAt > now).ToList();
        if (upcoming.Count <= CancelledOrders)
        {
            return [];
        }

        return [.. Enumerable.Range(1, CancelledOrders).Select(n => upcoming[n * upcoming.Count / (CancelledOrders + 1)])];
    }

    /// <summary>
    /// The upcoming screening (not one of the fully cancelled ones) whose first group of two or more seats cancels
    /// its last seat: about three eighths of the way through the upcoming ones. None once a seeded partial
    /// cancellation exists, so a later run for newly created screenings does not add more.
    /// </summary>
    private static async Task<Candidate?> PartialCancellationScreeningAsync(
        AppDbContext db,
        IReadOnlyList<Candidate> screenings,
        HashSet<Candidate> cancelling,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (await db.Refunds.AnyAsync(
                r => !r.ClosesOrder
                    && db.Orders.Any(o => o.Id == r.OrderId
                        && o.ProviderPaymentId != null && o.ProviderPaymentId.StartsWith(PaymentIdPrefix)), ct))
        {
            return null;
        }

        var upcoming = screenings.Where(s => s.StartsAt > now && !cancelling.Contains(s)).ToList();
        return upcoming.Count == 0 ? null : upcoming[upcoming.Count * 3 / 8];
    }

    /// <summary>
    /// The upcoming screening (not one of the cancelled ones) that gets the counter sales: about five eighths of the
    /// way through the upcoming ones. None once a seeded counter sale exists, so a later run for newly created
    /// screenings does not add more.
    /// </summary>
    private static async Task<Candidate?> CounterScreeningAsync(
        AppDbContext db,
        IReadOnlyList<Candidate> screenings,
        HashSet<Candidate> cancelling,
        Candidate? partly,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (await db.Orders.AnyAsync(
                o => o.Provider == PaymentProviders.Counter
                    && o.ProviderPaymentId != null && o.ProviderPaymentId.StartsWith(PaymentIdPrefix), ct))
        {
            return null;
        }

        var upcoming = screenings.Where(s => s.StartsAt > now && !cancelling.Contains(s) && s != partly).ToList();
        return upcoming.Count == 0 ? null : upcoming[upcoming.Count * 5 / 8];
    }

    private static async Task<bool> FillAsync(
        AppDbContext db,
        TicketDocuments? documents,
        TicketEmailComposer? composer,
        Candidate screening,
        HallSeats hall,
        IReadOnlyList<Guid> audience,
        Guid? customerId,
        Guid? validatorId,
        PricingPlan pricing,
        DateTimeOffset now,
        TimeZoneInfo zone,
        bool cancelOne,
        bool partlyCancelOne,
        Guid? counterSellerId,
        CancellationToken ct,
        bool history = false)
    {
        var snapshot = pricing.Snapshot();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Re-checked inside the transaction: a customer may have held a seat since the candidates were read.
            if (await db.Orders.AnyAsync(o => o.ScreeningId == screening.Id, ct)
                || await db.SeatReservations.AnyAsync(r => r.ScreeningId == screening.Id, ct))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return false;
            }

            var started = screening.StartsAt <= now;
            var plan = new SalePlan(
                screening, hall, now, started, validatorId, pricing, new Random(Seed(screening.Id)));
            var target = (int)Math.Round(TargetFill(screening.Id, screening.StartsAt, zone) * hall.Capacity);
            if (!started && !history)
            {
                target = Math.Min(target, hall.Capacity - FreeSeatsUpcoming(hall.Capacity));
            }

            if (customerId is { } customer)
            {
                var (order, tickets) = plan.Add(
                    db, customer, plan.CustomerSeats(), OrderLanguages.Spanish, forceUsed: true, allowCoupon: false);
                var document = await documents!.ForIssuedAsync(order, tickets, ct);
                db.OutgoingEmails.Add(composer!.Compose(document, sendingEnabled: false, order.PaidAt!.Value));
            }

            if (counterSellerId is { } seller && !history)
            {
                foreach (var (method, email) in CounterSales)
                {
                    var seats = plan.PickSeats(2);
                    if (seats.Count > 0)
                    {
                        plan.Add(
                            db, seller, seats, OrderLanguages.Spanish, forceUsed: false, allowCoupon: false,
                            counter: new CounterSale(method, email));
                    }
                }
            }

            var orderNumber = 0;
            var counterMethods = Seed(screening.Id) % 2 == 0 ? PaymentMethods.Cash : PaymentMethods.Card;
            while (plan.Sold < target)
            {
                var size = Math.Min(plan.GroupSize(), target - plan.Sold);
                var seats = plan.PickSeats(size);
                if (seats.Count == 0)
                {
                    break;
                }

                var language = plan.Random.NextDouble() < 0.75 ? OrderLanguages.Spanish : OrderLanguages.English;
                var cancelled = cancelOne;
                cancelOne = false; // the first group of the screening is the one that cancels
                var partly = partlyCancelOne && seats.Count >= 2; // the first group of two or more is the one
                partlyCancelOne &= !partly;
                if (history)
                {
                    // Whole orders: every HistoryCounterEvery-th one is sold at the counter, cash and card in turn.
                    orderNumber++;
                    var counterSale = counterSellerId is not null && orderNumber % HistoryCounterEvery == 0;
                    var method = counterMethods;
                    if (counterSale)
                    {
                        counterMethods = method == PaymentMethods.Cash ? PaymentMethods.Card : PaymentMethods.Cash;
                    }

                    plan.Add(
                        db,
                        counterSale ? counterSellerId!.Value : audience[plan.Random.Next(audience.Count)],
                        seats,
                        counterSale ? OrderLanguages.Spanish : language,
                        forceUsed: true,
                        allowCoupon: false,
                        counter: counterSale ? new CounterSale(method, null) : null);
                    continue;
                }

                var (order, tickets) = plan.Add(
                    db, audience[plan.Random.Next(audience.Count)], seats, language, forceUsed: false, allowCoupon: true,
                    cancelled, partly);
                if (cancelled)
                {
                    await AddCancellationEmailsAsync(db, documents!, composer!, order, tickets, ct);
                }
                else if (partly)
                {
                    await AddPartialCancellationEmailAsync(db, documents!, composer!, order, tickets, ct);
                }
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (PostgresErrors.IsUniqueViolation(e))
        {
            // Someone took one of these seats meanwhile (or another instance is seeding): leave this screening alone.
            await transaction.RollbackAsync(CancellationToken.None);
            pricing.Restore(snapshot);
            return false;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// The rows a customer cancel leaves behind: the confirmation as it was sent (built while the tickets were Valid),
    /// then the tickets Cancelled and the cancellation notice, both <see cref="OutgoingEmailStatus.NotSent"/>.
    /// </summary>
    private static async Task AddCancellationEmailsAsync(
        AppDbContext db,
        TicketDocuments documents,
        TicketEmailComposer composer,
        Order order,
        IReadOnlyList<Ticket> tickets,
        CancellationToken ct)
    {
        var confirmation = await documents.ForIssuedAsync(order, tickets, ct);
        db.OutgoingEmails.Add(composer.Compose(confirmation, sendingEnabled: false, order.PaidAt!.Value));
        foreach (var ticket in tickets)
        {
            ticket.Status = TicketStatus.Cancelled;
        }

        var cancellation = await documents.ForIssuedAsync(order, tickets, ct);
        var refundId = tickets[0].RefundId!.Value; // the record SalePlan.Add made for the cancelled order
        var email = composer.ComposeCancellation(
            cancellation,
            refundId,
            new CancellationNotice(RefundReasons.CustomerCancelled, order.Amount, SeatsRemain: false),
            sendingEnabled: false,
            order.ClosedAt!.Value);
        db.OutgoingEmails.Add(email);
    }

    /// <summary>
    /// The notice of a partial cancel: only the cancelled seat's ticket, linked to its refund record, "the other seats
    /// are still valid". The order's confirmation is not part of the seed (as with any order that is not customer@'s).
    /// </summary>
    private static async Task AddPartialCancellationEmailAsync(
        AppDbContext db,
        TicketDocuments documents,
        TicketEmailComposer composer,
        Order order,
        IReadOnlyList<Ticket> tickets,
        CancellationToken ct)
    {
        var cancelled = tickets.Single(t => t.Status == TicketStatus.Cancelled);
        var refund = db.Refunds.Local.Single(r => r.Id == cancelled.RefundId);
        var document = await documents.ForIssuedAsync(order, [cancelled], ct);
        db.OutgoingEmails.Add(composer.ComposeCancellation(
            document,
            refund.Id,
            new CancellationNotice(RefundReasons.CustomerCancelled, refund.Amount, SeatsRemain: true),
            sendingEnabled: false,
            refund.CreatedAt));
    }

    private static async Task<IReadOnlyList<Guid>> EnsureAudienceAsync(
        UserManager<AppUser> users, TimeProvider clock, CancellationToken ct)
    {
        var ids = new List<Guid>(AudienceCount);
        for (var n = 1; n <= AudienceCount; n++)
        {
            ct.ThrowIfCancellationRequested();
            var email = AudienceEmail(n);
            if (await users.FindByEmailAsync(email) is { } existing)
            {
                ids.Add(existing.Id);
                continue;
            }

            var user = new AppUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = AudienceNames[(n - 1) % AudienceNames.Length],
                CreatedAt = clock.GetUtcNow(),
            };

            // Nobody signs in as an audience member: the password is random and thrown away.
            Check(await users.CreateAsync(user, RandomPassword()), email);
            Check(await users.AddToRoleAsync(user, Roles.Customer), email);
            ids.Add(user.Id);
        }

        return ids;
    }

    private static void Check(IdentityResult result, string email)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not seed {email}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
        }
    }

    /// <summary>32 random letters and digits with at least one of each kind the password rules ask for.</summary>
    private static string RandomPassword()
    {
        const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        while (true)
        {
            var password = RandomNumberGenerator.GetString(chars, 32);
            if (password.Any(char.IsUpper) && password.Any(char.IsLower) && password.Any(char.IsDigit))
            {
                return password;
            }
        }
    }

    /// <summary>
    /// Marks as Used the tickets of seeded orders whose screening has started, with the draws <see cref="SalePlan"/>
    /// uses (seeded by the order id): about one group in ten never shows up, the others arrive between the door
    /// opening and 13 minutes into the film, and only once that moment has passed. Only Valid tickets change, so a
    /// ticket is never un-used and a second run changes nothing. Real orders are never touched.
    /// </summary>
    private static async Task AgeAsync(
        AppDbContext db, DateTimeOffset now, Guid? validatorId, Guid? customerId, CancellationToken ct)
    {
        var orderIds = await db.Tickets.AsNoTracking()
            .Where(t => t.Status == TicketStatus.Valid
                && db.Screenings.Any(s => s.Id == t.ScreeningId
                    && s.Status == ScreeningStatus.Scheduled && s.StartsAt <= now)
                && db.Orders.Any(o => o.Id == t.OrderId
                    && o.ProviderPaymentId != null && o.ProviderPaymentId.StartsWith(PaymentIdPrefix)))
            .Select(t => t.OrderId)
            .Distinct()
            .ToListAsync(ct);
        if (orderIds.Count == 0)
        {
            return;
        }

        var orders = await db.Orders.AsNoTracking()
            .Where(o => orderIds.Contains(o.Id))
            .Join(db.Screenings, o => o.ScreeningId, s => s.Id, (o, s) => new { o.Id, o.UserId, s.StartsAt })
            .ToDictionaryAsync(o => o.Id, ct);
        var tickets = (await db.Tickets.Where(t => orderIds.Contains(t.OrderId)).ToListAsync(ct)).ToLookup(t => t.OrderId);

        foreach (var (orderId, order) in orders)
        {
            var arrivals = new Random(Seed(orderId));
            var rolledNoShow = arrivals.NextDouble() < NoShowChance;
            if (rolledNoShow && order.UserId != customerId)
            {
                continue;
            }

            MarkArrived(tickets[orderId], arrivals, order.StartsAt, now, validatorId);
        }

        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    /// <summary>
    /// The group arrives together between the door opening (45 min before) and 13 min into the film, a few seconds
    /// apart per ticket. Whoever has not arrived by <paramref name="now"/> keeps a Valid ticket. The draws are made for
    /// every ticket in seat order, used or not, so a replay lands on the same moments.
    /// </summary>
    private static void MarkArrived(
        IEnumerable<Ticket> tickets, Random arrivals, DateTimeOffset startsAt, DateTimeOffset now, Guid? validatorId)
    {
        var arrival = startsAt.AddMinutes(-45 + arrivals.NextDouble() * 58);
        foreach (var ticket in tickets.OrderBy(t => t.Row, StringComparer.Ordinal).ThenBy(t => t.Number))
        {
            if (ticket.Status == TicketStatus.Valid && arrival <= now)
            {
                ticket.Status = TicketStatus.Used;
                ticket.UsedAt = arrival;
                ticket.UsedByUserId = validatorId;
            }

            arrival = arrival.AddSeconds(arrivals.Next(4, 20));
        }
    }

    /// <summary>
    /// When a counter sale of a screening is paid: <see cref="CounterEarliest"/> to <see cref="CounterLatest"/> minutes
    /// before it starts, picked by <paramref name="draw"/>, so the door never sees the ticket before it was bought
    /// (arrivals begin 45 minutes before the start). A screening still ahead gets a sale made some time within the last
    /// two hours instead: never in the future. <paramref name="draw"/> is not negative.
    /// </summary>
    private static DateTimeOffset CounterPaidAt(DateTimeOffset startsAt, DateTimeOffset now, int draw)
    {
        var paidAt = startsAt.AddMinutes(-(CounterEarliest + draw % (CounterLatest - CounterEarliest + 1)));
        return paidAt <= now ? paidAt : now.AddMinutes(-(1 + draw % 120));
    }

    /// <summary>A seed from every byte of the id (stable across runtimes, unlike <see cref="Guid.GetHashCode"/>).</summary>
    private static int Seed(Guid id)
    {
        var bytes = id.ToByteArray();
        return BitConverter.ToInt32(bytes, 0) ^ BitConverter.ToInt32(bytes, 4)
            ^ BitConverter.ToInt32(bytes, 8) ^ BitConverter.ToInt32(bytes, 12);
    }

    private sealed record CounterSale(string Method, string? Email);

    private sealed record Candidate(Guid Id, Guid HallId, DateTimeOffset StartsAt, decimal Price);

    /// <summary>The seats of a hall as they are sold: by row, and in each row by block, the seats between two gaps.</summary>
    private sealed class HallSeats
    {
        private HallSeats(IEnumerable<Seat> seats)
        {
            Rows = [.. seats.GroupBy(s => s.Line).OrderBy(g => g.Key).Select(g => new HallRow([.. g.OrderBy(s => s.Column)]))];
            Capacity = Rows.Sum(r => r.Seats.Count);
            FirstMiddleRow = Rows.Count * 3 / 10;
            LastMiddleRow = Math.Max(FirstMiddleRow, Rows.Count * 8 / 10 - 1);
        }

        public IReadOnlyList<HallRow> Rows { get; }

        public int Capacity { get; }

        /// <summary>The rows most people choose, by position: D to H of Hall 1's ten.</summary>
        public int FirstMiddleRow { get; }

        public int LastMiddleRow { get; }

        /// <summary>The demo halls that exist, by id.</summary>
        public static async Task<Dictionary<Guid, HallSeats>> LoadAsync(AppDbContext db, CancellationToken ct)
        {
            var seats = await db.Seats.AsNoTracking().Where(s => DemoHalls.Ids.Contains(s.AuditoriumId)).ToListAsync(ct);
            return seats.GroupBy(s => s.AuditoriumId).ToDictionary(g => g.Key, g => new HallSeats(g));
        }
    }

    private sealed class HallRow
    {
        private readonly IReadOnlyList<Seat>[] _blockOf;

        public HallRow(IReadOnlyList<Seat> seats)
        {
            Seats = seats;
            _blockOf =
            [
                .. seats.Select((seat, i) => (seat, gaps: seat.Column - i))
                    .GroupBy(x => x.gaps, x => x.seat)
                    .SelectMany(block => Enumerable.Repeat<IReadOnlyList<Seat>>([.. block], block.Count())),
            ];
        }

        /// <summary>From left to right.</summary>
        public IReadOnlyList<Seat> Seats { get; }

        /// <summary>The block that holds the seat at a position of the row.</summary>
        public IReadOnlyList<Seat> BlockAt(int position) => _blockOf[position];
    }

    /// <summary>
    /// What seeded orders are priced with: the Reduced percentage read from the database and the demo coupon, if it
    /// exists and works today. A user takes the coupon on at most one order (one use per account) and never beyond
    /// <see cref="Coupon.MaxUses"/>, counting uses that already exist (so a later run, for newly created screenings,
    /// keeps the rules).
    /// </summary>
    private sealed class PricingPlan(int? reducedPercent, Coupon? coupon, HashSet<Guid> couponUsers, int usesLeft)
    {
        private HashSet<Guid> _users = couponUsers;
        private int _usesLeft = usesLeft;

        public int? ReducedPercent { get; } = reducedPercent;

        public static async Task<PricingPlan> LoadAsync(AppDbContext db, DateOnly today, CancellationToken ct)
        {
            var reduced = await db.TicketTypes.AsNoTracking()
                .Where(t => t.Id == DefaultTicketTypes.ReducedId)
                .Select(t => (int?)t.DiscountPercent)
                .FirstOrDefaultAsync(ct);
            var coupon = await db.Coupons.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Code == DemoCatalogSeeder.DemoCouponCode, ct);
            if (coupon is null || !coupon.Active || coupon.ExpiresOn < today)
            {
                return new PricingPlan(reduced, null, [], 0);
            }

            var users = await CouponRules.ActiveUsesIn(db.Orders.AsNoTracking())
                .Where(o => o.CouponId == coupon.Id)
                .Select(o => o.UserId)
                .ToListAsync(ct);
            return new PricingPlan(reduced, coupon, [.. users.OfType<Guid>()], coupon.MaxUses - users.Count);
        }

        public (HashSet<Guid> Users, int UsesLeft) Snapshot() => ([.. _users], _usesLeft);

        public void Restore((HashSet<Guid> Users, int UsesLeft) snapshot) => (_users, _usesLeft) = snapshot;

        /// <summary>The coupon for this buyer's order when <paramref name="roll"/> allows it, else null; records the use.</summary>
        public Coupon? TakeCoupon(Guid userId, bool roll)
        {
            if (!roll || coupon is null || _usesLeft <= 0 || !_users.Add(userId))
            {
                return null;
            }

            _usesLeft--;
            return coupon;
        }
    }

    /// <summary>The seats of one screening being sold, group by group, and the rows each group adds.</summary>
    private sealed class SalePlan(
        Candidate screening,
        HallSeats hall,
        DateTimeOffset now,
        bool started,
        Guid? validatorId,
        PricingPlan pricing,
        Random random)
    {
        private const double MaxNoShowShare = 0.15;

        private readonly HashSet<Guid> _taken = [];
        private int _noShows;

        public Random Random { get; } = random;

        public int Sold { get; private set; }

        /// <summary>Mostly couples, some singles and small groups.</summary>
        public int GroupSize() => Random.NextDouble() switch
        {
            < 0.15 => 1,
            < 0.60 => 2,
            < 0.82 => 3,
            _ => 4,
        };

        /// <summary>F9 and F10, or any two seats if Hall 1 was redrawn without them.</summary>
        public IReadOnlyList<Seat> CustomerSeats()
        {
            var seats = hall.Rows.SelectMany(r => r.Seats).Where(s => s is { Row: "F", Number: 9 or 10 }).ToList();
            return seats.Count == 2 ? seats : PickSeats(2);
        }

        /// <summary>
        /// Adjacent seats of one block, usually of a middle row; when none fit, any free seats in the middle rows, then
        /// anywhere. Empty only when the hall is full.
        /// </summary>
        public IReadOnlyList<Seat> PickSeats(int size)
        {
            for (var attempt = 0; attempt < 24; attempt++)
            {
                var row = hall.Rows[Random.NextDouble() < 0.8
                    ? Random.Next(hall.FirstMiddleRow, hall.LastMiddleRow + 1)
                    : Random.Next(hall.Rows.Count)];
                // By seat, so a wide block is drawn more often than a narrow one.
                var block = row.BlockAt(Random.Next(row.Seats.Count));
                var starts = Enumerable.Range(0, Math.Max(0, block.Count - size + 1))
                    .Where(first => block.Skip(first).Take(size).All(IsFree))
                    .ToList();
                if (starts.Count > 0)
                {
                    return [.. block.Skip(starts[Random.Next(starts.Count)]).Take(size)];
                }
            }

            var middle = FreeSeats(hall.FirstMiddleRow, hall.LastMiddleRow).Take(size).ToList();
            return middle.Count == size ? middle : [.. FreeSeats(0, hall.Rows.Count - 1).Take(size)];
        }

        /// <summary>One purchase: the Paid order, its Sold reservations and its tickets (used at the door if past).</summary>
        public (Order Order, IReadOnlyList<Ticket> Tickets) Add(
            AppDbContext db,
            Guid userId,
            IReadOnlyList<Seat> seats,
            string language,
            bool forceUsed,
            bool allowCoupon,
            bool cancelled = false,
            bool partlyCancelled = false,
            CounterSale? counter = null)
        {
            var latest = new[] { now, screening.StartsAt.AddMinutes(-10) }.Min();
            var draw = Random.Next(0, 3 * 24 * 60);
            // A counter sale happens at the box office just before the film, whatever the web orders' hours.
            var paidAt = counter is null ? latest.AddMinutes(-draw) : CounterPaidAt(screening.StartsAt, now, draw);
            var createdAt = paidAt.AddMinutes(-Random.Next(1, 5));
            var orderId = Guid.CreateVersion7(createdAt);
            var holdId = Guid.CreateVersion7(createdAt);

            // Same draws whatever the data, so a missing type or coupon never shifts the rest of the sale.
            var inputs = seats.Select(seat =>
            {
                var reduced = Random.NextDouble() < ReducedChance && pricing.ReducedPercent is not null;
                return new PricedSeatInput(
                    seat.Id,
                    seat.Row,
                    seat.Number,
                    reduced ? DefaultTicketTypes.ReducedId : DefaultTicketTypes.GeneralId,
                    reduced ? pricing.ReducedPercent!.Value : 0);
            }).ToList();
            // A cancelled order holds no coupon use (the use goes back with the refund), but the draw is the same.
            var couponRoll = allowCoupon && Random.NextDouble() < CouponChance;
            var coupon = allowCoupon && !cancelled ? pricing.TakeCoupon(userId, couponRoll) : null;
            var quote = PriceCalculator.Quote(
                screening.Price, inputs, coupon is null ? null : new CouponTerms(coupon.Kind, coupon.Value));

            var order = new Order
            {
                Id = orderId,
                UserId = counter is null ? userId : null,
                SoldById = counter is null ? null : userId,
                PaymentMethod = counter?.Method,
                CustomerEmail = counter?.Email,
                ScreeningId = screening.Id,
                HoldId = holdId,
                CouponId = coupon?.Id,
                Discount = quote.Discount,
                Amount = quote.Total,
                Status = cancelled ? OrderStatus.Refunded : OrderStatus.Paid,
                RefundReason = cancelled ? RefundReasons.CustomerCancelled : null,
                Provider = counter is null ? PaymentProviders.Simulated : PaymentProviders.Counter,
                ProviderSessionId = counter is null ? $"sim_{orderId:N}" : null,
                ProviderPaymentId = PaymentId(orderId),
                CreatedAt = createdAt,
                PaidAt = paidAt,
                Language = language,
                Seats = [.. quote.Seats.Select(seat => new OrderSeat
                {
                    SeatId = seat.SeatId,
                    Row = seat.Row,
                    Number = seat.Number,
                    TicketTypeId = seat.TicketTypeId,
                    ListPrice = seat.ListPrice,
                    PaidPrice = seat.PaidPrice,
                })],
            };
            if (cancelled)
            {
                // Cancelled some time after paying, never later than now: the seats went back on sale (no reservation).
                order.ClosedAt = new[] { now, paidAt.AddMinutes(Random.Next(20, 24 * 60)) }.Min();
            }

            // A partial cancel gives up the last seat (the group is one row: highest number): no reservation for it.
            var given = partlyCancelled
                ? order.Seats.OrderBy(x => x.Row, StringComparer.Ordinal).ThenBy(x => x.Number).Last()
                : null;
            db.Orders.Add(order);
            db.SeatReservations.AddRange(order.Seats.Where(seat => !cancelled && seat != given).Select(seat => new SeatReservation
            {
                Id = Guid.CreateVersion7(createdAt),
                ScreeningId = screening.Id,
                SeatId = seat.SeatId,
                UserId = userId,
                HoldId = holdId,
                Status = ReservationStatus.Sold,
                ExpiresAt = null,
                CreatedAt = createdAt,
            }));

            var tickets = Ticket.IssueFor(order, paidAt);
            if (started)
            {
                // Per order, not per screening: AgeAsync replays the same draws later, so nothing flips on a restart.
                var arrivals = new Random(Seed(orderId));
                var rolledNoShow = arrivals.NextDouble() < NoShowChance;
                if (forceUsed || !(rolledNoShow && NoShowAllowed(tickets.Count)))
                {
                    MarkArrived(tickets, arrivals, screening.StartsAt, now, validatorId);
                }
            }

            if (cancelled)
            {
                // The customer's cancel refunded the whole order: one Refunded record, which its tickets link to.
                var refund = new Refund
                {
                    Id = Guid.CreateVersion7(order.ClosedAt!.Value),
                    OrderId = orderId,
                    Amount = order.Amount,
                    Reason = RefundReasons.CustomerCancelled,
                    Status = RefundStatus.Refunded,
                    ClosesOrder = true,
                    CreatedAt = order.ClosedAt.Value,
                    CompletedAt = order.ClosedAt.Value,
                };
                refund.IdempotencyKey = Refund.KeyFor(refund.Id);
                db.Refunds.Add(refund);
                foreach (var ticket in tickets)
                {
                    ticket.RefundId = refund.Id;
                }
            }

            if (given is not null)
            {
                // Cancelled some time after paying, never later than now; the order itself stays Paid.
                var at = new[] { now, paidAt.AddMinutes(Random.Next(20, 24 * 60)) }.Min();
                var ticket = tickets.Single(t => t.SeatId == given.SeatId);
                var refund = new Refund
                {
                    Id = Guid.CreateVersion7(at),
                    OrderId = orderId,
                    Amount = ticket.PaidPrice,
                    Reason = RefundReasons.CustomerCancelled,
                    Status = RefundStatus.Refunded,
                    ClosesOrder = false,
                    CreatedAt = at,
                    CompletedAt = at,
                };
                refund.IdempotencyKey = Refund.KeyFor(refund.Id);
                db.Refunds.Add(refund);
                ticket.Status = TicketStatus.Cancelled;
                ticket.RefundId = refund.Id;
            }

            db.Tickets.AddRange(tickets);
            _taken.UnionWith(seats.Select(s => s.Id));
            Sold += seats.Count;
            return (order, tickets);
        }

        /// <summary>A group that rolled a no-show stays away unless that would exceed 15 % of the tickets sold so far.</summary>
        private bool NoShowAllowed(int seats)
        {
            if (_noShows + seats > MaxNoShowShare * Sold)
            {
                return false;
            }

            _noShows += seats;
            return true;
        }

        private bool IsFree(Seat seat) => !_taken.Contains(seat.Id);

        private IEnumerable<Seat> FreeSeats(int firstRow, int lastRow) =>
            hall.Rows.Skip(firstRow).Take(lastRow - firstRow + 1).SelectMany(r => r.Seats).Where(IsFree);
    }
}
