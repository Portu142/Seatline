using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class CheckoutTests(SeatlineApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    private async Task<ScreeningDto> NewScreeningAsync(decimal price = 8.50m)
    {
        using var admin = await factory.CreateClientAsAsync("admin@seatline.dev");
        var movie = await CatalogApi.CreateMovieAsync(admin);
        return await CatalogApi.CreateScreeningAsync(admin, movie.Id, factory.NextSlot(), price);
    }

    private (WebApplicationFactory<Program> Host, RecordingPaymentGateway Gateway) NewHost()
    {
        var gateway = new RecordingPaymentGateway();
        var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
        });
        return (host, gateway);
    }

    private static HttpClient ClientOf(WebApplicationFactory<Program> host, HttpClient signedIn)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return client;
    }

    private static async Task<HoldDto> HoldOkAsync(HttpClient client, Guid screeningId, params string[] labels)
    {
        var response = await client.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<HoldDto>(Ct))!;
    }

    private static Task<HttpResponseMessage> CheckoutAsync(HttpClient client, Guid holdId) =>
        client.PostAsync($"/api/holds/{holdId}/checkout", null, Ct);

    private static async Task<CheckoutDto> CheckoutOkAsync(HttpClient client, Guid holdId)
    {
        var response = await CheckoutAsync(client, holdId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!;
    }

    [Fact]
    public async Task Checkout_computes_the_amount_on_the_server()
    {
        var screening = await NewScreeningAsync(8.50m);
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "D3", "D4", "D5");

        var checkout = await CheckoutOkAsync(client, hold.HoldId);

        var order = await factory.WithDbAsync(db =>
            db.Orders.Include(o => o.Seats).SingleAsync(o => o.Id == checkout.OrderId, Ct));
        Assert.Equal(25.50m, order.Amount);
        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.Equal(users[0].UserId, order.UserId);
        Assert.Equal(hold.HoldId, order.HoldId);
        Assert.Equal(screening.Id, order.ScreeningId);
        Assert.Equal(PaymentProviders.Simulated, order.Provider);
        Assert.Equal($"sim_{order.Id:N}", order.ProviderSessionId);
        Assert.Equal($"http://localhost:4173/pay/simulated/{order.Id}", checkout.PaymentUrl);
        Assert.Equal(
            new[] { S("D3"), S("D4"), S("D5") }.Order(),
            order.Seats.Select(s => s.SeatId).Order());
        Assert.Equal(["D3", "D4", "D5"], order.Seats.Select(s => $"{s.Row}{s.Number}").Order());

        var created = Assert.Single(gateway.Created);
        Assert.Equal(25.50m, created.Amount);
        Assert.EndsWith(", Hall 1, 3 seats", created.Description);
        Assert.StartsWith($"{screening.MovieTitle} — ", created.Description);
    }

    [Fact]
    public async Task The_order_names_its_hall_as_stored()
    {
        var screening = await NewScreeningAsync();
        var (host, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("es");
        var hold = await HoldOkAsync(client, screening.Id, "D3");
        var checkout = await CheckoutOkAsync(client, hold.HoldId);

        var order = await client.GetFromJsonAsync<JsonElement>($"/api/orders/{checkout.OrderId}", Ct);

        Assert.Equal("Hall 1", order.GetProperty("screening").GetProperty("hallName").GetString());
    }

    [Fact]
    public async Task The_payment_text_is_in_English_whatever_the_language_of_the_order()
    {
        // The language of a pending order can change, and a retry under its idempotency key must send the same text.
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "D3");

        await CheckoutWithLanguageAsync(client, hold.HoldId, "es");

        Assert.EndsWith(", Hall 1, 1 seat", Assert.Single(gateway.Created).Description);
    }

    [Fact]
    public async Task Checkout_twice_returns_the_same_order()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "E1", "E2");

        var first = await CheckoutOkAsync(client, hold.HoldId);
        var second = await CheckoutOkAsync(client, hold.HoldId);

        Assert.Equal(first, second);
        Assert.Single(gateway.Created);
        var orders = await factory.WithDbAsync(db => db.Orders.CountAsync(o => o.HoldId == hold.HoldId, Ct));
        Assert.Equal(1, orders);
    }

    [Fact]
    public async Task Checkout_of_someone_elses_hold_is_404()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var owner = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(owner, screening.Id, "F1");

        var response = await CheckoutAsync(other, hold.HoldId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(gateway.Created);
        Assert.Equal(0, await factory.WithDbAsync(db => db.Orders.CountAsync(o => o.HoldId == hold.HoldId, Ct)));
    }

    [Fact]
    public async Task Checkout_of_an_expired_hold_is_404()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "F5");
        await factory.WithDbAsync(db => db.SeatReservations
            .Where(r => r.HoldId == hold.HoldId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));

        var response = await CheckoutAsync(client, hold.HoldId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(gateway.Created);
        Assert.Equal(HttpStatusCode.NotFound, (await CheckoutAsync(client, Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task Checkout_after_the_screening_was_cancelled_is_409()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "G1");
        // A real cancel also deletes the hold (then checkout is a plain 404); flipping only the status models the
        // instant between a cancel taking the screening row and removing the holds.
        await factory.WithDbAsync(db => db.Screenings
            .Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ScreeningStatus.Cancelled), Ct));

        var response = await CheckoutAsync(client, hold.HoldId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(gateway.Created);
        Assert.Equal(0, await factory.WithDbAsync(db => db.Orders.CountAsync(o => o.HoldId == hold.HoldId, Ct)));
    }

    [Fact]
    public async Task Checkout_after_the_screening_started_is_409()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        // A unique slot in the past: shared screenings may not overlap, so "now" could collide with another test.
        var started = factory.NextSlot().AddYears(-20);
        var hold = await HoldOkAsync(client, screening.Id, "G5");
        await factory.WithDbAsync(db => db.Screenings
            .Where(s => s.Id == screening.Id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.StartsAt, started).SetProperty(x => x.EndsAt, started.AddHours(2)), Ct));

        var response = await CheckoutAsync(client, hold.HoldId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(gateway.Created);
    }

    [Fact]
    public async Task Checkout_when_the_gateway_fails_is_502_and_leaves_no_order()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway, ThrowingGateway>();
        });
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "G8");

        var response = await CheckoutAsync(client, hold.HoldId);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal(0, await factory.WithDbAsync(db => db.Orders.CountAsync(o => o.HoldId == hold.HoldId, Ct)));
    }

    [Fact]
    public async Task Checkout_does_not_hand_out_a_payment_page_for_an_order_that_vanished()
    {
        var screening = await NewScreeningAsync();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        var gateway = new RecordingPaymentGateway();
        using var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(new DeletingGateway(
                gateway, orderId => factory.WithDbAsync(db => db.Orders.Where(o => o.Id == orderId).ExecuteDeleteAsync(Ct))));
        });
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "G2");

        var response = await CheckoutAsync(client, hold.HoldId);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var created = Assert.Single(gateway.Created);
        Assert.Equal([$"sim_{created.OrderId:N}"], gateway.Expired);
        Assert.Equal(0, await factory.WithDbAsync(db => db.Orders.CountAsync(o => o.HoldId == hold.HoldId, Ct)));
    }

    [Fact]
    public async Task Order_is_visible_only_to_its_owner()
    {
        var screening = await NewScreeningAsync(9.00m);
        var (host, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var owner = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(owner, screening.Id, "H1", "H2");
        var checkout = await CheckoutOkAsync(owner, hold.HoldId);

        var mine = await owner.GetAsync($"/api/orders/{checkout.OrderId}", Ct);
        var theirs = await other.GetAsync($"/api/orders/{checkout.OrderId}", Ct);
        using var anonymous = host.CreateClient();
        var anon = await anonymous.GetAsync($"/api/orders/{checkout.OrderId}", Ct);

        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        var dto = (await mine.Content.ReadFromJsonAsync<OrderDto>(Ct))!;
        Assert.Equal(checkout.OrderId, dto.Id);
        Assert.Equal("Pending", dto.Status);
        Assert.Equal(18.00m, dto.Amount);
        Assert.Equal("EUR", dto.Currency);
        Assert.Equal(screening.Id, dto.Screening.Id);
        Assert.Equal(screening.MovieTitle, dto.Screening.MovieTitle);
        Assert.Equal(screening.StartsAt, dto.Screening.StartsAt);
        Assert.Equal(screening.EndsAt, dto.Screening.EndsAt);
        Assert.Equal(["H1", "H2"], dto.Seats.Select(s => s.ToLabel()));
        Assert.Null(dto.RefundReason);
        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
    }

    [Fact]
    public async Task My_hold_returns_the_live_hold_and_pending_order()
    {
        var screening = await NewScreeningAsync();
        var (host, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 2);
        using var client = ClientOf(host, users[0].Client);
        using var other = ClientOf(host, users[1].Client);
        var hold = await HoldOkAsync(client, screening.Id, "B3", "B4");

        var before = await client.GetFromJsonAsync<MyHoldDto>($"/api/screenings/{screening.Id}/my-hold", Ct);
        Assert.NotNull(before);
        Assert.Equal(hold.HoldId, before.HoldId);
        Assert.Equal(["B3", "B4"], before.Seats.Select(s => s.ToLabel()));
        Assert.Equal(hold.ExpiresAt, before.ExpiresAt, TimeSpan.FromMilliseconds(1)); // PostgreSQL keeps microseconds
        Assert.Null(before.PendingOrderId);
        Assert.Null(before.PendingPaymentUrl);

        var checkout = await CheckoutOkAsync(client, hold.HoldId);
        var after = await client.GetFromJsonAsync<MyHoldDto>($"/api/screenings/{screening.Id}/my-hold", Ct);
        Assert.NotNull(after);
        Assert.Equal(checkout.OrderId, after.PendingOrderId);
        Assert.Equal(checkout.PaymentUrl, after.PendingPaymentUrl);

        var others = await other.GetAsync($"/api/screenings/{screening.Id}/my-hold", Ct);
        Assert.Equal(HttpStatusCode.NoContent, others.StatusCode);
    }

    [Fact]
    public async Task My_hold_is_204_after_the_hold_expired()
    {
        var screening = await NewScreeningAsync();
        var (host, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "B8");
        await factory.WithDbAsync(db => db.SeatReservations
            .Where(r => r.HoldId == hold.HoldId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));

        var response = await client.GetAsync($"/api/screenings/{screening.Id}/my-hold", Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Checkout_stores_the_purchase_language()
    {
        var screening = await NewScreeningAsync();
        var (host, _) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 4);
        var cases = new[] { ("es", "es"), ("fr", "en"), ("", "en"), (null, "en") };

        for (var i = 0; i < cases.Length; i++)
        {
            var (sent, stored) = cases[i];
            using var client = ClientOf(host, users[i].Client);
            var hold = await HoldOkAsync(client, screening.Id, $"A{i + 1}");

            var response = sent is null
                ? await CheckoutAsync(client, hold.HoldId) // no body at all
                : await client.PostAsJsonAsync($"/api/holds/{hold.HoldId}/checkout", new CheckoutRequest(sent), Ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var orderId = (await response.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!.OrderId;
            Assert.Equal(stored, await LanguageOfAsync(orderId));
        }
    }

    [Fact]
    public async Task Checkout_reusing_a_pending_order_updates_its_language()
    {
        var screening = await NewScreeningAsync();
        var (host, gateway) = NewHost();
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "B1");

        var first = await CheckoutWithLanguageAsync(client, hold.HoldId, "en");
        var second = await CheckoutWithLanguageAsync(client, hold.HoldId, "es");

        Assert.Equal(first, second);
        Assert.Single(gateway.Created);
        Assert.Equal("es", await LanguageOfAsync(first.OrderId));

        // Final once Paid: a later checkout of the same hold finds no Pending order to change.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            Assert.Equal(OrderStatus.Paid, await scope.ServiceProvider.GetRequiredService<PaymentEventHandler>()
                .HandlePaidAsync(first.OrderId, $"pi_{first.OrderId:N}", Ct));
        }

        await client.PostAsJsonAsync($"/api/holds/{hold.HoldId}/checkout", new CheckoutRequest("en"), Ct);
        Assert.Equal("es", await LanguageOfAsync(first.OrderId));
    }

    [Fact]
    public async Task Checkout_does_not_change_the_language_of_an_order_paid_meanwhile()
    {
        var screening = await NewScreeningAsync();
        var gateway = new RecordingPaymentGateway();
        var payInBetween = new PayBeforeLanguageUpdate(factory.ConnectionString);
        using var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
            services.ConfigureDbContext<Data.AppDbContext>(options => options.AddInterceptors(payInBetween));
        });
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "B3");
        var first = await CheckoutWithLanguageAsync(client, hold.HoldId, "en");

        // The second checkout reads the order while Pending; the Paid decision commits before its language update.
        payInBetween.OrderId = first.OrderId;
        await CheckoutWithLanguageAsync(client, hold.HoldId, "es");

        Assert.True(payInBetween.Fired);
        var order = await factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == first.OrderId, Ct));
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Equal("en", order.Language);
    }

    [Fact]
    public async Task Checkout_updates_the_language_after_releasing_the_owner_lock()
    {
        var screening = await NewScreeningAsync();
        var gateway = new RecordingPaymentGateway();
        var probe = new OwnerLockProbe(factory.ConnectionString);
        using var host = factory.WithPayments(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(gateway);
            services.ConfigureDbContext<Data.AppDbContext>(options => options.AddInterceptors(probe));
        });
        var users = await TestUsers.CreateCustomersAsync(factory, 1);
        using var client = ClientOf(host, users[0].Client);
        var hold = await HoldOkAsync(client, screening.Id, "B4");
        var first = await CheckoutWithLanguageAsync(client, hold.HoldId, "en");

        // When the language UPDATE (which row-locks the order) runs, the owner lock must already be free.
        probe.LockKey = AdvisoryLocks.HoldOwner(users[0].UserId, screening.Id);
        await CheckoutWithLanguageAsync(client, hold.HoldId, "es");

        Assert.True(probe.OwnerLockWasFree);
        Assert.Equal("es", await LanguageOfAsync(first.OrderId));
    }

    /// <summary>Just before checkout updates an order's language, tries <see cref="LockKey"/> on its own connection.</summary>
    private sealed class OwnerLockProbe(string connectionString)
        : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public long? LockKey { get; set; }

        public bool? OwnerLockWasFree { get; private set; }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>>
            NonQueryExecutingAsync(
                System.Data.Common.DbCommand command,
                Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
                Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            if (LockKey is { } key && OwnerLockWasFree is null
                && command.CommandText.StartsWith("UPDATE \"Orders\"", StringComparison.Ordinal)
                && command.CommandText.Contains("\"Language\"", StringComparison.Ordinal))
            {
                await using var connection = new Npgsql.NpgsqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await using var tryLock = new Npgsql.NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
                tryLock.Parameters.AddWithValue("key", key);
                OwnerLockWasFree = (bool)(await tryLock.ExecuteScalarAsync(cancellationToken))!;
                if (OwnerLockWasFree == true)
                {
                    await using var unlock = new Npgsql.NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);
                    unlock.Parameters.AddWithValue("key", key);
                    await unlock.ExecuteScalarAsync(cancellationToken);
                }
            }

            return result;
        }
    }

    /// <summary>Marks <see cref="OrderId"/> Paid on its own connection just before checkout updates its language.</summary>
    private sealed class PayBeforeLanguageUpdate(string connectionString)
        : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public Guid? OrderId { get; set; }

        public bool Fired { get; private set; }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>>
            NonQueryExecutingAsync(
                System.Data.Common.DbCommand command,
                Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
                Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            if (OrderId is { } orderId && !Fired
                && command.CommandText.StartsWith("UPDATE \"Orders\"", StringComparison.Ordinal)
                && command.CommandText.Contains("\"Language\"", StringComparison.Ordinal))
            {
                Fired = true;
                await using var connection = new Npgsql.NpgsqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await using var paid = new Npgsql.NpgsqlCommand(
                    """UPDATE "Orders" SET "Status" = 'Paid', "PaidAt" = now() WHERE "Id" = @id""", connection);
                paid.Parameters.AddWithValue("id", orderId);
                await paid.ExecuteNonQueryAsync(cancellationToken);
            }

            return result;
        }
    }

    private static async Task<CheckoutDto> CheckoutWithLanguageAsync(HttpClient client, Guid holdId, string language)
    {
        var response = await client.PostAsJsonAsync($"/api/holds/{holdId}/checkout", new CheckoutRequest(language), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CheckoutDto>(Ct))!;
    }

    private Task<string> LanguageOfAsync(Guid orderId) =>
        factory.WithDbAsync(db => db.Orders.Where(o => o.Id == orderId).Select(o => o.Language).SingleAsync(Ct));

    /// <summary>Creates the page through the inner gateway, then runs a hook that removes the order (a lost race).</summary>
    private sealed class DeletingGateway(RecordingPaymentGateway inner, Func<Guid, Task> afterCreate) : IPaymentGateway
    {
        public string Provider => inner.Provider;

        public async Task<PaymentPage> CreatePaymentPageAsync(Order order, string description, CancellationToken ct)
        {
            var page = await inner.CreatePaymentPageAsync(order, description, ct);
            await afterCreate(order.Id);
            return page;
        }

        public Task<ExpireOutcome> ExpireAsync(string sessionId, CancellationToken ct) =>
            inner.ExpireAsync(sessionId, ct);

        public Task RefundAsync(string paymentId, decimal amount, string idempotencyKey, CancellationToken ct) =>
            inner.RefundAsync(paymentId, amount, idempotencyKey, ct);
    }

    private sealed class ThrowingGateway : IPaymentGateway
    {
        public string Provider => PaymentProviders.Simulated;

        public Task<PaymentPage> CreatePaymentPageAsync(Order order, string description, CancellationToken ct) =>
            throw new HttpRequestException("Gateway is down.");

        public Task<ExpireOutcome> ExpireAsync(string sessionId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task RefundAsync(string paymentId, decimal amount, string idempotencyKey, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
