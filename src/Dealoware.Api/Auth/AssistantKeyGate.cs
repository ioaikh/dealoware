using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;

namespace Dealoware.Api.Auth;

/// <summary>
/// T20 (E6.3, S6): an assistant key is refused everywhere except the assistant doorway.
/// </summary>
public sealed class AssistantKeyGate
{
    private readonly RequestDelegate _next;

    public AssistantKeyGate(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(
        HttpContext context,
        IParticipantRepository participants,
        IApiKeyRepository keys,
        JwtService jwt)
    {
        if (context.Request.Headers.ContainsKey("Authorization"))
            await AuthHelper.GetAuthenticatedSub(context, participants, keys, jwt, context.RequestAborted);

        if (context.Items.ContainsKey(AuthHelper.AssistantRefusedItem))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                new { error = "An assistant key works only at the assistant doorway." },
                context.RequestAborted);
            return;
        }

        await _next(context);
    }
}
