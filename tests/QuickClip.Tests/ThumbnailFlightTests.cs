using QuickClip.Web;

namespace QuickClip.Tests;

public sealed class ThumbnailFlightTests
{
    [Fact]
    public async Task Origin_cancel_keeps_producer_and_last_cancel_keeps_lease_until_drain()
    {
        var flights=new ThumbnailFlights<int,int>();
        using var firstCancellation=new CancellationTokenSource();
        using var lastCancellation=new CancellationTokenSource();
        var drain=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var firstLease=new ThumbnailReadLeases();
        firstLease.Add(()=>released.TrySetResult());
        using var secondLease=new ThumbnailReadLeases();
        var first=flights.JoinAsync(1,firstLease,async token=>
        {
            using var registration=token.Register(()=>cancelled.TrySetResult());
            await drain.Task;
            token.ThrowIfCancellationRequested();
            return 7;
        },firstCancellation.Token);
        var last=flights.JoinAsync(1,secondLease,_=>throw new InvalidOperationException("Duplicate producer"),lastCancellation.Token);
        try
        {
            firstCancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>first.WaitAsync(TimeSpan.FromSeconds(5)));
            firstLease.Dispose();
            Assert.False(cancelled.Task.IsCompleted);
            Assert.False(released.Task.IsCompleted);
            lastCancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>last.WaitAsync(TimeSpan.FromSeconds(5)));
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(released.Task.IsCompleted);
            // A replacement can start while the abandoned producer drains.
            using var retryLease=new ThumbnailReadLeases();
            Assert.Equal(9,await flights.JoinAsync(1,retryLease,_=>Task.FromResult(9),default));
        }
        finally{drain.TrySetResult();}
        await released.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Failure_retries_and_surviving_waiter_gets_one_shared_result()
    {
        var flights=new ThumbnailFlights<int,int>();
        using var failed=new ThumbnailReadLeases();
        await Assert.ThrowsAsync<IOException>(()=>flights.JoinAsync(1,failed,_=>Task.FromException<int>(new IOException()),default));
        using var first=new ThumbnailReadLeases();
        using var second=new ThumbnailReadLeases();
        using var cancel=new CancellationTokenSource();
        var produced=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts=0;
        var a=flights.JoinAsync(1,first,_=>{starts++;return produced.Task;},cancel.Token);
        var b=flights.JoinAsync(1,second,_=>throw new InvalidOperationException("Duplicate producer"),default);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>a.WaitAsync(TimeSpan.FromSeconds(5)));
        produced.SetResult(7);
        Assert.Equal(7,await b.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1,starts);
    }

    [Fact]
    public void Leases_release_reverse_order_once_even_with_duplicate_dispose()
    {
        var order=new List<int>();
        using var leases=new ThumbnailReadLeases();
        leases.Add(()=>order.Add(1));leases.Add(()=>order.Add(2));
        using var retained=leases.Retain();
        leases.Dispose();leases.Dispose();
        Assert.Empty(order);
        retained.Dispose();retained.Dispose();
        Assert.Equal(new[]{2,1},order);
    }
}