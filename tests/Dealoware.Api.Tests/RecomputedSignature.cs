using System.Security.Cryptography;
using System.Text;

namespace Dealoware.Api.Tests;

/// <summary>
/// AWS's Signature Version 4 of a request as it was sent, worked out step by step from its published
/// description and apart from the engine's signer: the method, address and headers are those that went
/// out, so a signer that signed anything else gives another signature.
/// </summary>
internal static class RecomputedSignature
{
    public static string Of(StubHttpHandler.Seen request, string signingKey, string region, string service)
    {
        var signedHeaders = request.Headers["Authorization"].Split("SignedHeaders=")[1].Split(", Signature=")[0];
        var time = request.Headers["x-amz-date"];
        var scope = $"{time[..8]}/{region}/{service}/aws4_request";
        var headers = string.Concat(signedHeaders.Split(';').Select(name => $"{name}:{(name == "host" ? request.Uri.Host : request.Headers[name])}\n"));
        var canonical = $"{request.Method.Method}\n{request.Uri.AbsolutePath}\n{request.Uri.Query.TrimStart('?')}\n{headers}\n{signedHeaders}\n{request.Headers["x-amz-content-sha256"]}";
        var toSign = $"AWS4-HMAC-SHA256\n{time}\n{scope}\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";

        var key = Encoding.UTF8.GetBytes("AWS4" + signingKey);
        foreach (var part in scope.Split('/'))
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));
    }
}
