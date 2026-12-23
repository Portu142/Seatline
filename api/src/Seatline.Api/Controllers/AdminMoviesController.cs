using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Seatline.Api.Activity;
using Seatline.Api.Auth;
using Seatline.Api.Catalog;
using Seatline.Api.Data;
using Seatline.Api.Demo;

namespace Seatline.Api.Controllers;

/// <summary>Box office movie management.</summary>
[ApiController]
[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/movies")]
public sealed partial class AdminMoviesController(AppDbContext db, DemoPrivacy privacy, TimeProvider clock)
    : ControllerBase
{
    [HttpPost]
    [ProducesResponseType<MovieDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<MovieDto>> Create(MovieRequest request, CancellationToken ct)
    {
        if (PosterError(request) is { } error)
        {
            return error;
        }

        var movie = new Movie { Id = Guid.NewGuid(), CreatedAt = clock.GetUtcNow() };
        Apply(movie, request);
        db.Movies.Add(movie);
        ActivityLog.Add(
            db, await ActivityLog.ActorAsync(db, User, ct), ActivityActions.MovieCreated, movie.Id, movie.Title, null, movie.CreatedAt);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(
            nameof(MoviesController.Get), "Movies", new { id = movie.Id }, ToDto(movie));
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType<MovieDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MovieDto>> Update(Guid id, MovieRequest request, CancellationToken ct)
    {
        if (PosterError(request) is { } error)
        {
            return error;
        }

        var movie = await db.Movies.FindAsync([id], ct);
        if (movie is null)
        {
            return NotFoundProblem();
        }

        var before = Snapshot(movie);
        Apply(movie, request);
        var changes = Diff(before, Snapshot(movie));
        if (changes.Count > 0)
        {
            ActivityLog.Add(
                db, await ActivityLog.ActorAsync(db, User, ct), ActivityActions.MovieUpdated, movie.Id, movie.Title, new { changes }, clock.GetUtcNow());
        }

        await db.SaveChangesAsync(ct);
        return ToDto(movie);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var movie = await db.Movies.FindAsync([id], ct);
        if (movie is null)
        {
            return NotFoundProblem();
        }

        if (await db.Screenings.AnyAsync(s => s.MovieId == id, ct))
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Movie has screenings.",
                detail: "A movie that has screenings (scheduled or cancelled) cannot be deleted.");
        }

        db.Movies.Remove(movie);
        ActivityLog.Add(
            db, await ActivityLog.ActorAsync(db, User, ct), ActivityActions.MovieDeleted, movie.Id, movie.Title, null, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private ObjectResult NotFoundProblem() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "Movie not found.");

    private ActionResult? PosterError(MovieRequest request)
    {
        if (request.PosterUrl is null
            || SitePoster().IsMatch(request.PosterUrl)
            // A public demo takes no outside image: any visitor could put one on the billboard.
            || (!privacy.Public && Uri.TryCreate(request.PosterUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps))
        {
            return null;
        }

        ModelState.AddModelError(
            nameof(MovieRequest.PosterUrl),
            privacy.Public
                ? "PosterUrl must be a /posters/<name>.svg path in the public demo."
                : "PosterUrl must be an absolute https URL or a /posters/<name>.svg path.");
        return ValidationProblem(ModelState);
    }

    [GeneratedRegex(@"^/posters/[a-z0-9-]+\.svg\z")]
    private static partial Regex SitePoster();

    private static void Apply(Movie movie, MovieRequest request)
    {
        movie.Title = request.Title;
        movie.Synopsis = request.Synopsis;
        movie.DurationMinutes = request.DurationMinutes;
        movie.AgeRating = request.AgeRating;
        movie.PosterUrl = request.PosterUrl;
        movie.TitleEs = Blank(request.TitleEs);
        movie.SynopsisEs = Blank(request.SynopsisEs);
    }

    private sealed record Fields(
        string Title,
        string Synopsis,
        int DurationMinutes,
        string AgeRating,
        string? PosterUrl,
        string? TitleEs,
        string? SynopsisEs);

    private static Fields Snapshot(Movie m) =>
        new(m.Title, m.Synopsis, m.DurationMinutes, m.AgeRating, m.PosterUrl, m.TitleEs, m.SynopsisEs);

    private static IReadOnlyList<ActivityChange> Diff(Fields before, Fields after) =>
        ActivityLog.Diff(
            ("title", before.Title, after.Title, false),
            ("synopsis", before.Synopsis, after.Synopsis, true),
            ("durationMinutes", before.DurationMinutes, after.DurationMinutes, false),
            ("ageRating", before.AgeRating, after.AgeRating, false),
            ("posterUrl", before.PosterUrl, after.PosterUrl, true),
            ("titleEs", before.TitleEs, after.TitleEs, false),
            ("synopsisEs", before.SynopsisEs, after.SynopsisEs, true));

    /// <summary>An empty translation is no translation, so readers fall back to the original text.</summary>
    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static MovieDto ToDto(Movie m) =>
        new(m.Id, m.Title, m.Synopsis, m.DurationMinutes, m.AgeRating, m.PosterUrl, m.TitleEs, m.SynopsisEs);
}
