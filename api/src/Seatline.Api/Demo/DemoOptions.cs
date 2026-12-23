using Microsoft.Extensions.Options;
using Seatline.Api.Data;
using Seatline.Api.Emails;
using Seatline.Api.Payments;

namespace Seatline.Api.Demo;

public sealed class DemoOptions
{
    public const string SectionName = "Demo";

    /// <summary>Run as a public demo that erases itself. Off by default; see <see cref="DemoState"/>.</summary>
    public bool Public { get; init; }

    /// <summary>Hours between two resets.</summary>
    public int ResetHours { get; init; } = 24;

    /// <summary>Secret for a reset on demand; empty means there is none.</summary>
    public string? ResetKey { get; init; }
}

/// <summary>A public demo refuses the settings that would leave it unusable, or reach real people or payments.</summary>
public sealed class DemoOptionsValidator(IConfiguration config) : IValidateOptions<DemoOptions>
{
    public ValidateOptionsResult Validate(string? name, DemoOptions options)
    {
        if (!options.Public)
        {
            return ValidateOptionsResult.Success;
        }

        var seed = config.GetSection(SeedOptions.SectionName).Get<SeedOptions>() ?? new SeedOptions();
        var failures = new List<string>();
        if (!seed.DemoUsers)
        {
            failures.Add("Seed:DemoUsers must be true while Demo:Public is true.");
        }

        if (!seed.DemoCatalog)
        {
            failures.Add("Seed:DemoCatalog must be true while Demo:Public is true.");
        }

        if (config.GetValue<bool>($"{EmailOptions.SectionName}:Enabled"))
        {
            failures.Add("Email:Enabled must be false while Demo:Public is true: visitors type the addresses.");
        }

        if (!PaymentServiceCollectionExtensions.IsSimulated(config))
        {
            failures.Add("Stripe:SecretKey must be empty while Demo:Public is true: a reset would erase orders "
                + "whose payment is still open.");
        }

        if (options.ResetHours is < 1 or > 168)
        {
            failures.Add("Demo:ResetHours must be between 1 and 168 while Demo:Public is true.");
        }

        if (options.ResetKey is { Length: > 0 and < 32 })
        {
            failures.Add("Demo:ResetKey must be empty or at least 32 characters while Demo:Public is true.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
