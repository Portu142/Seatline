using System.ComponentModel.DataAnnotations;

namespace Seatline.Api.Tickets;

public sealed class TicketOptions
{
    public const string SectionName = "Tickets";

    /// <summary>HMAC-SHA256 key that signs ticket codes. At least 32 characters; set it through the environment.</summary>
    [Required(ErrorMessage = "Tickets:SigningKey is required.")]
    [MinLength(32, ErrorMessage = "Tickets:SigningKey must be at least 32 characters long.")]
    public string SigningKey { get; init; } = string.Empty;
}
