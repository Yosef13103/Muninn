using Muninn.Library;
using Muninn.Media;

namespace Muninn.Tests;

/// <summary>Terminal job failures name an actionable, path-free reason and a stable code instead of the generic text.</summary>
public sealed class MediaJobFailureTests
{
    private static IOException Win32(int code, string message = @"The process cannot access the file 'E:\Clips\x.mkv'.") =>
        new(message, unchecked((int)(0x80070000 | (uint)code)));

    [Theory]
    [InlineData(0x20, "in-use")]
    [InlineData(0x21, "in-use")]
    [InlineData(0x70, "disk-full")]
    [InlineData(0x27, "disk-full")]
    [InlineData(0x02, "missing")]
    [InlineData(0x03, "missing")]
    [InlineData(0x15, "drive-unavailable")]
    [InlineData(0x05, "access-denied")]
    public void Windows_io_errors_map_to_specific_codes_without_echoing_paths(int code, string expected)
    {
        var failure = MediaJobFailure.From(Win32(code), "commit");
        Assert.Equal(expected, failure.Code);
        Assert.Equal("commit", failure.Phase);
        Assert.DoesNotContain(":\\", failure.Message);
        Assert.NotEqual(MediaJobFailure.Generic, failure.Message);
    }

    [Fact]
    public void Muninn_guard_messages_are_shown_but_foreign_text_is_not()
    {
        Assert.Equal(("storage-guard", "Replay storage has an unresolved transaction."),
            Pick(MediaJobFailure.From(new IOException("Replay storage has an unresolved transaction."), "commit")));
        Assert.Equal("unexpected", MediaJobFailure.From(new IOException(@"Bad thing at C:\secret"), "produce").Code);
        Assert.Equal(MediaJobFailure.Generic, MediaJobFailure.From(new FormatException("x"), "produce").Message);
        Assert.Equal("access-denied", MediaJobFailure.From(new UnauthorizedAccessException(@"Access to 'E:\a' denied"), "commit").Code);
        Assert.Equal(("conflict", "The clip changed."), Pick(MediaJobFailure.From(new LibraryConflictException("The clip changed."), "commit")));
        Assert.Equal(("refused", "Nope."), Pick(MediaJobFailure.From(new ExportException("Nope."), "sources")));
    }

    private static (string, string) Pick(MediaJobFailure f) => (f.Code, f.Message);

    [Theory]
    [InlineData("release", (int)MediaJobState.Completed)]
    [InlineData("cancel", (int)MediaJobState.Cancelled)]
    [InlineData("replace", (int)MediaJobState.Failed)]
    [InlineData("busy", (int)MediaJobState.Failed)]
    public async Task Busy_source_retries_before_production_and_rechecks_identity(string action, int expected)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mkv");
        File.WriteAllBytes(path, [1, 2, 3]);
        var jobs = new MediaJobs(new MediaOwnership(), () => 1);
        int calls = 0;
        try
        {
            var original = MediaSource.Capture(path);
            using var writer = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var (id, completion) = jobs.Submit(new MediaJobRequest("Busy source", false, [original], Path.ChangeExtension(path, ".mp4"),
                (_, _) => { calls++; return Task.FromResult(""); }) { PublishesOutput = false });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!completion.IsCompleted && jobs.Snapshot().Single().State != MediaJobState.Retrying)
                await Task.Delay(10, timeout.Token);
            Assert.Equal(MediaJobState.Retrying, jobs.Snapshot().Single().State);
            if (action == "cancel") jobs.Cancel(id);
            if (action == "replace") writer.SetLength(12);
            if (action is "replace" or "release") writer.Dispose();
            var view = await completion.WaitAsync(timeout.Token);
            Assert.Equal((MediaJobState)expected, view.State);
            Assert.Equal(action == "release" ? 1 : 0, calls);
            if (action == "busy") Assert.Equal("in-use", view.FailureCode);
            if (action == "replace") Assert.Equal("refused", view.FailureCode);
        }
        finally
        {
            await jobs.StopAsync();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_busy_stage_can_retry_but_a_guard_must_stop_immediately()
    {
        using var hardware = new SemaphoreSlim(1);
        var context = new MediaJobContext((_, _) => { }, hardware);
        int calls = 0;
        Assert.Equal(3, await context.RetryBusyFileAsync(attempt =>
        {
            calls++;
            return attempt < 3 ? throw Win32(0x21) : Task.FromResult(attempt);
        }, default));
        Assert.Equal(3, calls);
        await Assert.ThrowsAsync<IOException>(() => context.RetryBusyFileAsync<int>(_ =>
        {
            calls++;
            throw Win32(0x70);
        }, default));
        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task Failed_job_view_carries_code_phase_and_specific_message()
    {
        var jobs = new MediaJobs(MediaOwnership.Current, () => 1);
        try
        {
            var (_, completion) = jobs.Submit(new MediaJobRequest("Remux fixture", false, [], Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mp4"),
                (_, _) => throw Win32(0x20)) { ActivityName = "Remuxing clip", AllowRetry = false, PublishesOutput = false });
            var view = await completion.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(MediaJobState.Failed, view.State);
            Assert.Equal("in-use", view.FailureCode);
            Assert.Equal("produce", view.FailedPhase);
            Assert.StartsWith("Another program is using the clip", view.Message);
        }
        finally { await jobs.StopAsync(); }
    }
}
