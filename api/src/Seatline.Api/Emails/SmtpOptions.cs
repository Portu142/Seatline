using Microsoft.Extensions.Options;

namespace Seatline.Api.Emails;

/// <summary>
/// The SMTP server confirmation emails go through (section <c>Smtp</c>). docker-compose points it at Mailpit; a real
/// provider (e.g. Resend's SMTP) is only configuration.
/// </summary>
public sealed class SmtpOptions
{
    public const string SectionName = "Smtp";

    public string Host { get; init; } = "";

    public int Port { get; init; } = 25;

    /// <summary>Empty: no authentication (Mailpit).</summary>
    public string? Username { get; init; }

    public string? Password { get; init; }

    /// <summary>
    /// True: TLS required, implicit on port 465 and STARTTLS on any other port (587). False: STARTTLS when the server
    /// offers it, plain otherwise, except that STARTTLS is required whenever a username is set
    /// (<see cref="MailKitSmtpSender.SocketOptionsFor"/>).
    /// </summary>
    public bool UseSsl { get; init; }
}

/// <summary>The SMTP settings only matter while sending is switched on; then a host and a valid port are required.</summary>
public sealed class SmtpOptionsValidator(IOptions<EmailOptions> email) : IValidateOptions<SmtpOptions>
{
    public ValidateOptionsResult Validate(string? name, SmtpOptions options)
    {
        if (!email.Value.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Host))
        {
            failures.Add("Smtp:Host is required while Email:Enabled is true.");
        }

        if (options.Port is < 1 or > 65535)
        {
            failures.Add("Smtp:Port must be between 1 and 65535.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
