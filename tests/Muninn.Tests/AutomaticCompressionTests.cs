using Muninn.Library;
using Muninn.Media;
using Outcome = Muninn.Library.LibraryIndex.CompressionOutcome;

namespace Muninn.Tests;

public sealed class AutomaticCompressionTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "muninn-compression-" + Guid.NewGuid().ToString("N"))).FullName;
    private string QueueFile => Path.Combine(_folder, "queue.json");
    public void Dispose() => Directory.Delete(_folder, true);

    private static MediaSource Clip(int n) => new($@"C:\Clips\{n}.mp4", new FileStamp(1, 2, 30_000_000 + n, "volume:" + n));

    [Fact]
    public void Off_by_default() => Assert.False(new AppSettings().AutoCompressClips);

    [Fact]
    public void Queue_survives_a_restart_and_holds_each_exact_file_once()
    {
        var queue = new CompressionQueue(QueueFile);
        Assert.True(queue.TryAdd(Clip(1)));
        Assert.False(queue.TryAdd(Clip(1)));
        Assert.True(queue.TryAdd(Clip(2)));
        Assert.False(queue.TryAdd(new(@"C:\Clips\unverified.mp4", new FileStamp(1, 2, 3, null))));

        var restarted = new CompressionQueue(QueueFile);
        Assert.Equal(2, restarted.Count);
        Assert.Equal(Clip(1), restarted.Next(Now)!.Source);
        restarted.Settle(restarted.Next(Now)!, Outcome.Completed, Now);
        Assert.Equal(Clip(2), new CompressionQueue(QueueFile).Next(Now)!.Source);
    }

    [Fact]
    public void Failures_back_off_and_then_give_up()
    {
        var queue = new CompressionQueue(QueueFile);
        queue.TryAdd(Clip(1));
        var time = Now;
        foreach (int minutes in new[] { 5, 20 })
        {
            var entry = queue.Next(time)!;
            Assert.False(entry.LastAttempt);
            queue.Settle(entry, Outcome.Failed, time);
            Assert.Null(queue.Next(time.AddMinutes(minutes - 1)));
            time = time.AddMinutes(minutes);
        }
        var last = queue.Next(time)!;
        Assert.True(last.LastAttempt);
        queue.Settle(last, Outcome.Failed, time);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void Interruptions_never_use_up_attempts_and_let_other_clips_go_first()
    {
        var queue = new CompressionQueue(QueueFile);
        queue.TryAdd(Clip(1));
        queue.TryAdd(Clip(2));
        var time = Now;
        for (int i = 0; i < 10; i++, time = time.AddMinutes(5))
            queue.Settle(queue.Next(time)!, Outcome.Interrupted, time);
        Assert.Equal(2, queue.Count);
        Assert.Equal(0, queue.Next(time)!.Attempts);

        queue = new CompressionQueue(Path.Combine(_folder, "other.json"));
        queue.TryAdd(Clip(1));
        queue.TryAdd(Clip(2));
        queue.Settle(queue.Next(Now)!, Outcome.Interrupted, Now);
        Assert.Equal(Clip(2), queue.Next(Now)!.Source);
    }

    [Fact]
    public void Turning_it_off_while_a_clip_is_running_forgets_that_clip_too()
    {
        var queue = new CompressionQueue(QueueFile);
        queue.TryAdd(Clip(1));
        var running = queue.Next(Now)!;
        queue.Clear();
        queue.Settle(running, Outcome.Interrupted, Now);
        Assert.Equal(0, queue.Count);
        Assert.Equal(0, new CompressionQueue(QueueFile).Count);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[null,{\"Source\":null,\"Attempts\":0},{\"Source\":{\"Path\":\"relative.mp4\",\"Stamp\":{\"Identity\":\"v:1\"}}}]")]
    public void A_damaged_queue_file_is_ignored(string content)
    {
        File.WriteAllText(QueueFile, content);
        var queue = new CompressionQueue(QueueFile);
        Assert.Equal(0, queue.Count);
        Assert.True(queue.TryAdd(Clip(1)));
        Assert.Equal(1, new CompressionQueue(QueueFile).Count);
    }

    [Fact]
    public void Queue_is_bounded()
    {
        var queue = new CompressionQueue(QueueFile);
        for (int i = 0; i < CompressionQueue.Capacity; i++) Assert.True(queue.TryAdd(Clip(i)));
        Assert.False(queue.TryAdd(Clip(CompressionQueue.Capacity)));
    }

    [Theory]
    [InlineData(false, false, false, false, false, 300, true, false)]
    [InlineData(false, false, false, false, false, 299, false, false)] // keeps going, but does not start yet
    [InlineData(false, false, false, false, false, 1, false, true)]
    [InlineData(true, false, false, false, false, 900, false, true)]
    [InlineData(false, true, false, false, false, 900, false, true)]
    [InlineData(false, false, true, false, false, 900, false, true)]
    [InlineData(false, false, false, true, false, 900, false, true)]
    [InlineData(false, false, false, false, true, 900, false, true)]
    public void Starts_only_when_idle_and_stops_for_anything_else(bool capturing, bool combining, bool jobs, bool fullScreen,
        bool battery, int idleSeconds, bool start, bool stop)
    {
        var activity = new CompressionActivity(capturing, combining, jobs, fullScreen, battery, TimeSpan.FromSeconds(idleSeconds));
        Assert.Equal((start, stop), (activity.CanStart, activity.MustStop));
    }
}
