using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Seatline.Api.Payments;
using Seatline.Api.Tests.Infrastructure;

namespace Seatline.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class CancellationOptionsTests(SeatlineApiFactory factory)
{
    [Fact]
    public void A_negative_window_stops_the_API_from_starting()
    {
        using var broken = factory.WithWebHostBuilder(b => b.UseSetting("Cancellations:Window", "-00:30:00"));

        var ex = Assert.ThrowsAny<Exception>(() => broken.CreateClient());
        Assert.Contains("Cancellations:Window", ex.ToString());
    }

    [Theory]
    [InlineData("00:00:00", 0)]
    [InlineData("03:00:00", 180)]
    public void A_zero_or_positive_window_is_accepted(string window, int minutes)
    {
        using var host = factory.WithWebHostBuilder(b => b.UseSetting("Cancellations:Window", window));
        using var client = host.CreateClient();

        Assert.Equal(
            TimeSpan.FromMinutes(minutes), host.Services.GetRequiredService<IOptions<CancellationOptions>>().Value.Window);
    }
}
