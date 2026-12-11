using Microsoft.EntityFrameworkCore;
using Seatline.Api.Payments;

namespace Seatline.Api.Tests.Infrastructure;

public static class RefundRecords
{
    /// <summary>The refund records of an order, oldest first.</summary>
    public static Task<List<Refund>> RefundsOfAsync(this SeatlineApiFactory factory, Guid orderId) =>
        factory.WithDbAsync(db => db.Refunds.AsNoTracking()
            .Where(r => r.OrderId == orderId)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .ToListAsync(TestContext.Current.CancellationToken));
}
