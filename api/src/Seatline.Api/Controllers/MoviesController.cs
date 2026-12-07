using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Catalog;
using Seatline.Api.Data;

namespace Seatline.Api.Controllers;

/// <summary>Public movie catalog.</summary>
[ApiController]
[AllowAnonymous]
[Route("api/movies")]
public sealed class MoviesController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<MovieDto[]>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<MovieDto>>> List(CancellationToken ct) =>
        await db.Movies.AsNoTracking()
            .OrderBy(m => m.Title)
            .Select(m => new MovieDto(m.Id, m.Title, m.Synopsis, m.DurationMinutes, m.AgeRating, m.PosterUrl, m.TitleEs, m.SynopsisEs))
            .ToListAsync(ct);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<MovieDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MovieDto>> Get(Guid id, CancellationToken ct)
    {
        var movie = await db.Movies.AsNoTracking()
            .Where(m => m.Id == id)
            .Select(m => new MovieDto(m.Id, m.Title, m.Synopsis, m.DurationMinutes, m.AgeRating, m.PosterUrl, m.TitleEs, m.SynopsisEs))
            .FirstOrDefaultAsync(ct);
        return movie is null ? Problem(statusCode: StatusCodes.Status404NotFound, title: "Movie not found.") : movie;
    }
}
