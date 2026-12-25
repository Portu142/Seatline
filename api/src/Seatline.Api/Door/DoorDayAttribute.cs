using System.ComponentModel.DataAnnotations;

namespace Seatline.Api.Door;

/// <summary>
/// Refuses the first and last day of the calendar: their start or end in cinema time can fall outside the dates .NET can
/// hold.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class DoorDayAttribute() : ValidationAttribute("The date is out of range.")
{
    public override bool IsValid(object? value) =>
        value is not DateOnly day || (day > DateOnly.MinValue && day < DateOnly.MaxValue);
}
