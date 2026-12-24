using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Muninn.Recording;

namespace Muninn;

/// <summary>Explicit, local opt-in history. No capture activation or persistent settings.</summary>
internal sealed class DiagnosticSession : IAsyncDisposable
{
    internal static readonly DiagnosticSession Current = new();
    private readonly object gate = new();
    private readonly SemaphoreSlim sampling = new(1, 1);
    private sealed record Row(DateTimeOffset Utc, long Sequence, byte[] Utf8);
    private readonly Queue<Row> samples = new(), events = new();
    private readonly Func<Task<object>> sample;
    private readonly Func<DiagnosticSnapshot?> readEvents;
    private readonly TimeProvider clock;
    private readonly int sampleLimit, eventLimit;
    private int byteLimit;
    private CancellationTokenSource? stop;
    private Task worker = Task.CompletedTask;
    private int sampleBytes, eventBytes;
    private long samplesExpired, eventsExpired, upstreamDropped, sequence;
    private Guid session;
    private DateTimeOffset started, stopped;
    private bool active;
    private LiveResourceSampler? resources;
    private CaptureHealthSampler health;
    private bool resourceSampling;
    private DiagnosticCursor cursor;
    private DateTimeOffset? firstExpiredSample, lastExpiredSample, firstExpiredEvent, lastExpiredEvent;
    private long? previousSampleTick;
    private long gaps, eventReadFailures;
    private double longestGapSeconds;
    private object? configuration;
    private int exporting;
    private bool disposed;
    private readonly bool live;
    private readonly bool usesSharedLog;
    private static readonly TimeSpan Retention = TimeSpan.FromHours(8);
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    internal DiagnosticSession(Func<Task<object>>? sampler = null, Func<DiagnosticSnapshot?>? eventReader = null,
        TimeProvider? time = null, int sampleCapacity = 28_800, int eventCapacity = 65_536, int byteCapacity = 128 * 1024 * 1024)
    {
        if (sampleCapacity < 1 || eventCapacity < 1 || byteCapacity < 1024) throw new ArgumentOutOfRangeException();
        sample = sampler ?? ReadLiveAsync;
        live = sampler == null;
        usesSharedLog = eventReader == null;
        readEvents = eventReader ?? (() => Log.ReadIncremental(ref cursor));
        clock = time ?? TimeProvider.System;
        sampleLimit = sampleCapacity; eventLimit = eventCapacity; byteLimit = byteCapacity;
    }

    internal bool Active { get { lock (gate) return active; } }
    internal bool HasHistory { get { lock (gate) return session != Guid.Empty; } }
    internal Guid SessionId { get { lock (gate) return session; } }

    internal bool ResourceSampling { get { lock (gate) return resourceSampling; } }

    // The host calls this once, only after admitting recorder commands.
    // Detailed timing and resource counters require independent opt-ins.
    internal void StartIfRequested(AppSettings settings)
    {
        if (!settings.AutoStartDiagnosticHistory || settings.LoadFailed || HasHistory) return;
        Start(budgetMiB: 64, includeResources: false);
    }

    internal void Start(int? budgetMiB = null, bool includeResources = false)
    {
        if (budgetMiB is not (null or 64 or 128 or 256)) throw new ArgumentOutOfRangeException(nameof(budgetMiB));
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (Volatile.Read(ref exporting) != 0) throw new InvalidOperationException("A diagnostic export is in progress.");
            if (active) return;
            if (!worker.IsCompleted) throw new InvalidOperationException("The previous diagnostic session is still stopping.");
            var newConfiguration = live ? ReadConfiguration() : null;
            var now = clock.GetUtcNow();
            var logging = usesSharedLog ? Log.AcquireHistoryLogging() : null;
            try
            {
                if (budgetMiB is int budget) byteLimit = budget * 1024 * 1024;
                samples.Clear(); events.Clear(); sampleBytes = eventBytes = 0;
                samplesExpired = eventsExpired = upstreamDropped = sequence = 0;
                firstExpiredSample = lastExpiredSample = firstExpiredEvent = lastExpiredEvent = null;
                previousSampleTick = null;
                health = default;
                resourceSampling = includeResources;
                gaps = eventReadFailures = 0; longestGapSeconds = 0;
                cursor = default;
                configuration = newConfiguration;
                // Establish the event boundary before the first asynchronous recorder read.
                // Do not mix earlier detailed logging into a newly opted-in session.
                try { _ = readEvents(); }
                catch (Exception) { eventReadFailures++; }
                session = Guid.NewGuid(); started = now; stopped = default;
                stop?.Dispose(); stop = new(); active = true;
                var token = stop.Token;
                worker = Task.Run(() => RunAsync(token, logging));
            }
            catch
            {
                active = false;
                logging?.Dispose();
                throw;
            }
        }
    }

    internal async Task StopAsync()
    {
        Task pending;
        lock (gate) { stop?.Cancel(); pending = worker; }
        await pending.ConfigureAwait(false);
    }

    internal void RequestStop() { lock (gate) stop?.Cancel(); }

    public async ValueTask DisposeAsync()
    {
        lock (gate) disposed = true;
        await StopAsync().ConfigureAwait(false);
    }

    private async Task RunAsync(CancellationToken token, IDisposable? logging)
    {
        try
        {
            await TakeSampleAsync("start").ConfigureAwait(false);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                await TakeSampleAsync("interval").ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            // Export may be waiting for this sample. Publish stopped state before it can sample again.
            await sampling.WaitAsync().ConfigureAwait(false);
            try { await TakeSampleCoreAsync("final").ConfigureAwait(false); }
            finally
            {
                try
                {
                    logging?.Dispose();
                    resources?.Dispose(); resources = null;
                    lock (gate) { active = false; stop?.Dispose(); stop = null; stopped = clock.GetUtcNow(); }
                }
                finally { sampling.Release(); }
            }
        }
    }

    internal async Task TakeSampleAsync(string purpose)
    {
        await sampling.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (gate) if (!active) throw new InvalidOperationException("The diagnostic session is not sampling.");
            await TakeSampleCoreAsync(purpose).ConfigureAwait(false);
        }
        finally { sampling.Release(); }
    }

    private async Task TakeSampleCoreAsync(string purpose)
    {
        var utc = clock.GetUtcNow();
        long tick = clock.GetTimestamp();
        object value;
        try { value = await sample().ConfigureAwait(false); }
        catch (Exception ex) { health = default; value = new { status = "unavailable", code = ex.HResult }; }
        DiagnosticSnapshot? batch = null;
        bool eventReadSucceeded = true;
        try { batch = readEvents(); }
        catch (Exception) { eventReadSucceeded = false; Interlocked.Increment(ref eventReadFailures); /* A sample remains useful when event history is unavailable. */ }
        lock (gate)
        {
            double? intervalSeconds = previousSampleTick is {} previous ? clock.GetElapsedTime(previous, tick).TotalSeconds : null;
            if (intervalSeconds > 1.5) { gaps++; longestGapSeconds = Math.Max(longestGapSeconds, intervalSeconds.Value); }
            previousSampleTick = tick;
            byte[] row;
            try { row = JsonSerializer.SerializeToUtf8Bytes(new { session, sequence = ++sequence, utc, purpose,
                intervalSeconds, monotonicTimestamp = tick, sampleDurationMs = clock.GetElapsedTime(tick).TotalMilliseconds,
                eventReadSucceeded, detailedLoggingEnabled = Log.Enabled, data = value }, Json); }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            { row = JsonSerializer.SerializeToUtf8Bytes(new { session, sequence, utc, purpose, status = "serialization-unavailable", code = ex.HResult }); }
            Add(samples, utc, sequence, row, true);
            if (batch != null)
            {
                upstreamDropped += batch.Dropped;
                foreach (var entry in batch.Entries)
                    Add(events, entry.Utc, 0, JsonSerializer.SerializeToUtf8Bytes(new { session, entry.Utc, category = entry.Category.ToString(),
                        severity = entry.Severity.ToString(), entry.Message, entry.Code, data = StructuredData(entry.Message) }), false);
            }
            // Quiet periods add no events, so age out the event history on every sample as well.
            ExpireOld(events, false);
        }
    }

    private static JsonElement? StructuredData(string message)
    {
        if (!message.StartsWith("diagnostic-", StringComparison.Ordinal)) return null;
        int first = message.IndexOf(' ');
        if (first < 0) return null;
        try { using var json = JsonDocument.Parse(message[(first + 1)..]); return json.RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    private void Add(Queue<Row> queue, DateTimeOffset utc, long number, byte[] row, bool isSample)
    {
        // Reserve 75% for recorder/resource samples; bursts of gallery events cannot evict them.
        int budget = isSample ? byteLimit * 3 / 4 : byteLimit / 4;
        if (row.Length > budget) { Expired(new(utc, number, row), isSample); return; }
        while (queue.Count >= (isSample ? sampleLimit : eventLimit)) Remove(queue, isSample);
        ExpireOld(queue, isSample);
        while (queue.Count > 0 && (isSample ? sampleBytes : eventBytes) + row.Length > budget) Remove(queue, isSample);
        queue.Enqueue(new(utc, number, row));
        if (isSample) sampleBytes += row.Length; else eventBytes += row.Length;
    }

    private void ExpireOld(Queue<Row> queue, bool isSample)
    {
        var now = clock.GetUtcNow();
        while (queue.Count > 0 && now - queue.Peek().Utc > Retention) Remove(queue, isSample);
    }

    private void Remove(Queue<Row> queue, bool isSample)
    {
        var row = queue.Dequeue();
        if (isSample) sampleBytes -= row.Utf8.Length; else eventBytes -= row.Utf8.Length;
        Expired(row, isSample);
    }

    private void Expired(Row row, bool isSample)
    {
        if (isSample)
        {
            samplesExpired++;
            if (firstExpiredSample == null || row.Utc < firstExpiredSample) firstExpiredSample = row.Utc;
            if (lastExpiredSample == null || row.Utc > lastExpiredSample) lastExpiredSample = row.Utc;
        }
        else
        {
            eventsExpired++;
            if (firstExpiredEvent == null || row.Utc < firstExpiredEvent) firstExpiredEvent = row.Utc;
            if (lastExpiredEvent == null || row.Utc > lastExpiredEvent) lastExpiredEvent = row.Utc;
        }
    }

    internal Task ExportAsync(string path)
    {
        Guid expected;
        lock (gate)
        {
            expected = session;
            if (Interlocked.CompareExchange(ref exporting, 1, 0) != 0)
                throw new InvalidOperationException("A diagnostic export is already in progress.");
        }
        return Task.Run(async () =>
        {
            try
            {
                var snapshot = await FreezeSnapshotAsync(expected).ConfigureAwait(false);
                WriteArchive(path, snapshot.Recording, snapshot.Events, snapshot.Summary);
            }
            finally { Volatile.Write(ref exporting, 0); }
        });
    }

    private async Task<(Row[] Recording, Row[] Events, string Summary)> FreezeSnapshotAsync(Guid expected)
    {
        await sampling.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (gate)
                if (session == Guid.Empty || session != expected)
                    throw new InvalidOperationException("The diagnostic session changed or is unavailable.");
            if (Active) await TakeSampleCoreAsync("export").ConfigureAwait(false);
            lock (gate)
            {
                var recording = samples.ToArray();
                var log = events.ToArray();
                string summary;
                summary = JsonSerializer.Serialize(new { schema = 1, session, started, stopped = active ? (DateTimeOffset?)null : stopped,
                    exportedUtc = clock.GetUtcNow(), active, samplesRetained = recording.Length, eventsRetained = log.Length,
                    samplesExpired, eventsExpired, upstreamDropped, retainedUtf8Bytes = sampleBytes + eventBytes,
                    firstRetainedSampleUtc = recording.FirstOrDefault()?.Utc, lastRetainedSampleUtc = recording.LastOrDefault()?.Utc,
                    firstRetainedEventUtc = log.FirstOrDefault()?.Utc, lastRetainedEventUtc = log.LastOrDefault()?.Utc,
                    firstExpiredSample, lastExpiredSample, firstExpiredEvent, lastExpiredEvent,
                    firstRetainedSequence = recording.FirstOrDefault()?.Sequence, lastRetainedSequence = recording.LastOrDefault()?.Sequence,
                    gaps, longestGapSeconds, eventReadFailures, configuration, resourceSampling,
                    expiredBoundaryMeaning = "First/last expired timestamps enclose expired or skipped rows; they do not describe one continuously missing span. Upstream buffer drops do not carry exact timestamps. Logging-off intervals are recorded in sample rows.",
                    sampleLimit, eventLimit, byteLimit, intervalSeconds = 1, monotonicFrequency = clock.TimestampFrequency,
                    build = typeof(DiagnosticSession).Assembly.GetName().Version?.ToString(),
                    fileVersion = typeof(DiagnosticSession).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version,
                    buildModule = typeof(DiagnosticSession).Assembly.ManifestModule.ModuleVersionId,
                    runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                    operatingSystem = Environment.OSVersion.Version.ToString(),
                    privacy = "Local opt-in. Numeric and source-controlled summaries only; no media, names, paths, endpoints or credentials.",
                    captureHealth = "Picture describes the replay marker at sampling time, not motion or save eligibility. Held or static video can have no recent marker. DroppedSinceSample is a delta between comparable samples of one graph, null across resets or unavailable observations. Transition events have no delta. DiscordWindow is the last capture eligibility decision, not proof of voice or call membership. Input packet age of 2 seconds or more is flagged. Quiet or idle inputs can legitimately stop sending packets. AudioPlan describes the fixed output layout and current mapped inputs. LaneRoles use TrackIndex. Empty roles or no reported lanes may mean unavailable meters. NonzeroMixerBlocks counts mixer activity, not audible content in a saved file. A mixer may report different workers over time. A recent OBS marker can still be a static image. Null OBS content means unavailable or not applicable.",
                    semantics = "Stats and native timing retain backend semantics. Native counters are cumulative per graph unless labelled interval. Audio lane packet, fallback and discontinuity counters are per stream; correlate track index with session/graph. Native timing text retains backend interval FPS, repeated frames, CPU wall timing and audio clock metrics where exposed. Latest native interval publications can repeat across samples: never sum repeated interval snapshots. CPU/GPU percentages use the sampler interval; process CPU total and I/O counters cover process lifetime. Null/busy/unavailable is not zero. No actual A/V sync or physical disk measurement. Process I/O includes cached and non-disk I/O; it cannot identify HDD latency/throughput. Sampling gaps are not missing-frame counts.",
                    retention = "Up to 8 hours, subject to count and UTF-8 payload byte budgets; 75% samples, 25% events. Object/export overhead is additional. Memory only; no per-sample disk writes. New session replaces history; exit discards history. Truncated history is not a whole-session record." });
                // Freeze retained rows before I/O. Sampling resumes while compression and writes run.
                return (recording, log, summary);
            }
        }
        finally { sampling.Release(); }
    }

    private static void WriteArchive(string path, Row[] recording, Row[] log, string summary)
    {
        string destination = Path.GetFullPath(path);
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("Destination already exists.");
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(archive.CreateEntry("summary.json").Open(), new UTF8Encoding(false))) writer.Write(summary);
                Write("recording-audio-resources.jsonl", recording);
                Write("events.jsonl", log);
                Write("save.jsonl", log.Where(IsSave));
                Write("overlap.jsonl", log.Where(IsOverlap));
                Write("recording-transitions.jsonl", log.Where(row => Encoding.UTF8.GetString(row.Utf8).Contains("diagnostic-recording-transition ", StringComparison.Ordinal)));
                void Write(string name, IEnumerable<Row> lines)
                {
                    using var output = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
                    foreach (var line in lines) { output.Write(line.Utf8); output.WriteByte((byte)'\n'); }
                }
                static bool IsSave(Row row) => Encoding.UTF8.GetString(row.Utf8).Contains("diagnostic-save ", StringComparison.Ordinal);
                static bool IsOverlap(Row row) => Encoding.UTF8.GetString(row.Utf8).Contains("diagnostic-overlap ", StringComparison.Ordinal);
            }
            File.Move(temporary, destination, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private async Task<object> ReadLiveAsync()
    {
        var recording = await Recorder.Instance.ReadDiagnosticsAsync(includeHistory: true).ConfigureAwait(false);
        // Keep resource sampler lifetime identical to the explicit session; no process inventories in output.
        object resourceData;
        try { resourceData = resourceSampling ? ReadResources() : new { status = "disabled" }; }
        catch (Exception ex) { resourceData = new { status = "unavailable", code = ex.HResult }; }
        return RecordingData(recording, resourceData, health.Observe(recording));
    }

    private static object ReadConfiguration()
    {
        var settings = AppSettings.Current;
        return new { profile = AppProfile.IsPersonal ? "Personal" : "Upstream", settings.RecordingDiagnostics,
            settings.RecordFps, settings.BufferSeconds, quality = settings.RecordQuality.ToString(),
            configuredBackend = settings.CaptureBackend.ToString(), overlapMode = settings.OverlapMode.ToString(),
            settings.MaximumCombinedReplaySeconds, settings.EnableLibraryIndex,
            automaticGameCaptureSource = settings.AutomaticGameCaptureSource.ToString() };
    }

    internal static object RecordingData(RecorderDiagnosticsSnapshot recording, object resourceData, CaptureHealth? observation = null) =>
        new { status = recording.Busy ? "busy" : recording.State == null ? "unavailable" : "available",
            mode = recording.State?.Mode.ToString(), running = recording.State?.Running,
            epoch = recording.State?.ReadyEpoch, awaitingFrames = recording.State?.AwaitingFrames,
            retainedWindowEpoch = recording.State?.RetainedWindowEpoch, recording.SamplingRequested, recording.SamplingActive,
            recording.MasterEnabled, recording.ActiveEncoder, targetFps = recording.ActiveVideo?.Fps,
            recording.Stats, recording.Position, recording.ReplayMemory, recording.VideoTiming, recording.LastSaveTiming,
            recording.GraphGeneration, recording.RecordingSession, recording.BackendDescription,
            recording.AudioPlan,
            obsContent = recording.ObsContent is { } obs ? new
            {
                state = obs.State.ToString(), obs.Generation, obs.Source, obs.PublicationAgeUs, obs.CopyAgeUs,
                obs.SampleAgeUs, obs.StaticUs, obs.Copies, obs.MissingSlots, obs.Samples, obs.Changes, obs.Misses
            } : null,
            captureHealth = observation ?? new CaptureHealthSampler().Observe(recording),
            Audio = recording.Audio?.Select(AudioData).ToArray(),
            audioStatus = recording.Busy ? "busy" : recording.State?.Running != true ? "inactive" : recording.Audio == null ? "unavailable" : recording.Audio.Count == 0 ? "no-reported-lanes" : "available",
            statsStatus = recording.Busy ? "busy" : recording.State?.Running != true ? "inactive" : recording.Stats == null ? "unavailable" : "available",
            replayMemoryStatus = recording.Busy ? "busy" : recording.State?.Running != true ? "inactive" : recording.ReplayMemory == null ? "busy-or-unavailable" : "available",
            resources = resourceData };

    private static object AudioData(EndpointStatus lane)
    {
        static float? Metric(float? value) => value is float number && float.IsFinite(number) && number >= 0 ? number : null;
        return new { lane.TrackIndex, packetStatus = CaptureHealth.AudioInput(lane), flow = lane.Flow.ToString(), stage = lane.Stage.ToString(), lane.HResult,
            lane.MixRate, lane.MixChannels, lane.CaptureRate, lane.CaptureChannels, lane.PacketCount,
            lane.MillisecondsSincePacket, lane.SilentPackets, lane.NonzeroPackets, lane.NonzeroMixerBlocks, lane.TimestampFallbacks, lane.Discontinuities,
            LastPacketPeak = Metric(lane.LastPacketPeak), LastPacketRms = Metric(lane.LastPacketRms),
            MaxPacketPeak = Metric(lane.MaxPacketPeak), MaxPacketRms = Metric(lane.MaxPacketRms) };
    }

    private object ReadResources()
    {
        // Resource sampling is serialized by the single session worker.
        using var process = Process.GetCurrentProcess();
        resources ??= new LiveResourceSampler();
        var owned = resources.Read();
        var io = DiagnosticProcessIo.Read(process);
        return new { process.PrivateMemorySize64, process.WorkingSet64,
            cpuTotalMs = process.TotalProcessorTime.TotalMilliseconds, logicalCores = Environment.ProcessorCount,
            process.HandleCount, managedBytes = GC.GetTotalMemory(false), owned.CpuPercent, owned.GpuPercent,
            owned.PrivateBytes, owned.PrivateWorkingSetBytes, owned.WorkingSetBytes, owned.Helpers,
            owned.SystemCpuPercent, owned.SystemUsedBytes, owned.SystemTotalBytes, io };
    }
}

internal static class DiagnosticProcessIo
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal struct Counters
    {
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadTransferBytes, WriteTransferBytes, OtherTransferBytes;
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr process, out Counters counters);
    internal static Counters? Read(Process process) => GetProcessIoCounters(process.Handle, out var counters) ? counters : null;
}
