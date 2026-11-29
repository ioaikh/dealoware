namespace Dealoware.SearchProof;

/// <summary>
/// T11e (plan §7, spec §13): the speed proof tool. One mode a call; see <see cref="ProofCommand"/>.
/// A named entry point, not top-level statements, so that the test project, which references
/// both this tool and the engine, sees one <c>Program</c> only: the engine's.
/// </summary>
internal static class ProofProgram
{
    public static async Task<int> Main(string[] args)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        return await ProofCommand.RunAsync(args, Console.Out, cancel.Token);
    }
}
