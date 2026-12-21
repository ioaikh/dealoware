using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dealoware.Infrastructure.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-25 (task document 2.9): signatures check with the key published at
/// <c>GET /events/keys</c>; a changed byte fails; the key ID is the current one; retired keys
/// are listed after it. The <c>kind</c> of each signed body and the headers sent with a message
/// are checked with the message (<c>EventPrivacyTests</c>, <c>CallbackAddressTests</c>).
/// </summary>
[Collection("WebAppTests")]
public class EventSigningTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public EventSigningTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T17_25_TheKeySet_IsOpen_Cacheable_AndChecksASignature()
    {
        using var response = await _factory.CreateClient().GetAsync("/events/keys");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text}");
        Assert.Equal(TimeSpan.FromMinutes(5), response.Headers.CacheControl?.MaxAge);
        Assert.True(response.Headers.CacheControl?.Public);

        var key = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("keys").EnumerateArray());
        Assert.Equal("EC", key.GetProperty("kty").GetString());
        Assert.Equal("P-256", key.GetProperty("crv").GetString());
        Assert.Equal("ES256", key.GetProperty("alg").GetString());
        Assert.Equal("sig", key.GetProperty("use").GetString());
        Assert.Equal(SearchTextRefillOffForTests.TestEventKeyId, key.GetProperty("kid").GetString());
        Assert.False(key.TryGetProperty("d", out _));

        var signer = _factory.Services.GetRequiredService<EventSigner>();
        Assert.Equal(SearchTextRefillOffForTests.TestEventKeyId, signer.KeyId);
        var body = Encoding.UTF8.GetBytes("""{"kind":"dealoware.event","id":"x"}""");
        var signature = signer.Sign(body);
        var published = FromJwk(key);
        Assert.Equal(64, EventSigner.FromBase64Url(signature).Length);
        Assert.True(EventSigner.Verify(body, signature, published));

        var changed = (byte[])body.Clone();
        changed[^2] ^= 1;
        Assert.False(EventSigner.Verify(changed, signature, published));
    }

    [Fact]
    public void T17_25_RetiredKeys_AreListedAfterTheCurrentOne_AndStillCheck()
    {
        var oldPem = EventSigningKeys.NewPrivateKeyPem();
        var oldKeys = EventSigningKeyValidator.Load(Settings(oldPem, "2026-11"), isDevelopment: false);
        using var oldSigner = new EventSigner(oldKeys);
        var body = Encoding.UTF8.GetBytes("""{"kind":"dealoware.deal"}""");
        var oldSignature = oldSigner.Sign(body);

        var keys = EventSigningKeyValidator.Load(
            Settings(EventSigningKeys.NewPrivateKeyPem(), "2026-12",
                EventSigningKeys.RetiredKeysJson(("2026-11", EventSigningKeys.PublicKeyPemOf(oldPem)))),
            isDevelopment: false);
        using var signer = new EventSigner(keys);

        var set = JsonDocument.Parse(JsonSerializer.Serialize(signer.KeySet())).RootElement.GetProperty("keys");
        Assert.Equal(new[] { "2026-12", "2026-11" }, set.EnumerateArray().Select(k => k.GetProperty("kid").GetString()));
        Assert.True(EventSigner.Verify(body, oldSignature, FromJwk(set[1])));
        Assert.False(EventSigner.Verify(body, oldSignature, FromJwk(set[0])));
        Assert.True(EventSigner.Verify(body, signer.Sign(body), FromJwk(set[0])));
    }

    internal static Func<string, string?> Settings(string? pem, string? keyId, string? retired = null)
        => name => name switch
        {
            EventSigningKeys.KeySetting => pem,
            EventSigningKeys.KeyIdSetting => keyId,
            EventSigningKeys.RetiredKeysSetting => retired,
            _ => null
        };

    /// <summary>A published key as a receiver reads it.</summary>
    internal static ECParameters FromJwk(JsonElement key) => new()
    {
        Curve = ECCurve.NamedCurves.nistP256,
        Q = new ECPoint
        {
            X = EventSigner.FromBase64Url(key.GetProperty("x").GetString()!),
            Y = EventSigner.FromBase64Url(key.GetProperty("y").GetString()!)
        }
    };
}
