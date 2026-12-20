using Microsoft.Extensions.Caching.Memory;

namespace Dealoware.Api.Auth;

/// <summary>
/// T18 (E6.6): a caller already checked in the last minute is not looked up again.
/// A cancelled key or a suspended participant stops working when this minute ends.
/// Revoke and rotate drop the entry in this process at once.
/// </summary>
public static class CallerCheck
{
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(1);

    private static readonly MemoryCache Cache = new(new MemoryCacheOptions());

    public readonly record struct CallerHit(string? Sub, string? Scope);

    public static bool TryGet(string credential, out string? sub)
    {
        if (TryGetCaller(credential, out var hit))
        {
            sub = hit.Sub;
            return true;
        }

        sub = null;
        return false;
    }

    public static bool TryGetCaller(string credential, out CallerHit hit)
    {
        if (Cache.TryGetValue(Key(credential), out CachedCaller? cached) && cached is not null)
        {
            hit = new CallerHit(cached.Sub, cached.Scope);
            return true;
        }

        hit = default;
        return false;
    }

    public static void Remember(string credential, string? sub, string? scope = null)
        => Cache.Set(Key(credential), new CachedCaller(sub, scope), FreshFor);

    public static void Forget(string? credential)
    {
        if (!string.IsNullOrWhiteSpace(credential))
            Cache.Remove(Key(credential));
    }

    private static string Key(string credential)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(credential)));

    private sealed record CachedCaller(string? Sub, string? Scope);
}
