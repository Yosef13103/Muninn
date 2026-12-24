using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Muninn.Recording;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed class DiagnosticSessionTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task Resource_sampling_is_opt_in_for_each_session_and_exported_with_the_bundle()
    {
        var scratch = Directory.CreateTempSubdirectory("health-budget-");
        try
        {
            await using var session = new DiagnosticSession(() => Task.FromResult<object>(new { }), () => null);
            foreach (bool enabled in new[] { false, true, false })
            {
                if (enabled) session.Start(includeResources: true);
                else session.Start();
                session.Start(includeResources: !enabled);
                Assert.Equal(enabled, session.ResourceSampling);
                await session.StopAsync();
                string path = Path.Combine(scratch.FullName, $"{session.SessionId}.zip");
                await session.ExportAsync(path);
                using var summary = JsonDocument.Parse(ReadBundle(path)["summary.json"]);
                Assert.Equal(enabled, summary.RootElement.GetProperty("resourceSampling").GetBoolean());
            }
        }
        finally { scratch.Delete(true); }
    }

    [Fact]
    public async Task Auto_history_is_per_profile_starts_light_and_preserves_a_stopped_session()
    {
        var folder = Directory.CreateTempSubdirectory("diagnostic-start-");
        bool saveDisabled = AppSettings.SaveDisabled;
        try
        {
            AppSettings.SaveDisabled = false;
            string file = Path.Combine(folder.FullName, "settings.json");
            var settings = AppSettings.Load(file);
            await using var history = new DiagnosticSession(() => Task.FromResult<object>(new { }), () => null);
            history.StartIfRequested(settings);
            Assert.False(history.HasHistory);
            Assert.False(settings.AutoStartDiagnosticHistory);
            Assert.True(settings.TrySave(autoStartDiagnosticHistory: true));
            settings = AppSettings.Load(file);
            Assert.True(settings.AutoStartDiagnosticHistory);
            Assert.False(AppSettings.Load(Path.Combine(folder.FullName, "other.json")).AutoStartDiagnosticHistory);
            history.StartIfRequested(settings);
            Assert.True(history.Active);
            Assert.False(history.ResourceSampling);
            Guid id = history.SessionId;
            await history.StopAsync();
            history.StartIfRequested(settings);
            Assert.False(history.Active);
            Assert.Equal(id, history.SessionId);
            Assert.True(settings.TrySave(autoStartDiagnosticHistory: false));
            Assert.False(AppSettings.Load(file).AutoStartDiagnosticHistory);
        }
        finally
        {
            AppSettings.SaveDisabled = saveDisabled;
            folder.Delete(true);
        }
    }

    private sealed class Clock : TimeProvider
    {
        private long ticks;
        internal readonly List<ClockTimer> Timers = [];
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ClockTimer(this, callback, state); timer.Change(dueTime, period);
            lock (Timers) Timers.Add(timer);
            return timer;
        }
        internal void Advance(TimeSpan amount, bool fire = true)
        {
            Interlocked.Add(ref ticks, amount.Ticks);
            ClockTimer[] timers; lock (Timers) timers = Timers.ToArray();
            if (fire) foreach (var timer in timers) timer.Fire();
        }
        internal sealed class ClockTimer(Clock clock, TimerCallback callback, object? state) : ITimer
        {
            private long next, period;
            private bool disposed;
            public bool Change(TimeSpan dueTime, TimeSpan interval)
            { next = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.GetTimestamp() + dueTime.Ticks; period = interval.Ticks; return !disposed; }
            internal void Fire()
            {
                if (disposed || clock.GetTimestamp() < next) return;
                next = period > 0 ? clock.GetTimestamp() + period : long.MaxValue; callback(state);
            }
            public void Dispose() { disposed = true; lock (clock.Timers) clock.Timers.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private static async Task Until(Func<bool> ready)
    {
        var wait = Stopwatch.StartNew();
        while (!ready()) { Assert.True(wait.Elapsed < TimeSpan.FromSeconds(10), "Diagnostic worker did not settle"); await Task.Delay(1); }
    }

    private static Dictionary<string, string> ReadBundle(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.ToDictionary(e => e.FullName, e => { using var reader = new StreamReader(e.Open()); return reader.ReadToEnd(); });
    }

    [Fact]
    public async Task Failed_history_start_releases_detailed_logging()
    {
        await using var session = new DiagnosticSession(() => Task.FromResult<object>(0));
        bool prior = Log.Enabled;
        try
        {
            Log.SetEnabled(false);
            Assert.Throws<ArgumentOutOfRangeException>(() => session.Start(7));
            Assert.False(Log.Enabled);
        }
        finally { Log.SetEnabled(prior); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Overlapping_history_sessions_preserve_the_latest_independent_opt_in(bool keepManual)
    {
        bool prior = Log.IndependentlyEnabled;
        await using var first = new DiagnosticSession(() => Task.FromResult<object>(0));
        await using var second = new DiagnosticSession(() => Task.FromResult<object>(0));
        try
        {
            Log.SetEnabled(false);
            first.Start(); first.Start(); second.Start();
            Log.SetEnabled(true);
            if (!keepManual) Log.SetEnabled(false);
            await first.StopAsync();
            Assert.True(Log.Enabled);
            Assert.Equal(keepManual, Log.IndependentlyEnabled);
            await second.DisposeAsync();
            Assert.Throws<ObjectDisposedException>(() => second.Start());
            Assert.Equal(keepManual, Log.Enabled);
        }
        finally { await first.StopAsync(); await second.StopAsync(); Log.SetEnabled(prior); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task History_releases_only_its_logging_after_the_final_sample(bool independentlyEnabled)
    {
        var scratch = Directory.CreateTempSubdirectory("qc-history-owner-");
        var clock = new Clock();
        int samples = 0;
        await using var session = new DiagnosticSession(() =>
        {
            if (++samples == 2) Log.Event(DiagnosticCategory.General, "Synthetic final sample");
            return Task.FromResult<object>(samples);
        }, time: clock);
        bool prior = Log.Enabled;
        try
        {
            Log.SetEnabled(independentlyEnabled);
            session.Start(64);
            await Until(() => { lock (clock.Timers) return clock.Timers.Count == 1; });
            await session.StopAsync();
            Assert.Equal(independentlyEnabled, Log.Enabled);
            Guid retained = session.SessionId;
            Assert.Throws<ArgumentOutOfRangeException>(() => session.Start(7));
            Assert.Equal(retained, session.SessionId);
            Assert.Equal(independentlyEnabled, Log.Enabled);
            Log.Event(DiagnosticCategory.General, "Synthetic after stop");
            DiagnosticCursor cursor = default;
            var batch = Log.Read(ref cursor);
            if (independentlyEnabled) Assert.Contains(batch!.Entries, e => e.Message == "Synthetic after stop");
            else Assert.Null(batch);
            string path = Path.Combine(scratch.FullName, "retained.zip");
            await session.ExportAsync(path);
            var bundle = ReadBundle(path);
            Assert.Contains("Synthetic final sample", bundle["events.jsonl"]);
            Assert.DoesNotContain("Synthetic after stop", bundle["events.jsonl"]);
            Assert.Contains("\"purpose\":\"final\"", bundle["recording-audio-resources.jsonl"]);
        }
        finally { await session.StopAsync(); Log.SetEnabled(prior); scratch.Delete(true); }
    }

    [Fact]
    public async Task Fake_clock_lifecycle_samples_without_a_view_stops_finally_and_restarts_cleanly()
    {
        var scratch = Directory.CreateTempSubdirectory("qc-history-");
        var clock = new Clock(); int reads = 0;
        await using var session = new DiagnosticSession(() => Task.FromResult<object>(new { status = "inactive", count = Interlocked.Increment(ref reads) }), () => null, clock);
        try
        {
            Assert.False(session.Active); Assert.False(session.HasHistory); Assert.Equal(0, reads);
            session.Start(); Guid first = session.SessionId;
            await Until(() => { lock (clock.Timers) return clock.Timers.Count == 1; });
            session.Start(); Assert.Equal(first, session.SessionId);
            clock.Advance(TimeSpan.FromSeconds(1)); await Until(() => Volatile.Read(ref reads) == 2);
            await session.StopAsync(); Assert.False(session.Active); Assert.Equal(3, reads);
            clock.Advance(TimeSpan.FromHours(2)); Assert.Equal(3, reads);
            string path = Path.Combine(scratch.FullName, "stopped.zip"); await session.ExportAsync(path);
            var contents = ReadBundle(path); Assert.Contains("\"purpose\":\"final\"", contents["recording-audio-resources.jsonl"]);
            Assert.Contains("\"active\":false", contents["summary.json"]); Assert.Equal(3, reads);
            using var summary = JsonDocument.Parse(contents["summary.json"]);
            Assert.True(Version.TryParse(summary.RootElement.GetProperty("fileVersion").GetString(), out _));
            Assert.Equal(typeof(DiagnosticSession).Assembly.ManifestModule.ModuleVersionId, summary.RootElement.GetProperty("buildModule").GetGuid());
            session.Start(); Assert.NotEqual(first, session.SessionId); await session.StopAsync();
            lock (clock.Timers) Assert.Empty(clock.Timers);
        }
        finally { await session.StopAsync(); scratch.Delete(true); }
    }

    [Fact]
    public async Task Default_retention_keeps_six_hours_of_one_second_samples_and_reports_eight_hour_expiry()
    {
        var scratch = Directory.CreateTempSubdirectory("qc-history-hours-"); var clock = new Clock();
        await using var session = new DiagnosticSession(() => Task.FromResult<object>(new { status = "available", fps = 59.9, encodedFrames = 42L }), () => null, clock);
        try
        {
            session.Start(); await Until(() => { lock (clock.Timers) return clock.Timers.Count == 1; });
            for (int i = 0; i < 6 * 3600; i++) { clock.Advance(TimeSpan.FromSeconds(1), false); await session.TakeSampleAsync("interval"); }
            string six = Path.Combine(scratch.FullName, "six.zip"); await session.ExportAsync(six);
            using (var summary = JsonDocument.Parse(ReadBundle(six)["summary.json"]))
            {
                Assert.True(summary.RootElement.GetProperty("samplesRetained").GetInt32() >= 21_600);
                Assert.Equal(0, summary.RootElement.GetProperty("samplesExpired").GetInt64());
            }
            clock.Advance(TimeSpan.FromHours(3), false); await session.TakeSampleAsync("interval"); await session.StopAsync();
            string nine = Path.Combine(scratch.FullName, "nine.zip"); await session.ExportAsync(nine);
            using var expired = JsonDocument.Parse(ReadBundle(nine)["summary.json"]);
            Assert.True(expired.RootElement.GetProperty("samplesExpired").GetInt64() > 0);
            Assert.NotEqual(JsonValueKind.Null, expired.RootElement.GetProperty("firstExpiredSample").ValueKind);
            Assert.True(expired.RootElement.GetProperty("gaps").GetInt64() > 0);
        }
        finally { await session.StopAsync(); scratch.Delete(true); }
    }

    [Fact]
    public async Task Events_expire_after_eight_hours_even_when_no_new_events_arrive()
    {
        var scratch = Directory.CreateTempSubdirectory("qc-history-quiet-"); var clock = new Clock(); bool emitted = false;
        await using var session = new DiagnosticSession(() => Task.FromResult<object>(new { status = "available" }), () =>
        {
            // Start() reads once to establish the session boundary; emit on the first sample read after it.
            if (emitted || clock.GetTimestamp() == 0) return null;
            emitted = true;
            return new DiagnosticSnapshot([new(clock.GetUtcNow(), DiagnosticCategory.Audio, DiagnosticSeverity.Information, "safe quiet fixture event", null)], 0);
        }, clock);
        try
        {
            session.Start(); await Until(() => { lock (clock.Timers) return clock.Timers.Count == 1; });
            clock.Advance(TimeSpan.FromSeconds(1), false); await session.TakeSampleAsync("interval");
            clock.Advance(TimeSpan.FromHours(7), false); await session.TakeSampleAsync("interval");
            string seven = Path.Combine(scratch.FullName, "seven.zip"); await session.ExportAsync(seven);
            using (var kept = JsonDocument.Parse(ReadBundle(seven)["summary.json"]))
                Assert.Equal(1, kept.RootElement.GetProperty("eventsRetained").GetInt32());
            clock.Advance(TimeSpan.FromHours(2), false); await session.TakeSampleAsync("interval"); await session.StopAsync();
            string nine = Path.Combine(scratch.FullName, "nine.zip"); await session.ExportAsync(nine);
            var bundle = ReadBundle(nine); using var summary = JsonDocument.Parse(bundle["summary.json"]);
            Assert.Equal(0, summary.RootElement.GetProperty("eventsRetained").GetInt32());
            Assert.Equal(1, summary.RootElement.GetProperty("eventsExpired").GetInt64());
            Assert.NotEqual(JsonValueKind.Null, summary.RootElement.GetProperty("firstExpiredEvent").ValueKind);
            Assert.DoesNotContain("safe quiet fixture event", bundle["events.jsonl"]);
        }
        finally { await session.StopAsync(); scratch.Delete(true); }
    }

    [Fact]
    public async Task Count_byte_event_drop_boundaries_and_busy_unavailable_are_exported_unfiltered()
    {
        var scratch = Directory.CreateTempSubdirectory("qc-history-bounds-"); var clock = new Clock();
        using var buffer = new DiagnosticBuffer(3); buffer.SetEnabled(true); DiagnosticCursor cursor = default;
        int reads = 0;
        await using var session = new DiagnosticSession(() => Task.FromResult<object>(new { status = ++reads % 2 == 0 ? "busy" : "unavailable" }),
            () => buffer.Read(ref cursor, true), clock, sampleCapacity: 3, eventCapacity: 2, byteCapacity: 4096);
        try
        {
            session.Start(); await Until(() => { lock (clock.Timers) return clock.Timers.Count == 1; });
            for (int i = 0; i < 10; i++) buffer.Publish(DiagnosticCategory.Audio, DiagnosticSeverity.Information, "safe fixture audio event");
            for (int i = 0; i < 5; i++) { clock.Advance(TimeSpan.FromSeconds(1), false); await session.TakeSampleAsync("interval"); }
            await session.StopAsync(); string path = Path.Combine(scratch.FullName, "bounds.zip"); await session.ExportAsync(path);
            var bundle = ReadBundle(path); using var summary = JsonDocument.Parse(bundle["summary.json"]);
            Assert.Equal(3, summary.RootElement.GetProperty("samplesRetained").GetInt32());
            Assert.Equal(2, summary.RootElement.GetProperty("eventsRetained").GetInt32());
            Assert.Equal(7, summary.RootElement.GetProperty("upstreamDropped").GetInt64());
            Assert.True(summary.RootElement.GetProperty("eventsExpired").GetInt64() >= 1);
            Assert.True(summary.RootElement.GetProperty("retainedUtf8Bytes").GetInt32() <= 4096);
            Assert.Contains("busy", bundle["recording-audio-resources.jsonl"]); Assert.Contains("unavailable", bundle["recording-audio-resources.jsonl"]);
            Assert.Contains("safe fixture audio event", bundle["events.jsonl"]);
        }
        finally { await session.StopAsync(); scratch.Delete(true); }
    }

    [Fact]
    public async Task Oversize_samples_are_counted_and_event_pressure_cannot_evict_recorder_history()
    {
        var scratch = Directory.CreateTempSubdirectory("qc-history-bytes-"); var clock = new Clock(); bool huge = false;
        using var buffer = new DiagnosticBuffer(200); buffer.SetEnabled(true); DiagnosticCursor cursor = default;
        await using var session = new DiagnosticSession(() => Task.FromResult<object>(new { payload = new string('x', huge ? 4096 : 64) }),
            () => buffer.Read(ref cursor, true), clock, sampleCapacity: 100, eventCapacity: 100, byteCapacity: 4096);
        try
        {
            session.Start(); await Until(() => { lock (clock.Timers) return clock.Timers.Count == 1; });
            for (int i = 0; i < 100; i++) buffer.Publish(DiagnosticCategory.Editor, DiagnosticSeverity.Information, new string('e', 120));
            clock.Advance(TimeSpan.FromSeconds(1), false); await session.TakeSampleAsync("interval");
            huge = true; await session.TakeSampleAsync("oversize-fixture"); await session.StopAsync();
            string path = Path.Combine(scratch.FullName, "bytes.zip"); await session.ExportAsync(path);
            using var summary = JsonDocument.Parse(ReadBundle(path)["summary.json"]);
            Assert.Equal(2, summary.RootElement.GetProperty("samplesRetained").GetInt32());
            Assert.Equal(2, summary.RootElement.GetProperty("samplesExpired").GetInt64());
            Assert.True(summary.RootElement.GetProperty("eventsExpired").GetInt64() > 0);
        }
        finally { await session.StopAsync(); scratch.Delete(true); }
    }

    [Fact]
    public async Task Export_is_atomic_refuses_existing_files_and_preserves_structured_save_and_overlap_ids()
    {
        var scratch = Directory.CreateTempSubdirectory("qc-history-export-"); var clock = new Clock();
        using var buffer = new DiagnosticBuffer(); buffer.SetEnabled(true); DiagnosticCursor cursor = default; Guid saveId = Guid.NewGuid();
        await using var session = new DiagnosticSession(() => Task.FromResult<object>(new { status = "inactive" }), () => buffer.Read(ref cursor, true), clock);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.ExportAsync(Path.Combine(scratch.FullName, "none.zip")));
            session.Start(); await Until(() => { lock (clock.Timers) return clock.Timers.Count == 1; });
            buffer.Publish(DiagnosticCategory.Capture, DiagnosticSeverity.Information, "diagnostic-save " + JsonSerializer.Serialize(new { saveId, stage = "timing", stagingFlushMs = 1200 }));
            buffer.Publish(DiagnosticCategory.Library, DiagnosticSeverity.Information, "diagnostic-overlap " + JsonSerializer.Serialize(new { saveId, reason = "source-epoch-mismatch" }));
            string path = Path.Combine(scratch.FullName, "bundle.zip"); await session.ExportAsync(path);
            var bundle = ReadBundle(path);
            Assert.Equal(new[] { "events.jsonl", "overlap.jsonl", "recording-audio-resources.jsonl", "recording-transitions.jsonl", "save.jsonl", "summary.json" }, bundle.Keys.Order().ToArray());
            using (var row = JsonDocument.Parse(bundle["save.jsonl"].Trim())) Assert.Equal(saveId, row.RootElement.GetProperty("data").GetProperty("saveId").GetGuid());
            Assert.Contains("source-epoch-mismatch", bundle["overlap.jsonl"]);
            byte[] original = File.ReadAllBytes(path);
            await Assert.ThrowsAsync<IOException>(() => session.ExportAsync(path)); Assert.Equal(original, File.ReadAllBytes(path));
            await Assert.ThrowsAsync<DirectoryNotFoundException>(() => session.ExportAsync(Path.Combine(scratch.FullName, "missing", "bundle.zip")));
            Assert.Empty(Directory.GetFiles(scratch.FullName, "*.partial"));
            await session.StopAsync(); await session.ExportAsync(Path.Combine(scratch.FullName, "after-stop.zip"));
        }
        finally { await session.StopAsync(); scratch.Delete(true); }
    }

    [Fact]
    public async Task Stop_and_export_serialize_with_inflight_sampling_and_reject_competing_export_or_restart()
    {
        var scratch = Directory.CreateTempSubdirectory("qc-history-concurrency-");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0, inFlight = 0, maximum = 0;
        await using var session = new DiagnosticSession(async () =>
        {
            maximum = Math.Max(maximum, Interlocked.Increment(ref inFlight));
            try
            {
                if (Interlocked.Increment(ref reads) == 1) { entered.SetResult(); await release.Task; }
                return new { status = "inactive" };
            }
            finally { Interlocked.Decrement(ref inFlight); }
        }, () => null);
        try
        {
            session.Start(); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var export = session.ExportAsync(Path.Combine(scratch.FullName, "snapshot.zip"));
            Assert.Throws<InvalidOperationException>(() => { _ = session.ExportAsync(Path.Combine(scratch.FullName, "second.zip")); });
            Assert.Throws<InvalidOperationException>(() => session.Start());
            var stop = session.StopAsync(); Assert.False(stop.IsCompleted);
            release.SetResult(); await Task.WhenAll(export, stop).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, maximum); Assert.False(session.Active); Assert.True(session.HasHistory);
            Assert.False(File.Exists(Path.Combine(scratch.FullName, "second.zip")));
            Assert.NotEmpty(ReadBundle(Path.Combine(scratch.FullName, "snapshot.zip"))["recording-audio-resources.jsonl"]);
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.TakeSampleAsync("after-stop"));
        }
        finally { release.TrySetResult(); await session.StopAsync(); scratch.Delete(true); }
    }

    [Fact]
    public async Task Sampling_and_event_read_errors_use_numeric_codes_without_exception_text_and_disposal_is_final()
    {
        var scratch = Directory.CreateTempSubdirectory("qc-history-errors-"); var clock = new Clock();
        var session = new DiagnosticSession(() => throw new IOException("SECRET private endpoint C:\\owner\\media"),
            () => throw new IOException("SECRET event reader"), clock);
        try
        {
            session.Start(); await Until(() => { lock (clock.Timers) return clock.Timers.Count == 1; });
            await session.DisposeAsync(); Assert.False(session.Active); Assert.Throws<ObjectDisposedException>(() => session.Start());
            string path = Path.Combine(scratch.FullName, "errors.zip"); await session.ExportAsync(path);
            var bundle = ReadBundle(path); Assert.DoesNotContain("SECRET", string.Join("", bundle.Values));
            Assert.Contains("unavailable", bundle["recording-audio-resources.jsonl"]);
            using var summary = JsonDocument.Parse(bundle["summary.json"]); Assert.True(summary.RootElement.GetProperty("eventReadFailures").GetInt64() > 0);
        }
        finally { await session.DisposeAsync(); scratch.Delete(true); }
    }

    [Fact]
    public void Safe_recorder_projection_excludes_private_state_and_preserves_actual_numeric_counters()
    {
        var state = new RecorderState(true, "SECRET error", "SECRET window name", ["SECRET app"], ["SECRET music"]) { ReadyEpoch = 4 };
        var snapshot = new RecorderDiagnosticsSnapshot(false, true, true, true, state, "h264_nvenc",
            new CaptureEngine.Stats { Running = 1, Fps = 59, BufferBytes = 1234, DroppedFrames = 7 },
            "OBS game capture | 60 fps target", "Replay save: disk flush 900 ms", "SECRET private path")
        { GraphGeneration = 3, RecordingSession = Guid.NewGuid(), Position = new() { Session = 12, Source = 8, Sequence = 32 },
            Audio = [CaptureEngine.ToEndpointStatus(new() { TrackIndex = 1, PacketCount = 91, TimestampFallbacks = 2,
                SelectedId = "SECRET selected endpoint", ResolvedId = "SECRET resolved endpoint", DefaultCaptureId = "SECRET default endpoint",
                LastPeak = -1, MaxPeak = -1, LastRms = -1, MaxRms = -1 })] };
        string json = JsonSerializer.Serialize(DiagnosticSession.RecordingData(snapshot, new { status = "unavailable" }), new JsonSerializerOptions { IncludeFields = true });
        Assert.DoesNotContain("SECRET", json); Assert.Contains("\"DroppedFrames\":7", json); Assert.Contains("\"Sequence\":32", json);
        Assert.Contains("\"GraphGeneration\":3", json); Assert.Contains("disk flush 900 ms", json);
        Assert.Contains("\"PacketCount\":91", json); Assert.Contains("\"TimestampFallbacks\":2", json);
        Assert.Contains("\"MaxPacketPeak\":null", json);
        var paused = state with { ReadyEpoch = null, AwaitingFrames = true, RetainedWindowEpoch = 4 };
        using var pause = JsonDocument.Parse(JsonSerializer.Serialize(DiagnosticSession.RecordingData(snapshot with { State = paused }, new { })));
        Assert.True(pause.RootElement.GetProperty("awaitingFrames").GetBoolean());
        Assert.Equal(4, pause.RootElement.GetProperty("retainedWindowEpoch").GetInt64());
        Assert.Equal(JsonValueKind.Null, pause.RootElement.GetProperty("epoch").ValueKind);
        Assert.DoesNotContain("SECRET", pause.RootElement.GetRawText());
        bool prior = Log.Enabled;
        try
        {
            Log.SetEnabled(true);
            Log.Structured(DiagnosticCategory.Capture, "recording-transition", new { stage = "owned-fixture-projection",
                recording = DiagnosticSession.RecordingData(snapshot, new { status = "not-sampled" }) });
            DiagnosticCursor cursor = default;
            string message = Log.Read(ref cursor)!.Entries.Last(e => e.Message.StartsWith("diagnostic-recording-transition ")).Message;
            using var row = JsonDocument.Parse(message["diagnostic-recording-transition ".Length..]);
            Assert.Equal(7, row.RootElement.GetProperty("recording").GetProperty("Stats").GetProperty("DroppedFrames").GetInt64());
            Assert.DoesNotContain("SECRET", message);
        }
        finally { Log.SetEnabled(prior); }
        Assert.False(NativeUi.NativeWindow.LiveRecorderAllowed); Assert.True(AppSettings.SaveDisabled);
    }

    [Fact]
    public async Task Cancelled_SQL_library_work_reports_purpose_queue_and_execution_without_private_exception_text()
    {
        var scratch = Directory.CreateTempSubdirectory("qc-history-sql-");
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        using var token = new CancellationTokenSource(); bool prior = Log.Enabled; Log.SetEnabled(true);
        try
        {
            string media = scratch.CreateSubdirectory("clips").FullName;
            File.WriteAllBytes(Path.Combine(media, "fixture.mp4"), new byte[32]);
            var index = new Library.LibraryIndex(Path.Combine(scratch.FullName, "index.sqlite3"), readHeader: _ =>
            { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); return new Gallery.ClipHeader(1, DateTimeOffset.UnixEpoch); });
            var roots = await index.RegisterRootAsync(media);
            var reconcile = index.ReconcileAsync(roots, cancellationToken: token.Token);
            await Until(() => entered.IsSet); token.Cancel(); release.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reconcile);
            DiagnosticCursor cursor = default; var events = Log.Read(ref cursor)!.Entries;
            Assert.Contains(events, row => row.Message.StartsWith("diagnostic-operation ") && row.Message.Contains("ReconcileAsync") && row.Message.Contains("queueMs"));
            Assert.Contains(events, row => row.Message.StartsWith("diagnostic-operation ") && row.Message.Contains("caller-token-cancelled") && row.Message.Contains("executionMs"));
        }
        finally { release.Set(); Log.SetEnabled(prior); scratch.Delete(true); }
    }

    [Fact]
    public async Task Real_owned_process_resource_samples_export_without_capture_and_report_sampling_overhead()
    {
        var scratch = Directory.CreateTempSubdirectory("qc-history-owned-"); var clock = new Clock();
        using var process = Process.GetCurrentProcess(); using var resource = new LiveResourceSampler();
        var durations = new List<double>();
        var before = DiagnosticProcessIo.Read(process); Assert.NotNull(before);
        await using var session = new DiagnosticSession(() =>
        {
            long started = Stopwatch.GetTimestamp();
            var owned = resource.Read();
            object data = new { process = ProcessMemorySample.Capture(), io = DiagnosticProcessIo.Read(process),
                owned.CpuPercent, owned.GpuPercent, owned.PrivateBytes };
            durations.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return Task.FromResult(data);
        }, () => null, clock);
        try
        {
            bool running = Recorder.Instance.State.Running;
            session.Start(); await Until(() => { lock (clock.Timers) return clock.Timers.Count == 1; });
            for (int i = 0; i < 3; i++) { clock.Advance(TimeSpan.FromSeconds(1), false); await session.TakeSampleAsync("owned-resource"); }
            await session.StopAsync(); Assert.Equal(running, Recorder.Instance.State.Running); Assert.False(running);
            string path = Path.Combine(scratch.FullName, "owned.zip"); await session.ExportAsync(path);
            var bundle = ReadBundle(path); Assert.Contains("WriteTransferBytes", bundle["recording-audio-resources.jsonl"]);
            var overhead = new { samples = durations.Count, minMs = durations.Min(), meanMs = durations.Average(), maxMs = durations.Max(),
                limitation = "Owned testhost resource probes only, including first GPU counter initialization. Not gameplay or complete sampler overhead." };
            output.WriteLine(JsonSerializer.Serialize(overhead));
            if (Environment.GetEnvironmentVariable("MUNINN_DIAGNOSTIC_TEST_EVIDENCE") is { Length: > 0 } evidence)
            {
                Assert.True(Directory.Exists(evidence));
                File.Copy(path, Path.Combine(evidence, "owned-process-resource-bundle.zip"), overwrite: false);
                using var report = new StreamWriter(new FileStream(Path.Combine(evidence, "resource-probe-overhead.json"), FileMode.CreateNew));
                report.Write(JsonSerializer.Serialize(overhead));
            }
            foreach (string line in bundle["recording-audio-resources.jsonl"].Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                using var row = JsonDocument.Parse(line);
                Assert.True(row.RootElement.GetProperty("sampleDurationMs").GetDouble() >= 0);
                Assert.True(row.RootElement.GetProperty("data").GetProperty("process").GetProperty("WorkingSetBytes").GetInt64() > 0);
            }
        }
        finally { await session.StopAsync(); scratch.Delete(true); }
    }
}
