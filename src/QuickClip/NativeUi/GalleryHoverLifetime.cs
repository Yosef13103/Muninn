using System.Windows.Threading;

namespace QuickClip.NativeUi;

/// <summary>Dispatcher-confined latest-only hover queue. A draining decoder owns
/// its request until teardown; superseded pending requests never join a task chain.</summary>
internal sealed class GalleryHoverLifetime<T>(Dispatcher dispatcher, CancellationToken lifetime,
    Func<T,CancellationToken,Task> render, Action<T> retire, Action<Exception> failure) where T:class
{
    private sealed class Entry(T value,CancellationTokenSource cancellation)
    {
        internal readonly T Value=value;
        internal readonly CancellationTokenSource Cancellation=cancellation;
        internal readonly long Due=Environment.TickCount64+500;
    }

    private Entry? current,running;
    internal T? Current=>current?.Value;
    internal Task Drain { get; private set; }=Task.CompletedTask;
    // Counts distinct owned request roots, including a canceled decoder draining.
    internal int OwnedCount=>(running==null?0:1)+(current!=null&&!ReferenceEquals(current,running)?1:0);

    internal void Start(T value)
    {
        dispatcher.VerifyAccess();
        Stop();
        if(lifetime.IsCancellationRequested)return;
        current=new(value,CancellationTokenSource.CreateLinkedTokenSource(lifetime));
        if(Drain.IsCompleted)Drain=PumpAsync();
    }

    internal void Stop()
    {
        dispatcher.VerifyAccess();
        if(current is not {} old)return;
        current=null;
        try{retire(old.Value);}
        finally
        {
            try{old.Cancellation.Cancel();}
            finally{if(!ReferenceEquals(old,running))old.Cancellation.Dispose();}
        }
    }

    private async Task PumpAsync()
    {
        // Publish Drain before a synchronous completion or callback can reenter Start.
        await Dispatcher.Yield(DispatcherPriority.Background);
        while(current is {} entry)
        {
            running=entry;
            var token=entry.Cancellation.Token;
            try
            {
                long remaining=entry.Due-Environment.TickCount64;
                if(remaining>0)await Task.Delay((int)remaining,token);
                token.ThrowIfCancellationRequested();
                if(ReferenceEquals(current,entry))await render(entry.Value,token);
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){}
            catch(Exception ex){failure(ex);}
            finally
            {
                try
                {
                    if(ReferenceEquals(current,entry)){current=null;retire(entry.Value);}
                }
                finally{running=null;entry.Cancellation.Dispose();}
            }
        }
    }
}
