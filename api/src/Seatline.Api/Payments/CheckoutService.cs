using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;

namespace Seatline.Api.Payments;

/// <summary>Outcome of <see cref="CheckoutService.StartAsync"/>.</summary>
public abstract record CheckoutResult
{
    private CheckoutResult()
    {
    }

    public sealed record Started(Guid OrderId, string PaymentUrl) : CheckoutResult;

    /// <summary>No live hold of this user with that id (missing, someone else's, expired or already sold).</summary>
    public sealed record NotFound : CheckoutResult;

    /// <summary>The screening no longer sells seats (cancelled or already started).</summary>
    public sealed record Closed(string Detail) : CheckoutResult;
}

/// <summary>Outcome of <see cref="CheckoutService.PriceAsync"/>.</summary>
public abstract record PricingResult
{
    private PricingResult()
    {
    }

    /// <summary>The coupon is null when none was asked for or it was rejected (<see cref="CouponRejection"/>).</summary>
    public sealed record Priced(
        PriceBreakdown Breakdown,
        Coupon? Coupon,
        string? CouponRejection,
        IReadOnlyDictionary<Guid, TicketType> Types) : PricingResult;

    /// <summary>No live hold of this user with that id.</summary>
    public sealed record NotFound : PricingResult;

    /// <summary>The screening no longer sells seats.</summary>
    public sealed record Closed(string Detail) : PricingResult;

    /// <summary>A seat of the request is not in the hold, or is listed twice.</summary>
    public sealed record SeatNotInHold : PricingResult;

    /// <summary>A chosen ticket type does not exist or is not active.</summary>
    public sealed record TypeUnavailable : PricingResult;
}

/// <summary>The payment gateway failed to create a payment page; no order was left behind.</summary>
public sealed class PaymentUnavailableException(Exception inner)
    : Exception("The payment provider is not available.", inner);

/// <summary>Turns a live hold into an order with a payment page, and reads the caller's hold back.</summary>
public sealed class CheckoutService(
    AppDbContext db,
    IPaymentGateway gateway,
    TimeProvider clock,
    IOptions<ScreeningOptions> screeningOptions,
    CouponRules couponRules,
    ILogger<CheckoutService> logger)
{
    /// <param name="language">The purchase language as sent; normalized to "en" or "es" (<see cref="OrderLanguages"/>).</param>
    public async Task<CheckoutResult> StartAsync(Guid holdId, Guid userId, string? language, CancellationToken ct)
    {
        var orderLanguage = OrderLanguages.Normalize(language);

        // Which screening is this hold on? (Needed for the owner lock; everything is re-checked under it.)
        var screeningId = await db.SeatReservations.AsNoTracking()
            .Where(r => r.HoldId == holdId && r.UserId == userId)
            .Select(r => (Guid?)r.ScreeningId)
            .FirstOrDefaultAsync(ct);
        if (screeningId is null)
        {
            return new CheckoutResult.NotFound();
        }

        Order order;
        string description;
        Guid? languageChange = null;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // The same per-(user, screening) lock the hold changes take, so a double click cannot create two orders
            // and a release or replacement of the hold cannot slip in between the check and the insert.
            // No reservation row is changed here, so no seat locks are needed. No network call happens while locked.
            await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldOwner(userId, screeningId.Value), ct);
            var now = clock.GetUtcNow();

            var seats = await LoadHeldSeatsAsync(holdId, userId, now, ct);
            if (seats.Count == 0)
            {
                return new CheckoutResult.NotFound();
            }

            var screening = await LoadScreeningAsync(screeningId.Value, ct);
            if (ClosedReason(screening.Status, screening.StartsAt, now) is { } closed)
            {
                return new CheckoutResult.Closed(closed);
            }

            description = Describe(screening.MovieTitle, screening.StartsAt, seats.Count);

            var pending = await db.Orders
                .Where(o => o.HoldId == holdId && o.UserId == userId && o.Status == OrderStatus.Pending)
                .OrderByDescending(o => o.CreatedAt)
                .FirstOrDefaultAsync(ct);
            // The latest request decides the language while the order is Pending; it is final once Paid. It is changed
            // only after this transaction has committed: the guarded UPDATE row-locks the order, and no order row lock
            // may be taken while the owner lock is held (the Paid decision holds the order row and then waits for this
            // lock, see PaymentEventHandler). (The tracked copy is left as read; nothing below saves it.)
            if (pending is not null && pending.Language != orderLanguage)
            {
                languageChange = pending.Id;
            }

            if (pending?.PaymentUrl is { } url)
            {
                await transaction.CommitAsync(ct);
                await SetPendingLanguageAsync(languageChange, orderLanguage, ct);
                return new CheckoutResult.Started(pending.Id, url);
            }

            // Either no order yet, or one whose payment page was never stored (a request still in flight or a crash).
            // Reusing it is safe: the gateway call is idempotent per order.
            order = pending ?? new Order
            {
                Id = Guid.CreateVersion7(now),
                UserId = userId,
                ScreeningId = screeningId.Value,
                HoldId = holdId,
                Amount = seats.Count * screening.Price,
                Status = OrderStatus.Pending,
                Provider = gateway.Provider,
                Language = orderLanguage,
                CreatedAt = now,
                Seats = [.. seats.Select(s => new OrderSeat
                {
                    SeatId = s.SeatId,
                    Row = s.Row,
                    Number = s.Number,
                    TicketTypeId = DefaultTicketTypes.GeneralId,
                    ListPrice = screening.Price,
                    PaidPrice = screening.Price,
                })],
            };
            if (pending is null)
            {
                db.Orders.Add(order);
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }

        await SetPendingLanguageAsync(languageChange, orderLanguage, ct);

        PaymentPage page;
        try
        {
            page = await gateway.CreatePaymentPageAsync(order, description, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Creating the payment page of order {OrderId} failed; removing the order.", order.Id);
            await DiscardUnpaidOrderAsync(order.Id);
            throw new PaymentUnavailableException(e);
        }

        var stored = await db.Orders
            .Where(o => o.Id == order.Id && o.Status == OrderStatus.Pending)
            .ExecuteUpdateAsync(
                s => s.SetProperty(o => o.ProviderSessionId, page.SessionId).SetProperty(o => o.PaymentUrl, page.Url),
                CancellationToken.None);
        if (stored == 1)
        {
            return new CheckoutResult.Started(order.Id, page.Url);
        }

        // The order vanished or left Pending while the gateway worked (a concurrent request discarded it, or it was
        // closed). A page for it must not reach the customer: money paid there would have no order.
        var current = await db.Orders.AsNoTracking()
            .Where(o => o.Id == order.Id)
            .Select(o => new { o.Status, o.PaymentUrl })
            .FirstOrDefaultAsync(CancellationToken.None);
        if (current is { Status: OrderStatus.Pending, PaymentUrl: { } existing })
        {
            return new CheckoutResult.Started(order.Id, existing); // a concurrent request stored it first
        }

        logger.LogWarning("Order {OrderId} was closed while its payment page was created; expiring the page.", order.Id);
        try
        {
            await gateway.ExpireAsync(page.SessionId, CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Expiring the orphaned payment page {SessionId} failed.", page.SessionId);
        }

        throw new PaymentUnavailableException(new InvalidOperationException("The order was closed during checkout."));
    }

    /// <summary>
    /// Prices a live hold of the user for the chosen ticket types and coupon without creating anything: no order, no
    /// coupon use reserved. Same hold checks and outcomes as <see cref="StartAsync"/>; the owner lock is not needed
    /// because nothing is written.
    /// </summary>
    public async Task<PricingResult> PriceAsync(Guid holdId, Guid userId, PricingRequest request, CancellationToken ct)
    {
        var screeningId = await db.SeatReservations.AsNoTracking()
            .Where(r => r.HoldId == holdId && r.UserId == userId)
            .Select(r => (Guid?)r.ScreeningId)
            .FirstOrDefaultAsync(ct);
        if (screeningId is null)
        {
            return new PricingResult.NotFound();
        }

        var now = clock.GetUtcNow();
        var seats = await LoadHeldSeatsAsync(holdId, userId, now, ct);
        if (seats.Count == 0)
        {
            return new PricingResult.NotFound();
        }

        var screening = await LoadScreeningAsync(screeningId.Value, ct);
        if (ClosedReason(screening.Status, screening.StartsAt, now) is { } closed)
        {
            return new PricingResult.Closed(closed);
        }

        var chosen = new Dictionary<Guid, Guid>();
        foreach (var choice in request.Seats ?? [])
        {
            if (seats.All(s => s.SeatId != choice.SeatId) || !chosen.TryAdd(choice.SeatId, choice.TicketTypeId))
            {
                return new PricingResult.SeatNotInHold();
            }
        }

        var wanted = chosen.Values.Append(DefaultTicketTypes.GeneralId).Distinct().ToList();
        var types = await db.TicketTypes.AsNoTracking()
            .Where(t => wanted.Contains(t.Id) && t.Active)
            .ToDictionaryAsync(t => t.Id, ct);
        if (wanted.Any(id => !types.ContainsKey(id)))
        {
            return new PricingResult.TypeUnavailable();
        }

        Coupon? coupon = null;
        string? rejection = null;
        if (!string.IsNullOrWhiteSpace(request.CouponCode))
        {
            var check = await couponRules.CheckAsync(request.CouponCode, userId, holdId, ct);
            coupon = check.Coupon;
            rejection = check.Rejection;
        }

        var inputs = seats.Select(s =>
        {
            var type = types[chosen.GetValueOrDefault(s.SeatId, DefaultTicketTypes.GeneralId)];
            return new PricedSeatInput(s.SeatId, s.Row, s.Number, type.Id, type.DiscountPercent);
        }).ToList();
        var breakdown = PriceCalculator.Quote(
            screening.Price, inputs, coupon is null ? null : new CouponTerms(coupon.Kind, coupon.Value));
        return new PricingResult.Priced(breakdown, coupon, rejection, types);
    }

    private Task<List<HeldSeat>> LoadHeldSeatsAsync(Guid holdId, Guid userId, DateTimeOffset now, CancellationToken ct) =>
        db.SeatReservations.AsNoTracking()
            .Where(r => r.HoldId == holdId
                && r.UserId == userId
                && r.Status == ReservationStatus.Held
                && r.ExpiresAt > now)
            .OrderBy(r => r.Seat.Row).ThenBy(r => r.Seat.Number)
            .Select(r => new HeldSeat(r.SeatId, r.Seat.Row, r.Seat.Number))
            .ToListAsync(ct);

    private Task<ScreeningFacts> LoadScreeningAsync(Guid screeningId, CancellationToken ct) =>
        db.Screenings.AsNoTracking()
            .Where(s => s.Id == screeningId)
            .Select(s => new ScreeningFacts(s.Status, s.StartsAt, s.Price, s.Movie.Title))
            .SingleAsync(ct);

    /// <summary>Why the screening no longer sells seats, or null when it does.</summary>
    private static string? ClosedReason(ScreeningStatus status, DateTimeOffset startsAt, DateTimeOffset now) =>
        status != ScreeningStatus.Scheduled ? "This screening is cancelled."
        : startsAt <= now ? "This screening has already started."
        : null;

    private sealed record HeldSeat(Guid SeatId, string Row, int Number);

    private sealed record ScreeningFacts(ScreeningStatus Status, DateTimeOffset StartsAt, decimal Price, string MovieTitle);

    /// <summary>
    /// Sets the language of a Pending order, with no reservation lock held. The read that chose the order was not
    /// locked, so a Paid decision can commit in between: the update is guarded on Status = Pending. If the Paid
    /// transaction holds the row, the UPDATE waits for it and then re-checks the guard, changing nothing.
    /// </summary>
    private async Task SetPendingLanguageAsync(Guid? orderId, string language, CancellationToken ct)
    {
        if (orderId is not { } id)
        {
            return;
        }

        await db.Orders
            .Where(o => o.Id == id && o.Status == OrderStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Language, language), ct);
    }

    /// <summary>The caller's live hold on the screening, or null when they have none.</summary>
    public async Task<MyHoldDto?> GetMyHoldAsync(Guid screeningId, Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();

        var rows = await db.SeatReservations.AsNoTracking()
            .Where(r => r.ScreeningId == screeningId
                && r.UserId == userId
                && r.Status == ReservationStatus.Held
                && r.ExpiresAt > now)
            .OrderBy(r => r.Seat.Row).ThenBy(r => r.Seat.Number)
            .Select(r => new { r.HoldId, r.ExpiresAt, Seat = new SeatRefDto(r.SeatId, r.Seat.Row, r.Seat.Number) })
            .ToListAsync(ct);
        if (rows.Count == 0)
        {
            return null;
        }

        var holdId = rows[0].HoldId;
        var pending = await db.Orders.AsNoTracking()
            .Where(o => o.HoldId == holdId && o.Status == OrderStatus.Pending)
            .OrderByDescending(o => o.CreatedAt)
            .Select(o => new { o.Id, o.PaymentUrl })
            .FirstOrDefaultAsync(ct);

        return new MyHoldDto(
            holdId, [.. rows.Select(r => r.Seat)], rows.Min(r => r.ExpiresAt!.Value), pending?.Id, pending?.PaymentUrl);
    }

    private string Describe(string movieTitle, DateTimeOffset startsAt, int seatCount)
    {
        var local = TimeZoneInfo.ConvertTime(startsAt, TimeZoneInfo.FindSystemTimeZoneById(screeningOptions.Value.TimeZone));
        var when = local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return $"{movieTitle} — {when}, {seatCount} {(seatCount == 1 ? "seat" : "seats")}";
    }

    private async Task DiscardUnpaidOrderAsync(Guid orderId)
    {
        try
        {
            // Seats go with the order (cascade). Only an order that never got a payment page can be discarded.
            await db.Orders
                .Where(o => o.Id == orderId && o.Status == OrderStatus.Pending && o.PaymentUrl == null)
                .ExecuteDeleteAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Removing the unpaid order {OrderId} failed.", orderId);
        }
    }
}
