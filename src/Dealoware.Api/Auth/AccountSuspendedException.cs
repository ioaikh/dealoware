namespace Dealoware.Api.Auth;

/// <summary>T24 (E6.7): the caller is suspended. The reason is shown to them.</summary>
public sealed class AccountSuspendedException : Exception
{
    public AccountSuspendedException(string reason)
        : base(reason)
    {
        Reason = reason;
    }

    public string Reason { get; }
}
