using System.Net;
using System.Net.Http.Json;
using Seatline.Api.Catalog;
using Seatline.Api.Payments;
using Seatline.Api.Reservations;

namespace Seatline.Api.Tests.Infrastructure;

/// <summary>Sells seats at the counter through the public API (hold, then counter sale).</summary>
public static class CounterOrders
{
    private static Guid S(string label) => HallLayout.SeatId(label[..1], int.Parse(label[1..]));

    /// <summary>Staff (<paramref name="admin"/>) hold the seats and sell them at the counter; returns the order id.</summary>
    public static async Task<Guid> SellAsync(
        HttpClient admin, Guid screeningId, string method, string? email, params string[] labels)
    {
        var ct = TestContext.Current.CancellationToken;
        var holdResponse = await admin.PostAsJsonAsync(
            $"/api/screenings/{screeningId}/holds", new CreateHoldRequest([.. labels.Select(S)]), ct);
        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        var hold = (await holdResponse.Content.ReadFromJsonAsync<HoldDto>(ct))!;
        var response = await admin.PostAsJsonAsync(
            "/api/admin/counter-sales", new CounterSaleRequest(hold.HoldId, [], null, method, email, null), ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CounterSaleDto>(ct))!.OrderId;
    }
}
