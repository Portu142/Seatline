using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Auth;
using Seatline.Api.Data;

namespace Seatline.Api.Activity;

/// <summary>Who acted: a staff user, or the system (<see cref="System"/>).</summary>
public sealed record ActivityActor(Guid? Id, string Name)
{
    public static ActivityActor System { get; } = new(null, "");
}

/// <summary>One changed field of an <c>*.updated</c> entry; redacted fields carry null values.</summary>
public sealed record ActivityChange(string Field, object? Before, object? After);

/// <summary>Adds activity entries to the caller's <see cref="AppDbContext"/>; the caller's own save commits them.</summary>
public static class ActivityLog
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<ActivityActor> ActorAsync(AppDbContext db, ClaimsPrincipal user, CancellationToken ct)
    {
        var id = user.GetUserId();
        var name = await db.Users.AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => u.DisplayName)
            .FirstOrDefaultAsync(ct);
        return new ActivityActor(id, name ?? "");
    }

    public static void Add(
        AppDbContext db,
        ActivityActor actor,
        string action,
        Guid? subjectId,
        string subjectLabel,
        object? data,
        DateTimeOffset at) =>
        db.ActivityEntries.Add(new ActivityEntry
        {
            Id = Guid.NewGuid(),
            At = at,
            ActorId = actor.Id,
            ActorName = actor.Name,
            Action = action,
            SubjectId = subjectId,
            SubjectLabel = subjectLabel,
            Data = JsonSerializer.Serialize(data ?? new { }, Json),
        });

    /// <summary>The fields whose values differ; a redacted field keeps its name but never its values.</summary>
    public static IReadOnlyList<ActivityChange> Diff(params (string Field, object? Before, object? After, bool Redact)[] fields) =>
        [.. fields
            .Where(f => !Equals(f.Before, f.After))
            .Select(f => f.Redact
                ? new ActivityChange(f.Field, null, null)
                : new ActivityChange(f.Field, f.Before, f.After))];
}
