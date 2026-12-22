namespace Seatline.Api.Demo;

/// <summary>Whether requests are being turned away because the public demo is resetting. One reset runs at a time.</summary>
public sealed class DemoPause
{
    private volatile bool _on;

    public bool IsOn => _on;

    /// <summary>Pauses requests until the result is disposed.</summary>
    public IDisposable Begin()
    {
        _on = true;
        return new Ending(this);
    }

    private sealed class Ending(DemoPause pause) : IDisposable
    {
        public void Dispose() => pause._on = false;
    }
}

/// <summary>
/// Answers 503 while the demo resets, except for the health check and <c>GET /api/demo</c>. It goes after CORS, so the
/// web can read the answer, and before authentication, which reads accounts that are being erased.
/// </summary>
public sealed class DemoPauseMiddleware(RequestDelegate next, DemoPause pause)
{
    private const string RetryAfterSeconds = "10";

    public Task InvokeAsync(HttpContext context)
    {
        if (!pause.IsOn || IsAlwaysServed(context.Request))
        {
            return next(context);
        }

        context.Response.Headers.RetryAfter = RetryAfterSeconds;
        return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Demo restarting",
                detail: "The public demo is being reset. Try again in a few seconds.")
            .ExecuteAsync(context);
    }

    private static bool IsAlwaysServed(HttpRequest request) =>
        request.Path.Equals("/health", StringComparison.OrdinalIgnoreCase)
        || (HttpMethods.IsGet(request.Method)
            && request.Path.Equals("/api/demo", StringComparison.OrdinalIgnoreCase));
}
