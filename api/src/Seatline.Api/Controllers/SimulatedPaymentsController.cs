using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Auth;
using Seatline.Api.Data;
using Seatline.Api.Payments;

namespace Seatline.Api.Controllers;

/// <summary>
/// The buttons of the simulated payment page. Only mapped while the simulated gateway is active
/// (see <see cref="SimulatedPaymentsConvention"/>); no real payment happens.
/// </summary>
[ApiController]
[Route("api/payments/simulated")]
[Authorize]
public sealed class SimulatedPaymentsController(PaymentEventHandler payments, AppDbContext db) : ControllerBase
{
    /// <summary>Pays the order: raises the same Paid event the Stripe webhook raises, then returns the order.</summary>
    [HttpPost("{orderId:guid}/pay")]
    [ProducesResponseType<OrderDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OrderDto>> Pay(Guid orderId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        if (!await IsOwnOrderAsync(orderId, userId, ct))
        {
            return NotFoundProblem();
        }

        await payments.HandlePaidAsync(orderId, $"sim_pay_{orderId:N}", ct);
        return await OrderQueries.GetDtoAsync(db, orderId, userId, ct) is { } order ? order : NotFoundProblem();
    }

    /// <summary>Leaves the payment page like Stripe's cancel link: the order stays Pending, so paying again reuses it.</summary>
    [HttpPost("{orderId:guid}/cancel")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Cancel(Guid orderId, CancellationToken ct) =>
        await IsOwnOrderAsync(orderId, User.GetUserId(), ct) ? NoContent() : NotFoundProblem();

    private Task<bool> IsOwnOrderAsync(Guid orderId, Guid userId, CancellationToken ct) =>
        db.Orders.AnyAsync(o => o.Id == orderId && o.UserId == userId, ct);

    private ObjectResult NotFoundProblem() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "Order not found.");
}

/// <summary>Removes <see cref="SimulatedPaymentsController"/> when a real gateway (Stripe) is configured.</summary>
public sealed class SimulatedPaymentsConvention : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        var simulated = application.Controllers
            .Where(c => c.ControllerType.AsType() == typeof(SimulatedPaymentsController))
            .ToList();
        foreach (var controller in simulated)
        {
            application.Controllers.Remove(controller);
        }
    }
}
