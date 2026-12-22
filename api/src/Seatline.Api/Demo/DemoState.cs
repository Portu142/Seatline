namespace Seatline.Api.Demo;

/// <summary>
/// The single row that marks a database as disposable. It is written only into a database with no users, films or
/// orders, so a database without it is never erased.
/// </summary>
public sealed class DemoState
{
    public const int SingleId = 1;

    public int Id { get; set; } = SingleId;

    public DateTimeOffset LastResetAt { get; set; }

    /// <summary>True from the moment the demo data is due until seeding it has finished.</summary>
    public bool SeedingPending { get; set; }
}
