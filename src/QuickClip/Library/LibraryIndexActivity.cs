namespace QuickClip.Library;

internal enum LibraryIndexOutcome { Completed, Cancelled, Failed }
internal sealed record LibraryIndexProgress(string Label, double? Fraction);

// One instance per serialized LibraryPageService reconciliation gate. Reports
// actual scanner/materialization callbacks, never estimates a scan denominator.
internal sealed class LibraryIndexActivity(Action<LibraryIndexOutcome> settled)
{
    private LibraryIndexProgress? current;
    internal LibraryIndexProgress? Current => Volatile.Read(ref current);

    internal async Task RunAsync(Func<Action<string,double?>,Task> operation)
    {
        Volatile.Write(ref current,new("Preparing library index",null));
        LibraryIndexOutcome outcome=LibraryIndexOutcome.Failed;
        try
        {
            await operation((label,fraction)=>Volatile.Write(ref current,
                new(label,fraction is double f&&double.IsFinite(f)&&f>=0&&f<=1?f:null))).ConfigureAwait(false);
            outcome=LibraryIndexOutcome.Completed;
        }
        catch(OperationCanceledException){outcome=LibraryIndexOutcome.Cancelled;throw;}
        finally
        {
            Volatile.Write(ref current,null);
            settled(outcome);
        }
    }
}
