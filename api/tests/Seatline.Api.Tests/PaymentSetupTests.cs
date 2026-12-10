using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class PaymentSetupTests(SeatlineApiFactory factory)
{
    [Fact]
    public async Task Orders_tables_exist_with_unique_provider_session()
    {
        var ct = TestContext.Current.CancellationToken;
        var user = await factory.WithDbAsync(db => db.Users.FirstAsync(ct));
        var movie = new Movie
        {
            Id = Guid.NewGuid(),
            Title = "Orders Test " + Guid.NewGuid().ToString("N")[..8],
            Synopsis = "Synopsis",
            DurationMinutes = 100,
            AgeRating = "PG",
            CreatedAt = DateTimeOffset.UtcNow,
        };
        var start = factory.NextSlot();
        var screening = new Screening
        {
            Id = Guid.NewGuid(),
            MovieId = movie.Id,
            AuditoriumId = HallLayout.AuditoriumId,
            StartsAt = start,
            EndsAt = start.AddHours(2),
            Price = 9.50m,
            Status = ScreeningStatus.Scheduled,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        await factory.WithDbAsync(async db =>
        {
            db.Movies.Add(movie);
            db.Screenings.Add(screening);
            await db.SaveChangesAsync(ct);
        });

        var sessionId = "sim_" + Guid.NewGuid().ToString("N");
        Order NewOrder(string? session) => new()
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            ScreeningId = screening.Id,
            HoldId = Guid.NewGuid(),
            Amount = 19.00m,
            Status = OrderStatus.Pending,
            Provider = PaymentProviders.Simulated,
            ProviderSessionId = session,
            CreatedAt = DateTimeOffset.UtcNow,
            Seats = [new OrderSeat
            {
                SeatId = HallLayout.SeatId("A", 1),
                Row = "A",
                Number = 1,
                TicketTypeId = DefaultTicketTypes.GeneralId,
                ListPrice = 19.00m,
                PaidPrice = 19.00m,
            }],
        };

        var first = NewOrder(sessionId);
        await factory.WithDbAsync(async db =>
        {
            db.Orders.Add(first);
            db.Orders.Add(NewOrder(null));
            db.Orders.Add(NewOrder(null)); // the unique index ignores null sessions
            await db.SaveChangesAsync(ct);
        });

        Assert.Equal(1, await factory.WithDbAsync(db => db.OrderSeats.CountAsync(s => s.OrderId == first.Id, ct)));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.Orders.Add(NewOrder(sessionId));
            await db.SaveChangesAsync(ct);
        }));
        Assert.True(PostgresErrors.IsUniqueViolation(ex));
    }

    [Fact]
    public void Without_stripe_keys_the_simulated_gateway_is_used()
    {
        using var scope = factory.Services.CreateScope();
        var gateway = scope.ServiceProvider.GetRequiredService<IPaymentGateway>();
        Assert.Equal("simulated", gateway.Provider);
    }

    [Fact]
    public void A_stripe_test_key_with_webhook_secret_switches_off_the_simulated_mode()
    {
        using var stripe = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Stripe:SecretKey", "sk_test_x");
            b.UseSetting("Stripe:WebhookSecret", "whsec_x");
        });
        using var client = stripe.CreateClient(); // the API starts

        Assert.Equal(PaymentMode.Stripe, stripe.Services.GetRequiredService<PaymentMode>());
        Assert.False(PaymentServiceCollectionExtensions.IsSimulated(stripe.Services.GetRequiredService<IConfiguration>()));
        Assert.Contains(factory.Logs.Entries, e => e.Message == "Payments: Stripe (test mode)");
        Assert.IsType<StripePaymentGateway>(stripe.Services.GetRequiredService<IPaymentGateway>());
        Assert.Equal("stripe", stripe.Services.GetRequiredService<IPaymentGateway>().Provider);
    }

    [Fact]
    public void A_live_stripe_key_stops_the_api_from_starting()
    {
        using var broken = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Stripe:SecretKey", "sk_live_x");
            b.UseSetting("Stripe:WebhookSecret", "whsec_x");
        });
        var ex = Assert.ThrowsAny<Exception>(() => broken.CreateClient());
        Assert.Contains("Stripe:", ex.ToString());
    }

    [Fact]
    public void A_stripe_key_without_webhook_secret_stops_the_api()
    {
        using var broken = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Stripe:SecretKey", "sk_test_x");
            b.UseSetting("Stripe:WebhookSecret", "");
        });
        var ex = Assert.ThrowsAny<Exception>(() => broken.CreateClient());
        Assert.Contains("Stripe:", ex.ToString());
    }
}
