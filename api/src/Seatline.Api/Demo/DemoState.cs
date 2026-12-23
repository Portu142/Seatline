namespace Seatline.Api.Demo;

/// <summary>
/// The single row that marks a database as disposable. It is written only into a database with no users, films or
/// orders and no hall but an untouched Hall 1, so a database without it is never erased.
/// </summary>
public sealed class DemoState
{
    public const int SingleId = 1;

    public int Id { get; set; } = SingleId;

    public DateTimeOffset LastResetAt { get; set; }

    /// <summary>
    /// True from the moment the mark is written or the demo is erased until its accounts, films, screenings and sales
    /// have all been seeded, and from a later top-up at start that failed until it is completed.
    /// </summary>
    public bool SeedingPending { get; set; }

    /// <summary>
    /// True from the moment the mark is written or the demo is erased until the background history, its sales and the
    /// activity log have all been seeded.
    /// </summary>
    public bool HistoryPending { get; set; }
}
