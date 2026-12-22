using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Speed;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18-25 (task document 2.7, owner's decision 4 (a)): every route takes a body of at most
/// 1,048,576 bytes; over it, 413 with <c>{"error":"The request body is too large."}</c>, whether
/// the length is declared or the body is sent in chunks; listing create and edit included.
/// </summary>
public sealed class BodySizeTests
{
    private static readonly string TooLargeBody = JsonSerializer.Serialize(new { error = BodySizeMiddleware.TooLarge });

    private static async Task AssertTooLargeAsync(HttpResponseMessage response, string what)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.RequestEntityTooLarge, $"{what}: {(int)response.StatusCode} {text}");
        Assert.Equal(TooLargeBody, text);
    }

    /// <summary>
    /// A request whose body declares no length, as a client sending in chunks: made on the test
    /// server's own request (its HTTP client would declare the length), the body read as it comes.
    /// </summary>
    private static async Task<(int Status, string Body)> SendUnsizedAsync(
        SpeedWebApplicationFactory host, SpeedParty party, string method, string path, byte[] body, string? ifMatch)
    {
        var context = await host.Server.SendAsync(c =>
        {
            c.Request.Method = method;
            c.Request.Path = path;
            c.Request.Headers.Authorization = $"ApiKey {party.ApiKey}";
            c.Request.ContentType = "application/json";
            if (ifMatch is not null)
                c.Request.Headers.IfMatch = ifMatch;
            c.Request.Headers.TransferEncoding = "chunked";
            c.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>(new HasBody());
            c.Request.Body = new MemoryStream(body);
            c.Request.ContentLength = null;
        });
        Assert.Null(host.LastContentLength);
        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync());
    }

    /// <summary>A chunked body, as the server says of one (the test server's own request says none).</summary>
    private sealed class HasBody : Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    [Fact]
    public async Task T18_25_EveryRouteThatTakesABody_RefusesOneByteOverTheBound_With413AndItsBody()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        var over = new byte[BodySizeMiddleware.MaxBytes + 1];
        Array.Fill(over, (byte)' ');

        var routes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Method: m, Endpoint: e)))
            .Where(r => r.Method is "POST" or "PUT" or "PATCH" or "DELETE")
            .ToList();
        Assert.True(routes.Count > 30, $"{routes.Count} routes");

        var sent = new List<string>();
        foreach (var (method, endpoint) in routes)
        {
            var path = "/" + string.Join('/', endpoint.RoutePattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
            {
                Microsoft.AspNetCore.Routing.Patterns.RoutePatternLiteralPart literal => literal.Content,
                Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart => Guid.NewGuid().ToString("D"),
                Microsoft.AspNetCore.Routing.Patterns.RoutePatternSeparatorPart separator => separator.Content,
                _ => string.Empty,
            }))));
            using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = new ByteArrayContent(over) };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            if (path.StartsWith("/admin", StringComparison.Ordinal))
                request.Headers.Host = Dealoware.Infrastructure.Admin.AdminHostOptions.ProductionAdminHost;
            using var response = await party.Client.SendAsync(request);
            await AssertTooLargeAsync(response, $"{method} {path}");
            sent.Add($"{method} {System.Text.RegularExpressions.Regex.Replace(path, "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", "{id}")}");
        }

        // Listing create and edit among them.
        Assert.Contains("POST /artifacts", sent);
        Assert.Contains("PUT /artifacts/{id}", sent);
    }

    [Fact]
    public async Task T18_25_ListingCreateAndEdit_InChunks_OverTheBound_Are413_NothingStoredOrChanged_AndAtTheBoundTheCreatePasses()
    {
        await using var host = new SpeedWebApplicationFactory();
        var owner = await RegisterAsync(host);

        // Exactly the bound: a valid listing padded with spaces.
        var body = ListingTestHarness.Body("Bound lamp");
        var atTheBound = body[..^1] + new string(' ', (int)BodySizeMiddleware.MaxBytes - Encoding.UTF8.GetByteCount(body)) + "}";
        Assert.Equal(BodySizeMiddleware.MaxBytes, Encoding.UTF8.GetByteCount(atTheBound));
        var id = await ListingTestHarness.CreateIdAsync(owner.Client, atTheBound);
        var listings = await host.ReadAsync(db => db.Artifacts.CountAsync());

        var overTheBound = Encoding.UTF8.GetBytes(atTheBound[..^1] + " }");
        var create = await SendUnsizedAsync(host, owner, "POST", "/artifacts", overTheBound, ifMatch: null);
        Assert.Equal((413, TooLargeBody), create);
        Assert.Equal(listings, await host.ReadAsync(db => db.Artifacts.CountAsync()));

        var edit = await SendUnsizedAsync(host, owner, "PUT", $"/artifacts/{id}", overTheBound, ListingTestHarness.Tag(0));
        Assert.Equal((413, TooLargeBody), edit);
        Assert.Equal(0u, (await ListingTestHarness.ListingAsync(host, id)).Version);
    }
}
