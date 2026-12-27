using System.Text.RegularExpressions;

namespace ACST.Api.Middleware;

public sealed partial class SecurityHeadersMiddleware
{
    public const string CorrelationIdHeaderName = "X-Correlation-ID";
    private readonly RequestDelegate _next;
    private readonly IWebHostEnvironment _environment;

    public SecurityHeadersMiddleware(RequestDelegate next, IWebHostEnvironment environment)
    {
        _next = next;
        _environment = environment;
    }

    [GeneratedRegex("^[a-zA-Z0-9\\-_]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidCorrelationIdRegex();

    public async Task InvokeAsync(HttpContext context)
    {
        string correlationId;
        if (context.Request.Headers.TryGetValue(CorrelationIdHeaderName, out var existingId)
            && !string.IsNullOrWhiteSpace(existingId)
            && ValidCorrelationIdRegex().IsMatch(existingId.ToString().Trim()))
        {
            correlationId = existingId.ToString().Trim();
        }
        else
        {
            correlationId = Guid.NewGuid().ToString("D");
        }

        context.TraceIdentifier = correlationId;

        var requestPath = context.Request.Path;
        var isDevDocsPath = _environment.IsDevelopment()
            && (requestPath.StartsWithSegments("/scalar", StringComparison.OrdinalIgnoreCase)
                || requestPath.StartsWithSegments("/openapi", StringComparison.OrdinalIgnoreCase));
        var isMagicLinkPath = requestPath.StartsWithSegments("/api/ClassSessions/magic-link", StringComparison.OrdinalIgnoreCase);

        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers[CorrelationIdHeaderName] = correlationId;
            headers["X-App-Name"] = "ChrononAttendanceTracker";
            headers["X-Executed-At"] = DateTime.UtcNow.ToString("O");
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";

            if (!isDevDocsPath)
            {
                headers["Content-Security-Policy"] = isMagicLinkPath
                    ? "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'"
                    : "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
            }

            return Task.CompletedTask;
        });

        await _next(context);
    }
}
