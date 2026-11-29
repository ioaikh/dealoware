using Dealoware.SearchProof;

// T11e (plan §7, spec §13): the speed proof tool. One mode a call; see ProofCommand.
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};
return await ProofCommand.RunAsync(args, Console.Out, cancel.Token);
