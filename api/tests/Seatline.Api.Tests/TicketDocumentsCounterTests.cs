using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Tests.Infrastructure;
using Seatline.Api.Tickets;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class TicketDocumentsCounterTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Guid> CounterOrderAsync(string? customerEmail)
    {
        var adminId = await factory.WithDbAsync(db => db.Users.Select(u => u.Id).FirstAsync(Ct));
        var movie = new Movie
        {
            Id = Guid.NewGuid(),
            Title = "Counter Doc " + Guid.NewGuid().ToString("N")[..8],
            Synopsis = "Synopsis",
            DurationMinutes = 100,
            AgeRating = "PG",
            CreatedAt = DateTimeOffset.UtcNow,
        };
        var startsAt = factory.NextSlot();
        var screening = new Screening
        {
            Id = Guid.NewGuid(),
            MovieId = movie.Id,
            AuditoriumId = HallLayout.AuditoriumId,
            StartsAt = startsAt,
            EndsAt = startsAt.AddHours(2),
            Price = 9.50m,
            Status = ScreeningStatus.Scheduled,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        var order = new Order
        {
            Id = Guid.CreateVersion7(),
            UserId = null,
            SoldById = adminId,
            PaymentMethod = PaymentMethods.Cash,
            CustomerEmail = customerEmail,
            ScreeningId = screening.Id,
            HoldId = Guid.NewGuid(),
            Amount = 9.50m,
            Status = OrderStatus.Refunded,
            Provider = PaymentProviders.Counter,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        await factory.WithDbAsync(async db =>
        {
            db.Movies.Add(movie);
            db.Screenings.Add(screening);
            await db.SaveChangesAsync(Ct);
            db.Orders.Add(order);
            await db.SaveChangesAsync(Ct);
        });
        return order.Id;
    }

    [Fact]
    public async Task A_counter_order_document_uses_the_address_given_at_the_counter()
    {
        var orderId = await CounterOrderAsync("walkin@example.com");

        await using var scope = factory.Services.CreateAsyncScope();
        var doc = await scope.ServiceProvider.GetRequiredService<TicketDocuments>().LoadAsync(orderId, Ct);

        Assert.NotNull(doc);
        Assert.Equal("walkin@example.com", doc.CustomerEmail);
    }

    [Fact]
    public async Task A_counter_order_without_an_address_has_no_customer_email()
    {
        var orderId = await CounterOrderAsync(null);

        await using var scope = factory.Services.CreateAsyncScope();
        var doc = await scope.ServiceProvider.GetRequiredService<TicketDocuments>().LoadAsync(orderId, Ct);

        Assert.NotNull(doc);
        Assert.Null(doc.CustomerEmail);
        Assert.True(TicketPdf.Render(doc).Length > 0);
    }
}
