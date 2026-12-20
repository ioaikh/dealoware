namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T16 (E3.4): the first result of a deal write, kept so the same caller and
/// key return it again and change nothing more.
/// </summary>
public sealed class RequestReceipt
{
    public const string TableName = "RequestReceipts";

    public const string HoldingIndexName = "IX_RequestReceipts_Caller_Key";

    public const string SqliteColumns = "RequestReceipts.CallerSub, RequestReceipts.Key";

    public const int MaxKeyLength = 200;

    public Guid Id { get; private set; }

    public string CallerSub { get; private set; } = string.Empty;

    public string Key { get; private set; } = string.Empty;

    public string Path { get; private set; } = string.Empty;

    public int StatusCode { get; private set; }

    public string Body { get; private set; } = string.Empty;

    public string? Location { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private RequestReceipt() { }

    public static RequestReceipt Create(
        string callerSub,
        string key,
        string path,
        int statusCode,
        string body,
        string? location,
        DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            CallerSub = callerSub,
            Key = key,
            Path = path,
            StatusCode = statusCode,
            Body = body,
            Location = location,
            CreatedAt = now.ToUniversalTime()
        };
}
