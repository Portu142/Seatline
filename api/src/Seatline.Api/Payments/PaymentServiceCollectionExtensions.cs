using Microsoft.Extensions.Options;
using Stripe;

namespace Seatline.Api.Payments;

public enum PaymentMode
{
    Simulated,
    Stripe,
}

public static class PaymentServiceCollectionExtensions
{
    /// <summary>
    /// True while no Stripe secret key is configured. Pass the configuration of the BUILT host (app.Configuration or
    /// the resolved IConfiguration), never builder.Configuration, so test overrides are seen.
    /// </summary>
    public static bool IsSimulated(IConfiguration configuration) =>
        string.IsNullOrEmpty(configuration[$"{StripeOptions.SectionName}:SecretKey"]);

    public static IServiceCollection AddPayments(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<StripeOptions>, StripeOptionsValidator>();
        services.AddOptions<StripeOptions>()
            .BindConfiguration(StripeOptions.SectionName)
            .ValidateOnStart();
        services.AddOptions<WebOptions>()
            .BindConfiguration(WebOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Decided lazily from the final configuration, so WebApplicationFactory overrides take effect.
        services.AddSingleton(typeof(PaymentMode), sp => IsSimulated(sp.GetRequiredService<IConfiguration>())
            ? (object)PaymentMode.Simulated
            : PaymentMode.Stripe);
        services.AddSingleton<IPaymentGateway>(sp => sp.GetRequiredService<PaymentMode>() == PaymentMode.Simulated
            ? ActivatorUtilities.CreateInstance<SimulatedPaymentGateway>(sp)
            : ActivatorUtilities.CreateInstance<StripePaymentGateway>(
                sp, new StripeClient(sp.GetRequiredService<IOptions<StripeOptions>>().Value.SecretKey)));

        return services;
    }
}
