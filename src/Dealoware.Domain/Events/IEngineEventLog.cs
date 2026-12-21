namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E7.1): where a change stages its events. <see cref="Stage"/> only adds the event to the
/// unit of work of the change; the change's own save before its commit writes it, so the event
/// commits or rolls back with the change. Events staged in one change are numbered in the order
/// they are staged.
/// </summary>
public interface IEngineEventLog
{
    void Stage(EngineEvent engineEvent);
}
