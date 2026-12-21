using Dealoware.Domain.Events;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T17 (E7.1): stages an event on the request's context. The change's save before its commit
/// writes it; the database numbers it (<see cref="EngineEvent.Sequence"/>) in the order staged.
/// </summary>
public sealed class EngineEventLog : IEngineEventLog
{
    private readonly DealowareDbContext _context;

    public EngineEventLog(DealowareDbContext context)
    {
        _context = context;
    }

    public void Stage(EngineEvent engineEvent)
    {
        ArgumentNullException.ThrowIfNull(engineEvent);
        _context.EngineEvents.Add(engineEvent);
    }
}
