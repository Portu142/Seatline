namespace Seatline.Api.Sales;

/// <summary>The day ranges the overview and the export accept: inclusive cinema days, at most a leap year long.</summary>
public static class SalesRange
{
    public const int MaxDays = 366;

    /// <summary>The first and last day the figures accept; it keeps the date arithmetic far from the type limits.</summary>
    public static readonly DateOnly Earliest = new(2000, 1, 1);

    public static readonly DateOnly Latest = new(2199, 12, 31);

    /// <summary>The number of days from <paramref name="from"/> to <paramref name="to"/>, both included.</summary>
    public static int Length(DateOnly from, DateOnly to) => to.DayNumber - from.DayNumber + 1;

    /// <summary>True when the range is valid; otherwise <paramref name="error"/> says why.</summary>
    public static bool TryCreate(DateOnly from, DateOnly to, out string? error)
    {
        if (from > to)
        {
            error = "The start of the range must not be after its end.";
            return false;
        }

        if (from < Earliest || to > Latest)
        {
            error = $"The range must lie between {Earliest:yyyy-MM-dd} and {Latest:yyyy-MM-dd}.";
            return false;
        }

        if (Length(from, to) > MaxDays)
        {
            error = $"The range must not be longer than {MaxDays} days.";
            return false;
        }

        error = null;
        return true;
    }
}
