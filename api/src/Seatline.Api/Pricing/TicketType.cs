namespace Seatline.Api.Pricing;

/// <summary>A tariff a customer picks per seat: a percentage off the screening price, optionally with proof at the door.</summary>
public sealed class TicketType
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    public string NameEs { get; set; } = "";

    /// <summary>0 to 90. The default type is fixed at 0.</summary>
    public int DiscountPercent { get; set; }

    /// <summary>The holder must show proof (student card, ID...) at the door.</summary>
    public bool RequiresProof { get; set; }

    /// <summary>The tariff everyone gets unless they choose another; exactly one, never deactivated.</summary>
    public bool IsDefault { get; set; }

    public bool Active { get; set; } = true;

    public int SortOrder { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public string NameIn(bool spanish) => spanish && !string.IsNullOrWhiteSpace(NameEs) ? NameEs : Name;
}
