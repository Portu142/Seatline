namespace Seatline.Api.Pricing;

/// <summary>The two tariffs every database has (inserted by the migration, so with or without the demo catalog).</summary>
public static class DefaultTicketTypes
{
    public static readonly Guid GeneralId = new("00000000-0000-0000-0000-00000000a001");

    public static readonly Guid ReducedId = new("00000000-0000-0000-0000-00000000a002");

    private static readonly DateTimeOffset SeededAt = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);

    public static IReadOnlyList<TicketType> All() =>
    [
        new()
        {
            Id = GeneralId,
            Name = "General",
            NameEs = "General",
            DiscountPercent = 0,
            RequiresProof = false,
            IsDefault = true,
            Active = true,
            SortOrder = 0,
            CreatedAt = SeededAt,
        },
        new()
        {
            Id = ReducedId,
            Name = "Reduced",
            NameEs = "Reducida",
            DiscountPercent = 25,
            RequiresProof = true,
            IsDefault = false,
            Active = true,
            SortOrder = 1,
            CreatedAt = SeededAt,
        },
    ];
}
