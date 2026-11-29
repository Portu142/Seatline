using Microsoft.Extensions.Options;

namespace Seatline.Api.Payments;

public static class PaymentServiceCollectionExtensions
{
    /// <summary>True while no Stripe secret key is configured, i.e. the simulated gateway is in use.</summary>
    public static bool IsSimulated(IConfiguration configuration) =>
        string.IsNullOrEmpty(configuration[$"{StripeOptions.SectionName}:SecretKey"]);

    public static IServiceCollection AddPayments(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<StripeOptions>, StripeOptionsValidator>();
        services.AddOptions<StripeOptions>()
            .BindConfiguration(StripeOptions.SectionName)
            .ValidateOnStart();
        services.AddOptions<WebOptions>()
            .BindConfiguration(WebOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        if (IsSimulated(configuration))
        {
            services.AddSingleton<IPaymentGateway, SimulatedPaymentGateway>();
        }

        // Task 6 registers the Stripe gateway here.
        return services;
    }
}
