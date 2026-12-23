using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Demo;

namespace Seatline.Api.Activity;

/// <summary>The activity log read side: filtered, newest first, paged by keyset on (At, Id).</summary>
public sealed class ActivityQueries(AppDbContext db, IOptions<ScreeningOptions> options, DemoPrivacy privacy)
{
    public const int PageSize = 50;

    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    /// <summary>The position after which the next page starts: the last entry of the previous one.</summary>
    public readonly record struct Cursor(DateTimeOffset At, Guid Id);

    /// <summary>The opaque cursor string for the page that follows <paramref name="last"/>.</summary>
    public static string Encode(ActivityEntry last) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(
            $"{last.At.UtcTicks.ToString(CultureInfo.InvariantCulture)}|{last.Id:N}"));

    /// <summary>True when <paramref name="text"/> is a cursor made by <see cref="Encode"/>.</summary>
    public static bool TryDecode(string text, out Cursor cursor)
    {
        cursor = default;
        try
        {
            var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(text)).Split('|');
            if (parts.Length != 2
                || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks > DateTimeOffset.MaxValue.UtcTicks
                || !Guid.TryParseExact(parts[1], "N", out var id))
            {
                return false;
            }

            cursor = new Cursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
            return true;
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// One page of the entries of the inclusive cinema days <paramref name="from"/> to <paramref name="to"/>, filtered
    /// by actor (<paramref name="actorId"/>, or the system when <paramref name="system"/>) and by the action
    /// <paramref name="codes"/> of a category, starting after <paramref name="before"/>.
    /// </summary>
    public async Task<ActivityPageDto> PageAsync(
        DateOnly from,
        DateOnly to,
        Guid? actorId,
        bool system,
        IReadOnlyList<string>? codes,
        Cursor? before,
        CancellationToken ct)
    {
        var inRange = InRange(from, to);
        var query = inRange;
        if (system)
        {
            query = query.Where(e => e.ActorId == null);
        }
        else if (actorId is { } id)
        {
            query = query.Where(e => e.ActorId == id);
        }

        if (codes is not null)
        {
            query = query.Where(e => codes.Contains(e.Action));
        }

        if (before is { } cursor)
        {
            query = query.Where(e => e.At < cursor.At || (e.At == cursor.At && e.Id.CompareTo(cursor.Id) < 0));
        }

        var rows = await query.OrderByDescending(e => e.At).ThenByDescending(e => e.Id)
            .Take(PageSize + 1).ToListAsync(ct);
        var more = rows.Count > PageSize;
        var page = more ? rows[..PageSize] : rows;

        return new ActivityPageDto(
            [.. page.Select(ToDto)], more ? Encode(page[^1]) : null, await ActorsAsync(inRange, ct));
    }

    private IQueryable<ActivityEntry> InRange(DateOnly from, DateOnly to)
    {
        var start = CinemaDays.StartOfDay(from, _zone);
        var end = CinemaDays.StartOfDay(to.AddDays(1), _zone);
        return db.ActivityEntries.AsNoTracking().Where(e => e.At >= start && e.At < end);
    }

    /// <summary>The distinct actors of the range, by the name they had last in it; the system is named "".</summary>
    private static async Task<IReadOnlyList<ActivityActorDto>> ActorsAsync(IQueryable<ActivityEntry> inRange, CancellationToken ct)
    {
        var rows = await inRange
            .GroupBy(e => new { e.ActorId, e.ActorName })
            .Select(g => new { g.Key.ActorId, g.Key.ActorName, Last = g.Max(e => e.At) })
            .ToListAsync(ct);
        return [.. rows
            .GroupBy(r => r.ActorId)
            .Select(g => g.OrderByDescending(r => r.Last).First())
            .Select(r => new ActivityActorDto(r.ActorId, r.ActorName))
            .OrderBy(a => a.Id is null ? 1 : 0)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private ActivityEntryDto ToDto(ActivityEntry e)
    {
        using var data = JsonDocument.Parse(Data(e));
        return new ActivityEntryDto(
            e.Id, e.At, e.ActorId, e.ActorName, e.Action, e.SubjectId, e.SubjectLabel, data.RootElement.Clone());
    }

    /// <summary>The stored data; a retried email is the one entry that holds an address.</summary>
    private string Data(ActivityEntry e)
    {
        if (e.Action != ActivityActions.EmailRetried || JsonNode.Parse(e.Data) is not { } data
            || data["to"]?.GetValue<string>() is not { } to)
        {
            return e.Data;
        }

        data["to"] = privacy.Show(to);
        return data.ToJsonString();
    }
}
