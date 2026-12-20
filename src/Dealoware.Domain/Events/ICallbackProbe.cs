using System.Net;

namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (S2): one call to an address, with redirects off and the connection
/// pinned to an address the rule already allowed.
/// </summary>
public interface ICallbackProbe
{
    Task<string?> GetAsync(Uri url, IPAddress address, CancellationToken cancellationToken = default);

    Task<int?> PostAsync(Uri url, IPAddress address, string body, string signature, string keyId, CancellationToken cancellationToken = default);
}
