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

    /// <summary>A seat of the request is not in the hold, or is listed twice.</summary>
    public sealed record SeatNotInHold : CheckoutResult;

    /// <summary>A chosen ticket type does not exist or is not active.</summary>
    public sealed record TypeUnavailable : CheckoutResult;

    /// <summary>The coupon cannot be used; <see cref="Reason"/> is one of <see cref="CouponRejections"/>. Nothing was created.</summary>
    public sealed record CouponRejected(string Reason) : CheckoutResult;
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
/// <remarks>
/// Lock order of a checkout (the transaction that creates or picks the order):
///   1. the hold-owner advisory lock of (user, screening), the one every hold change takes;
///   2. with a coupon, the coupon's advisory lock (<see cref="AdvisoryLocks.Coupon"/>), so its uses are counted and
///      set aside one checkout at a time.
/// No order row is locked inside it (plain reads and the insert of a new row only): the Paid decision holds an order
/// row and then waits for the owner lock (<see cref="PaymentEventHandler"/>), so a pending order that must be closed
/// is closed before the transaction (<see cref="OrderLifecycle.ExpirePendingOrderAsync"/>), and the language of a
/// reused order is changed after it. The coupon lock is only ever taken here, after the owner lock, so it adds no cycle.
/// </remarks>
public sealed class CheckoutService(
    AppDbContext db,
    IPaymentGateway gateway,
    TimeProvider clock,
    IOptions<ScreeningOptions> screeningOptions,
    CouponRules couponRules,
    OrderLifecycle orderLifecycle,
    ILogger<CheckoutService> logger)
{
    /// <summary>How many times checkout starts over when another checkout of the same hold changed its order meanwhile.</summary>
    private const int MaxAttempts = 3;

    /// <summary>
    /// Prices the hold for the request (the same pricing as <see cref="PriceAsync"/>), then reuses the hold's pending
    /// order if it has the same seats, types, coupon and amount, or replaces it with a new order, and returns where to
    /// pay. The language of a reused order is updated while it is Pending.
    /// </summary>
    public async Task<CheckoutResult> StartAsync(Guid holdId, Guid userId, CheckoutRequest request, CancellationToken ct)
    {
        var orderLanguage = OrderLanguages.Normalize(request.Language);
        var pricing = new PricingRequest(request.Seats, request.CouponCode);

        // Which screening is this hold on? (Needed for the owner lock; everything is re-checked under it.)
        var screeningId = await FindScreeningAsync(holdId, userId, ct);
        if (screeningId is null)
        {
            return new CheckoutResult.NotFound();
        }

        for (var attempt = 1; ; attempt++)
        {
            var opened = await OpenOrderAsync(holdId, userId, screeningId.Value, pricing, orderLanguage, ct);
            if (opened is not null)
            {
                return opened.Result ?? await CreatePaymentPageAsync(opened.Order!, opened.Description, ct);
            }

            if (attempt == MaxAttempts)
            {
                logger.LogWarning(
                    "Checkout of hold {HoldId} kept finding another open order of the hold; giving up.", holdId);
                throw new PaymentUnavailableException(
                    new InvalidOperationException("Another order of this hold is still open."));
            }
        }
    }

    /// <summary>
    /// One attempt: prices, closes a pending order that no longer matches, then picks or creates the order under the
    /// locks. Returns either a final result or the order to create a payment page for; null means start over (another
    /// checkout of the same hold left a different pending order in between).
    /// </summary>
    private async Task<OpenedOrder?> OpenOrderAsync(
        Guid holdId, Guid userId, Guid screeningId, PricingRequest pricing, string orderLanguage, CancellationToken ct)
    {
        // Priced first, without locks: a refused request (bad seat, type or coupon) changes nothing, and the price
        // decides whether the pending order can be reused.
        var unlocked = await PriceHoldAsync(holdId, userId, screeningId, pricing, ct);
        if (Refusal(unlocked) is { } refused)
        {
            return new OpenedOrder(refused, null, "");
        }

        var priced = (PricingResult.Priced)unlocked;

        // A pending order for another selection is closed in its own step, before the locked transaction: it takes the
        // order row lock, which may not be taken while the owner lock is held. Its coupon use is released with it.
        foreach (var stale in (await PendingOrdersAsync(holdId, userId, ct)).Where(o => !Matches(o, priced)))
        {
            await orderLifecycle.ExpirePendingOrderAsync(stale.Id, ct);
        }

        Order order;
        string description;
        Guid? languageChange = null;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // The same per-(user, screening) lock the hold changes take, so a double click cannot create two orders
            // and a release or replacement of the hold cannot slip in between the check and the insert.
            // No reservation row is changed here, so no seat locks are needed. No network call happens while locked.
            await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldOwner(userId, screeningId), ct);
            if (priced.Coupon is { } coupon)
            {
                // Uses are counted and set aside one checkout at a time: the count below sees every committed order.
                await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.Coupon(coupon.Id), ct);
            }

            // Priced again under the locks, by the same function: this is the price charged, and the coupon check here
            // is the one that counts (uses are stable while the coupon lock is held).
            var locked = await PriceHoldAsync(holdId, userId, screeningId, pricing, ct);
            if (Refusal(locked) is { } refusal)
            {
                return new OpenedOrder(refusal, null, "");
            }

            var current = (PricingResult.Priced)locked;
            if (current.Coupon?.Id != priced.Coupon?.Id)
            {
                return null; // the code now names another coupon, whose lock is not held: start over
            }

            var pending = await PendingOrdersAsync(holdId, userId, ct);
            if (pending.Any(o => !Matches(o, current)))
            {
                // Another checkout of this hold committed a different order in between. It cannot be closed here
                // (order row lock under the owner lock), so start over: the next attempt closes it first.
                return null;
            }

            var screening = await LoadScreeningAsync(screeningId, ct);
            description = Describe(screening.MovieTitle, screening.StartsAt, current.Breakdown.Seats.Count);

            var reusable = pending.FirstOrDefault();
            // The latest request decides the language while the order is Pending; it is final once Paid. It is changed
            // only after this transaction has committed: the guarded UPDATE row-locks the order, and no order row lock
            // may be taken while the owner lock is held (the Paid decision holds the order row and then waits for this
            // lock, see PaymentEventHandler).
            if (reusable is not null && reusable.Language != orderLanguage)
            {
                languageChange = reusable.Id;
            }

            if (reusable?.PaymentUrl is { } url)
            {
                await transaction.CommitAsync(ct);
                await SetPendingLanguageAsync(languageChange, orderLanguage, ct);
                return new OpenedOrder(new CheckoutResult.Started(reusable.Id, url), null, description);
            }

            // Either no order yet, or one whose payment page was never stored (a request still in flight or a crash).
            // Reusing it is safe: the gateway call is idempotent per order.
            order = reusable ?? NewOrder(holdId, userId, screeningId, current, orderLanguage);
            if (reusable is null)
            {
                db.Orders.Add(order);
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }

        await SetPendingLanguageAsync(languageChange, orderLanguage, ct);
        return new OpenedOrder(null, order, description);
    }

    private Order NewOrder(Guid holdId, Guid userId, Guid screeningId, PricingResult.Priced priced, string language)
    {
        var now = clock.GetUtcNow();
        return new Order
        {
            Id = Guid.CreateVersion7(now),
            UserId = userId,
            ScreeningId = screeningId,
            HoldId = holdId,
            Amount = priced.Breakdown.Total,
            CouponId = priced.Coupon?.Id,
            Discount = priced.Breakdown.Discount,
            Status = OrderStatus.Pending,
            Provider = gateway.Provider,
            Language = language,
            CreatedAt = now,
            Seats = [.. priced.Breakdown.Seats.Select(s => new OrderSeat
            {
                SeatId = s.SeatId,
                Row = s.Row,
                Number = s.Number,
                TicketTypeId = s.TicketTypeId,
                ListPrice = s.ListPrice,
                PaidPrice = s.PaidPrice,
            })],
        };
    }

    /// <summary>Creates the payment page of an order committed as Pending and stores it, guarded on Pending.</summary>
    private async Task<CheckoutResult> CreatePaymentPageAsync(Order order, string description, CancellationToken ct)
    {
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

        // The order vanished or left Pending while the gateway worked (a concurrent request discarded or replaced it,
        // or it was closed). A page for it must not reach the customer: money paid there would have no order.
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
        var screeningId = await FindScreeningAsync(holdId, userId, ct);
        return screeningId is null
            ? new PricingResult.NotFound()
            : await PriceHoldAsync(holdId, userId, screeningId.Value, request, ct);
    }

    /// <summary>
    /// The one pricing step of the quote and the checkout: hold, screening, seat and type checks, the coupon check, then
    /// <see cref="PriceCalculator.Quote"/>. Only reads, so it may run inside the checkout's locked transaction.
    /// </summary>
    private async Task<PricingResult> PriceHoldAsync(
        Guid holdId, Guid userId, Guid screeningId, PricingRequest request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var seats = await LoadHeldSeatsAsync(holdId, userId, now, ct);
        if (seats.Count == 0)
        {
            return new PricingResult.NotFound();
        }

        var screening = await LoadScreeningAsync(screeningId, ct);
        if (ClosedReason(screening.Status, screening.StartsAt, now) is { } closed)
        {
            return new PricingResult.Closed(closed);
        }

        var chosen = new Dictionary<Guid, Guid>();
        foreach (var choice in request.Seats ?? [])
        {
            // A null element (JSON "seats": [null]) names no held seat either.
            if (choice is null
                || seats.All(s => s.SeatId != choice.SeatId)
                || !chosen.TryAdd(choice.SeatId, choice.TicketTypeId))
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

    /// <summary>The checkout outcome of a pricing that cannot become an order, or null when it can.</summary>
    private static CheckoutResult? Refusal(PricingResult result) => result switch
    {
        PricingResult.Priced { CouponRejection: { } reason } => new CheckoutResult.CouponRejected(reason),
        PricingResult.Priced => null,
        PricingResult.NotFound => new CheckoutResult.NotFound(),
        PricingResult.Closed closed => new CheckoutResult.Closed(closed.Detail),
        PricingResult.SeatNotInHold => new CheckoutResult.SeatNotInHold(),
        PricingResult.TypeUnavailable => new CheckoutResult.TypeUnavailable(),
        _ => throw new InvalidOperationException($"Unexpected pricing result {result.GetType().Name}."),
    };

    /// <summary>
    /// True when a pending order is what the pricing would create: the same seats with the same types, the same coupon
    /// and the same amount. Anything else (a type, the coupon, or a tariff changed since) means a new order.
    /// </summary>
    private static bool Matches(Order order, PricingResult.Priced priced) =>
        order.CouponId == priced.Coupon?.Id
        && order.Amount == priced.Breakdown.Total
        && order.Seats.Count == priced.Breakdown.Seats.Count
        && priced.Breakdown.Seats.All(p => order.Seats.Any(s => s.SeatId == p.SeatId && s.TicketTypeId == p.TicketTypeId));

    /// <summary>The hold's Pending orders with their seats, latest first. Plain reads: no row is locked.</summary>
    private Task<List<Order>> PendingOrdersAsync(Guid holdId, Guid userId, CancellationToken ct) =>
        db.Orders.AsNoTracking()
            .Include(o => o.Seats)
            .Where(o => o.HoldId == holdId && o.UserId == userId && o.Status == OrderStatus.Pending)
            .OrderByDescending(o => o.CreatedAt)
            .ToListAsync(ct);

    private Task<Guid?> FindScreeningAsync(Guid holdId, Guid userId, CancellationToken ct) =>
        db.SeatReservations.AsNoTracking()
            .Where(r => r.HoldId == holdId && r.UserId == userId)
            .Select(r => (Guid?)r.ScreeningId)
            .FirstOrDefaultAsync(ct);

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

    /// <summary>Exactly one of <see cref="Result"/> (final) and <see cref="Order"/> (needs a payment page) is set.</summary>
    private sealed record OpenedOrder(CheckoutResult? Result, Order? Order, string Description);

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
