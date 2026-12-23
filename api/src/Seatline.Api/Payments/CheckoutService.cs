using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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

    /// <summary>
    /// The screening no longer sells seats: <see cref="Detail"/> says why in words, <see cref="Code"/> is
    /// <see cref="CancelRefusals.ScreeningCancelled"/> or <see cref="CancelRefusals.ScreeningStarted"/>.
    /// </summary>
    public sealed record Closed(string Detail, string Code) : PricingResult;

    /// <summary>A seat of the request is not in the hold, or is listed twice.</summary>
    public sealed record SeatNotInHold : PricingResult;

    /// <summary>A chosen ticket type does not exist or is not active.</summary>
    public sealed record TypeUnavailable : PricingResult;
}

/// <summary>The quote body of a pricing, shared by the hold quote and the counter quote.</summary>
public static class QuoteMapping
{
    /// <summary>
    /// The quote of <paramref name="priced"/>: <paramref name="requestedCode"/> is the code asked for (normalized in the
    /// answer; blank means none), and ticket type names are in Spanish when <paramref name="spanish"/>.
    /// </summary>
    public static QuoteDto ToQuoteDto(PricingResult.Priced priced, string? requestedCode, bool spanish) => new(
        [.. priced.Breakdown.Seats.Select(s => new QuoteLineDto(
            s.SeatId, s.Row, s.Number, s.TicketTypeId,
            priced.Types[s.TicketTypeId].NameIn(spanish), s.ListPrice, s.PaidPrice))],
        priced.Breakdown.Subtotal,
        priced.Breakdown.Discount,
        priced.Breakdown.Total,
        string.IsNullOrWhiteSpace(requestedCode) ? null : CouponRules.Normalize(requestedCode),
        priced.CouponRejection);
}

/// <summary>How a counter order is paid and where its tickets go (see <see cref="CheckoutService.OpenCounterOrderAsync"/>).</summary>
public sealed record CounterOrderDetails(string PaymentMethod, string? CustomerEmail, string Language);

/// <summary>
/// Outcome of <see cref="CheckoutService.OpenCounterOrderAsync"/>: <see cref="OrderId"/> is the committed Pending counter
/// order, or null when <see cref="Pricing"/> refused the sale (anything but a <see cref="PricingResult.Priced"/> without a
/// coupon rejection). Nothing is created on a refusal.
/// </summary>
public sealed record CounterOpening(PricingResult Pricing, Guid? OrderId);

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
/// A counter sale opens its order under the same two locks (<see cref="OpenCounterOrderAsync"/>, the owner being the
/// staff member who holds the seats).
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
        var unlocked = await PriceHoldAsync(holdId, userId, userId, screeningId, pricing, ct);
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

        Guid? languageChange = null;
        var step = await UnderCheckoutLocksAsync(
            holdId, userId, userId, screeningId, pricing, priced.Coupon, async (locked, transaction) =>
        {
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
            var description = Describe(screening, current.Breakdown.Seats.Count);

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
                return new OpenedOrder(new CheckoutResult.Started(reusable.Id, url), null, description);
            }

            // Either no order yet, or one whose payment page was never stored (a request still in flight or a crash).
            // Reusing it is safe: the gateway call is idempotent per order.
            var order = reusable ?? NewOrder(holdId, userId, screeningId, current, orderLanguage, gateway.Provider);
            if (reusable is null)
            {
                db.Orders.Add(order);
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
            return new OpenedOrder(null, order, description);
        }, ct);

        if (step is null)
        {
            return null; // start over (see the body)
        }

        await SetPendingLanguageAsync(languageChange, orderLanguage, ct);
        return step;
    }

    /// <summary>
    /// Opens a Pending counter order for a hold of the staff member <paramref name="staffId"/>, priced as a checkout of
    /// that hold except that the coupon's "already used" rule is skipped (a counter sale has no customer; the global limit
    /// still applies). Same steps as checkout: priced without locks first, then under the owner and coupon locks priced
    /// again and the order inserted, with no network call and no order row lock. The order has no customer
    /// (<see cref="Order.UserId"/> null), the seller in <see cref="Order.SoldById"/> and provider
    /// <see cref="PaymentProviders.Counter"/>; its Paid decision is <see cref="PaymentEventHandler.DecideCounterPaidAsync"/>.
    /// </summary>
    public async Task<CounterOpening> OpenCounterOrderAsync(
        Guid holdId, Guid staffId, PricingRequest pricing, CounterOrderDetails details, CancellationToken ct)
    {
        var screeningId = await FindScreeningAsync(holdId, staffId, ct);
        if (screeningId is null)
        {
            return new CounterOpening(new PricingResult.NotFound(), null);
        }

        for (var attempt = 1; ; attempt++)
        {
            var unlocked = await PriceHoldAsync(holdId, staffId, couponCustomerId: null, screeningId.Value, pricing, ct);
            if (!Sellable(unlocked))
            {
                return new CounterOpening(unlocked, null);
            }

            var coupon = ((PricingResult.Priced)unlocked).Coupon;
            var opening = await UnderCheckoutLocksAsync(
                holdId, staffId, couponCustomerId: null, screeningId.Value, pricing, coupon, async (locked, transaction) =>
                {
                    if (!Sellable(locked))
                    {
                        return new CounterOpening(locked, null);
                    }

                    var current = (PricingResult.Priced)locked;
                    if (current.Coupon?.Id != coupon?.Id)
                    {
                        return null; // the code now names another coupon, whose lock is not held: start over
                    }

                    var order = NewOrder(
                        holdId, null, screeningId.Value, current, details.Language, PaymentProviders.Counter);
                    order.SoldById = staffId;
                    order.PaymentMethod = details.PaymentMethod;
                    order.CustomerEmail = details.CustomerEmail;
                    db.Orders.Add(order);
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);

                    // The Paid decision locks and reads the row afresh (it may share this DbContext).
                    db.ChangeTracker.Clear();
                    return new CounterOpening(current, order.Id);
                },
                ct);
            if (opening is not null)
            {
                return opening;
            }

            if (attempt == MaxAttempts)
            {
                throw new InvalidOperationException(
                    $"The coupon of the counter sale of hold {holdId} kept changing; giving up.");
            }
        }
    }

    private static bool Sellable(PricingResult result) => result is PricingResult.Priced { CouponRejection: null };

    /// <summary>
    /// Runs <paramref name="body"/> in a transaction holding the checkout locks: the per-(owner, screening) lock the hold
    /// changes take, so a double click cannot create two orders and a release or replacement of the hold cannot slip in
    /// between the check and the insert; then, with <paramref name="coupon"/>, the coupon lock, so uses are counted and
    /// set aside one order at a time. The hold is priced again under the locks by the same function as the unlocked
    /// pricing, and the body gets that pricing: it is the price charged, and its coupon check is the one that counts.
    /// The body commits the transaction; anything it leaves uncommitted is rolled back. No reservation row is changed
    /// here, so no seat locks are needed, and no network call may happen inside.
    /// </summary>
    private async Task<T> UnderCheckoutLocksAsync<T>(
        Guid holdId,
        Guid ownerId,
        Guid? couponCustomerId,
        Guid screeningId,
        PricingRequest pricing,
        Coupon? coupon,
        Func<PricingResult, IDbContextTransaction, Task<T>> body,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.HoldOwner(ownerId, screeningId), ct);
        if (coupon is not null)
        {
            await AdvisoryLocks.AcquireAsync(db, AdvisoryLocks.Coupon(coupon.Id), ct);
        }

        var locked = await PriceHoldAsync(holdId, ownerId, couponCustomerId, screeningId, pricing, ct);
        return await body(locked, transaction);
    }

    private Order NewOrder(
        Guid holdId, Guid? userId, Guid screeningId, PricingResult.Priced priced, string language, string provider)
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
            Provider = provider,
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
    public Task<PricingResult> PriceAsync(Guid holdId, Guid userId, PricingRequest request, CancellationToken ct) =>
        PriceAsync(holdId, userId, userId, request, ct);

    /// <summary>
    /// Prices a live hold of <paramref name="ownerId"/> like <see cref="PriceAsync(Guid, Guid, PricingRequest, CancellationToken)"/>;
    /// <paramref name="couponCustomerId"/> is whose earlier coupon uses count against them (null for a counter sale,
    /// which has no customer: the "already used" rule is skipped).
    /// </summary>
    public async Task<PricingResult> PriceAsync(
        Guid holdId, Guid ownerId, Guid? couponCustomerId, PricingRequest request, CancellationToken ct)
    {
        var screeningId = await FindScreeningAsync(holdId, ownerId, ct);
        return screeningId is null
            ? new PricingResult.NotFound()
            : await PriceHoldAsync(holdId, ownerId, couponCustomerId, screeningId.Value, request, ct);
    }

    /// <summary>
    /// The one pricing step of the quote and the checkout: hold, screening, seat and type checks, the coupon check, then
    /// <see cref="PriceCalculator.Quote"/>. Only reads, so it may run inside the checkout's locked transaction. The hold
    /// is <paramref name="ownerId"/>'s; the coupon's "already used" rule is checked for <paramref name="couponCustomerId"/>
    /// (skipped when null).
    /// </summary>
    private async Task<PricingResult> PriceHoldAsync(
        Guid holdId, Guid ownerId, Guid? couponCustomerId, Guid screeningId, PricingRequest request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var seats = await LoadHeldSeatsAsync(holdId, ownerId, now, ct);
        if (seats.Count == 0)
        {
            return new PricingResult.NotFound();
        }

        var screening = await LoadScreeningAsync(screeningId, ct);
        if (ClosedResult(screening.Status, screening.StartsAt, now) is { } closed)
        {
            return closed;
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
            var check = await couponRules.CheckAsync(request.CouponCode, couponCustomerId, holdId, ct);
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
            .Select(s => new ScreeningFacts(
                s.Status, s.StartsAt, s.Price, s.Movie.Title,
                db.Auditoriums.Where(a => a.Id == s.AuditoriumId).Select(a => a.Name).First()))
            .SingleAsync(ct);

    /// <summary>Why the screening no longer sells seats, or null when it does.</summary>
    private static PricingResult.Closed? ClosedResult(ScreeningStatus status, DateTimeOffset startsAt, DateTimeOffset now) =>
        status != ScreeningStatus.Scheduled
            ? new PricingResult.Closed("This screening is cancelled.", CancelRefusals.ScreeningCancelled)
        : startsAt <= now
            ? new PricingResult.Closed("This screening has already started.", CancelRefusals.ScreeningStarted)
        : null;

    private sealed record HeldSeat(Guid SeatId, string Row, int Number);

    private sealed record ScreeningFacts(
        ScreeningStatus Status, DateTimeOffset StartsAt, decimal Price, string MovieTitle, string HallName);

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

    /// <summary>
    /// What the payment page says is bought, in English whatever the order's language: a retry under the order's
    /// idempotency key has to send the same text, and that language can change until the order is paid.
    /// </summary>
    private string Describe(ScreeningFacts screening, int seatCount)
    {
        var local = TimeZoneInfo.ConvertTime(
            screening.StartsAt, TimeZoneInfo.FindSystemTimeZoneById(screeningOptions.Value.TimeZone));
        var when = local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var hall = HallNames.Show(screening.HallName, spanish: false);
        return $"{screening.MovieTitle} — {when}, {hall}, {seatCount} {(seatCount == 1 ? "seat" : "seats")}";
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
