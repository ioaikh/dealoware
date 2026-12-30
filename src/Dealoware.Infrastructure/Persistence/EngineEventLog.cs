using Dealoware.Domain.Events;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T17 (E7.1): stages an event on the request's context. The change's save before its commit
/// writes it; the database numbers it (<see cref="EngineEvent.Sequence"/>) in the order staged.
/// T30 (E7.1): the one place where an event is given the full bot that asked, if one did
/// (<see cref="EngineEvent.NoteFullBot"/> says which events take it).
/// </summary>
public sealed class EngineEventLog : IEngineEventLog
{
    private readonly DealowareDbContext _context;
    private readonly IAskingFullBot? _asking;

    /// <param name="asking">Which full bot is asking; null where no event staged can take one.</param>
    public EngineEventLog(DealowareDbContext context, IAskingFullBot? asking)
    {
        _context = context;
        _asking = asking;
    }

    public void Stage(EngineEvent engineEvent)
    {
        ArgumentNullException.ThrowIfNull(engineEvent);
        engineEvent.NoteFullBot(_asking?.Current);
        _context.EngineEvents.Add(engineEvent);
    }
}

/// <summary>T30: no full bot is asking: the commands that run without the API. The API puts its own in this one's place.</summary>
internal sealed class NoAskingFullBot : IAskingFullBot
{
    public AskingFullBot? Current => null;
}
