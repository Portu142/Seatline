using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Pricing;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

/// <summary>However many customers race for a coupon, it is never used more times than it allows.</summary>
[Collection(ApiCollection.Name)]
public sealed class CouponConcurrencyTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Twenty_customers_share_five_uses()
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        var screening = await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot());
        var gateway = new RecordingPaymentGateway();
        using var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
        });
        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Code = "RACE" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(),
            Kind = CouponKind.Percent,
            Value = 10,
            MaxUses = 5,
            Active = true,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        await factory.WithDbAsync(async db =>
        {
            db.Coupons.Add(coupon);
            await db.SaveChangesAsync(Ct);
        });

        var users = await TestUsers.CreateCustomersAsync(factory, 20);
        var seats = HallLayout.Seats().Take(20).ToList();
        var clients = new List<(HttpClient Client, Guid HoldId)>();
        for (var i = 0; i < users.Count; i++)
        {
            var client = host.CreateClient();
            client.DefaultRequestHeaders.Authorization = users[i].Client.DefaultRequestHeaders.Authorization;
            var held = await client.PostAsJsonAsync(
                $"/api/screenings/{screening.Id}/holds", new CreateHoldRequest([seats[i].Id]), Ct);
            Assert.Equal(HttpStatusCode.Created, held.StatusCode);
            clients.Add((client, (await held.Content.ReadFromJsonAsync<HoldDto>(Ct))!.HoldId));
        }

        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = clients.Select(async c =>
        {
            await barrier.Task;
            using var response = await c.Client.PostAsJsonAsync(
                $"/api/holds/{c.HoldId}/checkout", new CheckoutRequest("en", null, coupon.Code), Ct);
            var body = await response.Content.ReadAsStringAsync(Ct);
            string? reason = null;
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                using var problem = JsonDocument.Parse(body);
                reason = problem.RootElement.TryGetProperty("reason", out var r) ? r.GetString() : null;
            }

            return (response.StatusCode, Reason: reason);
        }).ToList();
        var clock = Stopwatch.StartNew();
        barrier.SetResult();
        var results = await Task.WhenAll(tasks);
        clock.Stop();

        Assert.Equal(5, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(15, results.Count(r => r.StatusCode == HttpStatusCode.Conflict && r.Reason == CouponRejections.Exhausted));
        var holdIds = clients.Select(c => c.HoldId).ToList();
        var withCoupon = await factory.WithDbAsync(db =>
            db.Orders.CountAsync(o => holdIds.Contains(o.HoldId) && o.CouponId == coupon.Id, Ct));
        Assert.Equal(5, withCoupon);
        Assert.Equal(5, await factory.WithDbAsync(db => db.Orders.CountAsync(o => holdIds.Contains(o.HoldId), Ct)));
        var uses = await factory.WithDbAsync(db => new CouponRules(
            db, TimeProvider.System, Options.Create(new ScreeningOptions())).ActiveUses(coupon.Id).CountAsync(Ct));
        Assert.Equal(5, uses);
        foreach (var (client, _) in clients)
        {
            client.Dispose();
        }

        TestContext.Current.SendDiagnosticMessage($"20 coupon racers finished in {clock.ElapsedMilliseconds} ms");
    }
}
