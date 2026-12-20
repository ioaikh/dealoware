namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T15 (E3.10): one row's place in a party's list, newest first: its creation time as read
/// from the database, then its ID. The cursor that carries it is T11's
/// <c>PageCursor</c>, read and written by the list endpoints.
/// </summary>
public readonly record struct PartyListPlace(DateTimeOffset CreatedAt, Guid Id);
