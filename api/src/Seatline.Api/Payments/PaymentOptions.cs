using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Seatline.Api.Payments;

public sealed class StripeOptions
{
    public const string SectionName = "Stripe";

    public string SecretKey { get; init; } = "";

    public string WebhookSecret { get; init; } = "";
}

public sealed class WebOptions
{
    public const string SectionName = "Web";

    [Required]
    public string BaseUrl { get; init; } = "http://localhost:4173";
}

/// <summary>Only Stripe test keys are accepted, and a key without its webhook secret is a misconfiguration.</summary>
public sealed class StripeOptionsValidator : IValidateOptions<StripeOptions>
{
    public ValidateOptionsResult Validate(string? name, StripeOptions options)
    {
        if (options.SecretKey.Length == 0)
        {
            return ValidateOptionsResult.Success;
        }

        if (!options.SecretKey.StartsWith("sk_test_", StringComparison.Ordinal))
        {
            return ValidateOptionsResult.Fail("Stripe:SecretKey must be empty or a test key starting with 'sk_test_'.");
        }

        return options.WebhookSecret.Length == 0
            ? ValidateOptionsResult.Fail("Stripe:WebhookSecret is required when Stripe:SecretKey is set.")
            : ValidateOptionsResult.Success;
    }
}
