using System.ComponentModel.DataAnnotations;

namespace Seatline.Api.Emails;

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>Off by default: confirmation emails are stored as NotSent and nothing is sent.</summary>
    public bool Enabled { get; init; }

    [Required]
    [EmailAddress]
    public string From { get; init; } = "tickets@seatline.dev";

    [Required]
    public string FromName { get; init; } = "Seatline";

    /// <summary>Seconds between two polls of the outbox sender.</summary>
    [Range(1, 3600)]
    public int PollSeconds { get; init; } = 5;
}
