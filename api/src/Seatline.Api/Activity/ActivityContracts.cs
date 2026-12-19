using System.Text.Json;

namespace Seatline.Api.Activity;

/// <summary>
/// One page of the activity log, newest first. <c>Next</c> is the opaque cursor for the following page (pass it as
/// <c>before</c>) or null on the last page. <c>Actors</c> lists the distinct actors of the whole range, ignoring the
/// actor and category filters, the system (null id) included when it acted.
/// </summary>
public sealed record ActivityPageDto(
    IReadOnlyList<ActivityEntryDto> Entries, string? Next, IReadOnlyList<ActivityActorDto> Actors);

/// <summary>One logged action; <c>Data</c> is the action-specific JSON object.</summary>
public sealed record ActivityEntryDto(
    Guid Id,
    DateTimeOffset At,
    Guid? ActorId,
    string ActorName,
    string Action,
    Guid? SubjectId,
    string SubjectLabel,
    JsonElement Data);

/// <summary>A staff user (or the system, with a null id) that appears in the log.</summary>
public sealed record ActivityActorDto(Guid? Id, string Name);
