using Dealoware.Domain.Events;
using Dealoware.Domain.Participants;

namespace Dealoware.Api.Auth;

/// <summary>
/// T30 (E7.1): the full bot of the request in hand, from its checked caller
/// (<see cref="CallerCheck.ItemKey"/>), never from anything else the request says: a full bot's key,
/// or a token made from one. It checks no credential itself: a request whose caller was not
/// checked, or is not valid, has none, and so has work outside a request.
/// </summary>
public sealed class AskingFullBotOfRequest(IHttpContextAccessor request) : IAskingFullBot
{
    public AskingFullBot? Current
        => request.HttpContext?.Items.TryGetValue(CallerCheck.ItemKey, out var stored) == true
           && stored is CheckedCaller { IsPass: false, BotId: { } bot } caller
           && string.Equals(caller.Scope, Bot.ScopeFull, StringComparison.Ordinal)
            ? new AskingFullBot(caller.Sub, bot)
            : null;
}
