using System.ComponentModel.DataAnnotations;

namespace Seatline.Api.Catalog;

/// <summary>
/// A hall as the box office manages it. <c>Plan</c> is written as <see cref="HallPlan"/> reads it. <c>PlanLocked</c> is
/// true once the hall has had any screening, cancelled ones included: then it can be neither redrawn nor deleted.
/// </summary>
public sealed record HallDto(
    Guid Id,
    string Name,
    IReadOnlyList<string> Plan,
    int Capacity,
    bool Active,
    int UpcomingScreenings,
    bool PlanLocked);

/// <summary>A new hall, or the new details of one. The length of the name counts after <see cref="HallNames.Normalize"/>.</summary>
public sealed record SaveHallRequest([Required] string Name, [Required] IReadOnlyList<string> Plan);
