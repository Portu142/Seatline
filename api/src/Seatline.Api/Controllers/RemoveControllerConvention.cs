using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Seatline.Api.Controllers;

/// <summary>
/// Leaves <typeparamref name="TController"/> unmapped. Used for the payment endpoints that only exist with one
/// gateway: the simulated buttons without Stripe, the Stripe webhook with Stripe.
/// </summary>
public sealed class RemoveControllerConvention<TController> : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        var matching = application.Controllers
            .Where(c => c.ControllerType.AsType() == typeof(TController))
            .ToList();
        foreach (var controller in matching)
        {
            application.Controllers.Remove(controller);
        }
    }
}
