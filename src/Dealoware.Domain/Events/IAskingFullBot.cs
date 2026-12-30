namespace Dealoware.Domain.Events;

/// <summary>T30 (E7.1): a full bot that is asking, and the participant it acts as.</summary>
public sealed record AskingFullBot(string ParticipantSub, Guid BotId);

/// <summary>
/// T30 (E7.1): which full bot is asking now. The event log asks it when an event is staged,
/// because the caller is known in the API alone. Null for every other caller (a participant key, a
/// pass, an assistant bot, the admin console) and for work with no request, as the background tasks.
/// </summary>
public interface IAskingFullBot
{
    AskingFullBot? Current { get; }
}
