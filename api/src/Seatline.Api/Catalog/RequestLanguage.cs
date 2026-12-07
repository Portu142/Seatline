using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Seatline.Api.Payments;

namespace Seatline.Api.Catalog;

/// <summary>
/// The language a request reads the catalog in, from its Accept-Language header: the most preferred of the supported
/// languages (English, Spanish), English when neither is listed or there is no request (background work).
/// The web app sends the language it shows, so titles and synopses match the rest of the page.
/// </summary>
public sealed class RequestLanguage(IHttpContextAccessor accessor)
{
    public bool Spanish => IsSpanish(accessor.HttpContext?.Request);

    public static bool IsSpanish(HttpRequest? request) =>
        request is not null && Detect(request.Headers.AcceptLanguage) == OrderLanguages.Spanish;

    /// <summary>"en" or "es": the highest-quality supported tag, ties kept in header order.</summary>
    public static string Detect(StringValues header)
    {
        if (!StringWithQualityHeaderValue.TryParseList(header, out var tags))
        {
            return OrderLanguages.English;
        }

        foreach (var tag in tags.Where(t => t.Quality is not 0).OrderByDescending(t => t.Quality ?? 1))
        {
            var primary = tag.Value.Value?.Split('-')[0];
            if (string.Equals(primary, OrderLanguages.Spanish, StringComparison.OrdinalIgnoreCase))
            {
                return OrderLanguages.Spanish;
            }

            if (string.Equals(primary, OrderLanguages.English, StringComparison.OrdinalIgnoreCase))
            {
                return OrderLanguages.English;
            }
        }

        return OrderLanguages.English;
    }
}
