namespace Seatline.Api.Activity;

/// <summary>The codes stored in <see cref="ActivityEntry.Action"/>.</summary>
public static class ActivityActions
{
    public const string MovieCreated = "movie.created";
    public const string MovieUpdated = "movie.updated";
    public const string MovieDeleted = "movie.deleted";
    public const string ScreeningCreated = "screening.created";
    public const string ScreeningUpdated = "screening.updated";
    public const string ScreeningCancelled = "screening.cancelled";
    public const string HallCreated = "hall.created";
    public const string HallUpdated = "hall.updated";
    public const string HallActivated = "hall.activated";
    public const string HallDeactivated = "hall.deactivated";
    public const string HallDeleted = "hall.deleted";
    public const string TariffCreated = "tariff.created";
    public const string TariffUpdated = "tariff.updated";
    public const string TariffActivated = "tariff.activated";
    public const string TariffDeactivated = "tariff.deactivated";
    public const string CouponCreated = "coupon.created";
    public const string CouponUpdated = "coupon.updated";
    public const string CouponActivated = "coupon.activated";
    public const string CouponDeactivated = "coupon.deactivated";
    public const string OrderCancelled = "order.cancelled";
    public const string CounterSold = "counter.sold";
    public const string OrderAutoCancelled = "order.auto_cancelled";
    public const string EmailRetried = "email.retried";
    public const string UserCreated = "user.created";
    public const string UserRoleChanged = "user.role_changed";
    public const string UserDeactivated = "user.deactivated";
    public const string UserActivated = "user.activated";

    /// <summary>A ticket was let in twice: once offline, and once by another scan.</summary>
    public const string DoorRepeated = "door.repeated";

    /// <summary>Somebody was let in offline with a cancelled ticket, or to a cancelled screening.</summary>
    public const string DoorCancelled = "door.cancelled";

    /// <summary>The actor sent the offline scans of the person the subject names, as the phone reported them.</summary>
    public const string DoorSentFor = "door.sent_for";

    private static readonly string[] All =
    [
        MovieCreated, MovieUpdated, MovieDeleted,
        ScreeningCreated, ScreeningUpdated, ScreeningCancelled,
        HallCreated, HallUpdated, HallActivated, HallDeactivated, HallDeleted,
        TariffCreated, TariffUpdated, TariffActivated, TariffDeactivated,
        CouponCreated, CouponUpdated, CouponActivated, CouponDeactivated,
        OrderCancelled, CounterSold, OrderAutoCancelled,
        EmailRetried,
        UserCreated, UserRoleChanged, UserDeactivated, UserActivated,
        DoorRepeated, DoorCancelled, DoorSentFor,
    ];

    /// <summary>The codes a category filter stands for, or null for an unknown category.</summary>
    public static IReadOnlyList<string>? ForCategory(string category) => category switch
    {
        "films" => Starting("movie."),
        "screenings" => Starting("screening."),
        "halls" => Starting("hall."),
        "tariffs" => Starting("tariff."),
        "coupons" => Starting("coupon."),
        "orders" => Starting("order.", "counter."),
        "emails" => Starting("email."),
        "users" => Starting("user."),
        "door" => Starting("door."),
        _ => null,
    };

    private static string[] Starting(params string[] prefixes) =>
        [.. All.Where(code => prefixes.Any(code.StartsWith))];
}
