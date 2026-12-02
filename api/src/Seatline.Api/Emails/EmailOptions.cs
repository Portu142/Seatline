using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Seatline.Api.Emails;

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>Off by default: confirmation emails are stored as NotSent and nothing is sent.</summary>
    public bool Enabled { get; init; }

    /// <summary>The sender address. Only checked while <see cref="Enabled"/> (see <see cref="EmailOptionsValidator"/>).</summary>
    public string From { get; init; } = "tickets@seatline.dev";

    [Required]
    public string FromName { get; init; } = "Seatline";

    /// <summary>Seconds between two polls of the outbox sender.</summary>
    [Range(1, 3600)]
    public int PollSeconds { get; init; } = 5;
}

/// <summary>The sender address only matters while sending is switched on; then it must be a valid address.</summary>
public sealed class EmailOptionsValidator : IValidateOptions<EmailOptions>
{
    public ValidateOptionsResult Validate(string? name, EmailOptions options)
    {
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        return string.IsNullOrWhiteSpace(options.From) || !new EmailAddressAttribute().IsValid(options.From)
            ? ValidateOptionsResult.Fail("Email:From must be a valid email address while Email:Enabled is true.")
            : ValidateOptionsResult.Success;
    }
}
