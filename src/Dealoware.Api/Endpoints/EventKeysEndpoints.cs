using Dealoware.Infrastructure.Events;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T17 (task document 2.9): <c>GET /events/keys</c>, the engine's public signing keys as a JSON
/// Web Key Set, open to anyone, cacheable for 5 minutes. A receiver checks each message and each
/// deal with the key its ID names, and fetches the set again when it meets an ID it does not know.
/// </summary>
public static class EventKeysEndpoints
{
    public const string KeysPath = "/events/keys";

    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);

    public static void MapEventKeysEndpoints(this WebApplication app)
    {
        app.MapGet(KeysPath, (HttpContext http, EventSigner signer) =>
            {
                http.Response.Headers.CacheControl = $"public, max-age={(int)CacheFor.TotalSeconds}";
                return Results.Json(signer.KeySet());
            })
            .AllowAnonymous()
            .WithName("GetEventSigningKeys")
            .WithTags("Events")
            .Produces(StatusCodes.Status200OK);
    }
}
