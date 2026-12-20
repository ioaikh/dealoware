namespace Dealoware.Api.Auth;

/// <summary>T24: a suspended caller is told the reason, instead of an empty refusal.</summary>
public sealed class SuspensionMiddleware
{
    private readonly RequestDelegate _next;

    public SuspensionMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex) when (Find(ex) is { } suspended && !context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "This account is suspended.", reason = suspended.Reason });
        }
    }

    private static AccountSuspendedException? Find(Exception exception)
    {
        for (var cursor = exception; cursor is not null; cursor = cursor.InnerException)
        {
            if (cursor is AccountSuspendedException suspended)
                return suspended;
        }
        return null;
    }
}
