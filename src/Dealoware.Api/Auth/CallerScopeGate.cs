using Dealoware.Api.Admin;
using Dealoware.Api.Speed;

namespace Dealoware.Api.Auth;

/// <summary>
/// T20 (E6.3, task document 2.5): an endpoint an <c>assistant</c> key (or a token from one) may
/// use. Only the assistant doorway is marked: <c>POST /assistant/invoke</c> and
/// <c>GET /assistant/capabilities</c>. Every other endpoint, present or future, refuses such a
/// caller. A pass (the Platform acting for a user) is refused at a marked endpoint: the
/// assistant is never run on a pass (E6.1, AST-18).
/// </summary>
public sealed class AllowAssistantScopeMetadata
{
    public static readonly AllowAssistantScopeMetadata Instance = new();

    private AllowAssistantScopeMetadata()
    {
    }
}

public static class AllowAssistantScopeExtensions
{
    /// <summary>Marks the route as part of the assistant doorway: an <c>assistant</c> key works here.</summary>
    public static TBuilder AllowAssistantScope<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(AllowAssistantScopeMetadata.Instance);
}

/// <summary>
/// T20 (E6.3, task document 2.5, 2.6): the scope rule, deny by default, after the counting step's
/// caller check. It reads the checked caller from the request (no second check) and the
/// endpoint's metadata:
/// <list type="bullet">
/// <item>a caller with scope <c>assistant</c> passes only on an endpoint marked
/// <see cref="AllowAssistantScopeMetadata"/>; anywhere else 403
/// (<see cref="AssistantOnlyAtDoorway"/>);</item>
/// <item>a pass is refused at a marked endpoint (the doorway) with 403 (<see cref="PassNotHere"/>);</item>
/// <item>T22 (question 1 (c), task document 2.2, step 0): at a marked endpoint, every other caller
/// whose scope is not <c>assistant</c> (a participant key, a full bot key, or a token of either) is
/// refused with 403 (<see cref="OnlyAssistantKeyAtDoorway"/>). Like the gate's other refusals, it
/// writes no log line.</item>
/// </list>
/// Outside the gate: the admin host's paths (the admin session guards them; the counting step
/// reads no credential there), the routes exempt from counting (<c>/health</c>), and a request
/// with no endpoint (404).
/// </summary>
public sealed class CallerScopeGate
{
    public const string AssistantOnlyAtDoorway = "An assistant key works only at the assistant doorway.";

    public const string PassNotHere = "A pass cannot be used here.";

    /// <summary>T22 (question 1 (c)): the doorway takes only an assistant key or its token.</summary>
    public const string OnlyAssistantKeyAtDoorway = "Only an assistant key works at the assistant doorway.";

    private readonly RequestDelegate _next;

    public CallerScopeGate(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint is null
            || endpoint.Metadata.GetMetadata<SpeedExemptMetadata>() is not null
            || context.Request.Path.StartsWithSegments(AdminHostMiddleware.AdminPathPrefix)
            || !context.Items.TryGetValue(CallerCheck.ItemKey, out var stored)
            || stored is not CheckedCaller caller)
        {
            await _next(context);
            return;
        }

        var doorway = endpoint.Metadata.GetMetadata<AllowAssistantScopeMetadata>() is not null;
        if (caller.IsAssistantScope && !doorway)
        {
            await Results.Json(new { error = AssistantOnlyAtDoorway }, statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(context);
            return;
        }

        if (caller.IsPass && doorway)
        {
            await Results.Json(new { error = PassNotHere }, statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(context);
            return;
        }

        if (doorway && !caller.IsAssistantScope)
        {
            await Results.Json(new { error = OnlyAssistantKeyAtDoorway }, statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(context);
            return;
        }

        await _next(context);
    }
}
