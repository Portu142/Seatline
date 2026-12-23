using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Pricing;

namespace Seatline.Api.Controllers;

/// <summary>Public screening schedule.</summary>
[ApiController]
[AllowAnonymous]
[Route("api/screenings")]
public sealed class ScreeningsController(
    AppDbContext db,
    TimeProvider clock,
    IOptions<ScreeningOptions> screeningOptions,
    IOptions<PricingOptions> pricingOptions) : ControllerBase
{
    private bool IsSpectatorDay(DateTimeOffset startsAt) =>
        pricingOptions.Value.IsSpectatorDay(startsAt, TimeZoneInfo.FindSystemTimeZoneById(screeningOptions.Value.TimeZone));

    /// <summary>Scheduled screenings starting in [from, to). Defaults to now through the next 7 days.</summary>
    [HttpGet]
    [ProducesResponseType<ScreeningDto[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ScreeningDto>>> List(
        DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var start = (from ?? clock.GetUtcNow()).ToUniversalTime();
        var end = (to ?? start.AddDays(7)).ToUniversalTime();
        var spanish = RequestLanguage.IsSpanish(Request);
        var screenings = await db.Screenings.AsNoTracking()
            .Where(s => s.Status == ScreeningStatus.Scheduled && s.StartsAt >= start && s.StartsAt < end)
            .OrderBy(s => s.StartsAt)
            .Select(s => new ScreeningDto(
                s.Id, s.MovieId, spanish ? s.Movie.TitleEs ?? s.Movie.Title : s.Movie.Title, s.AuditoriumId,
                db.Auditoriums.Where(a => a.Id == s.AuditoriumId).Select(a => a.Name).First(),
                s.StartsAt, s.EndsAt, s.Price, s.Status.ToString()))
            .ToListAsync(ct);
        return screenings.ConvertAll(s => s with { IsSpectatorDay = IsSpectatorDay(s.StartsAt) });
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType<ScreeningDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ScreeningDetailDto>> Get(Guid id, CancellationToken ct)
    {
        var spanish = RequestLanguage.IsSpanish(Request);
        var screening = await db.Screenings.AsNoTracking()
            .Where(s => s.Id == id)
            .Select(s => new ScreeningDetailDto(
                s.Id,
                s.MovieId,
                spanish ? s.Movie.TitleEs ?? s.Movie.Title : s.Movie.Title,
                spanish ? s.Movie.SynopsisEs ?? s.Movie.Synopsis : s.Movie.Synopsis, s.Movie.DurationMinutes, s.Movie.AgeRating,
                s.Movie.PosterUrl, s.AuditoriumId,
                db.Auditoriums.Where(a => a.Id == s.AuditoriumId).Select(a => a.Name).First(),
                s.StartsAt, s.EndsAt, s.Price, s.Status.ToString()))
            .FirstOrDefaultAsync(ct);
        return screening is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Screening not found.")
            : screening with { IsSpectatorDay = IsSpectatorDay(screening.StartsAt) };
    }
}
