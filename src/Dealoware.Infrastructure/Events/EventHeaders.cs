namespace Dealoware.Infrastructure.Events;

/// <summary>T17 (task document 2.5): the headers sent with every signed message.</summary>
public static class EventHeaders
{
    public const string MessageId = "Dealoware-Message-Id";
    public const string KeyId = "Dealoware-Key-Id";
    public const string Signature = "Dealoware-Signature";

    public static IReadOnlyDictionary<string, string> Of(Guid messageId, string keyId, string signature)
        => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [MessageId] = messageId.ToString("D"),
            [KeyId] = keyId,
            [Signature] = signature
        };
}
