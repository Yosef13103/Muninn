using System.Diagnostics.CodeAnalysis;
using System.Diagnostics;
using QuickClip.Recording;
using System.Text.Json;

namespace QuickClip;

internal static class Log
{
    private static readonly DiagnosticBuffer Buffer = new();
    private static readonly object EnableGate = new();
    private static bool _independentlyEnabled;
    private static int _historyOwners;
    private static readonly JsonSerializerOptions StructuredJson = new() { IncludeFields = true };
    private static DevelopmentDiagnostics? _development;
    private static IDisposable? _dispatcherProbe;
    private static long _nextSlowWarning;

    internal static void StartDevelopmentDiagnostics(System.Windows.Threading.Dispatcher dispatcher)
    {
        if (!AppProfile.IsPersonal || Environment.GetEnvironmentVariable("QUICKCLIP_DEV_DIAGNOSTICS") != "1") return;
        SetEnabled(true);
        bool replayMemory = Environment.GetEnvironmentVariable("QUICKCLIP_REPLAY_MEMORY_DIAGNOSTICS") == "1";
        _development = new(Buffer, Path.Combine(AppProfile.LocalDirectory, "diagnostics"), replayMemory);
        _dispatcherProbe = new DispatcherProbe(dispatcher);
        Event(DiagnosticCategory.General, "Development diagnostics enabled");
    }

    internal static async Task StopDevelopmentDiagnosticsAsync()
    {
        try { await DiagnosticSession.Current.StopAsync(); }
        catch (Exception ex) { Failure(DiagnosticCategory.General, "Diagnostic session stopped with an error", ex); }
        if (_development == null) return;
        _dispatcherProbe?.Dispose();
        Event(DiagnosticCategory.General, "Development session stopping");
        try { await _development.StopAsync().WaitAsync(TimeSpan.FromMilliseconds(750)); }
        catch (TimeoutException) { }
    }

    internal static DiagnosticOperation? Begin(DiagnosticCategory category, [ConstantExpected] string operation) =>
        Enabled ? new(category, operation) : null;

    internal static void OperationEvent(DiagnosticCategory category, string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Information, int? code = null)
    {
        Buffer.Publish(category, severity, message, code);
    }

    internal static void Structured(DiagnosticCategory category, [ConstantExpected] string kind, object data)
    {
        if (!Enabled) return;
        try { Buffer.Publish(category, DiagnosticSeverity.Information, "diagnostic-" + kind + " " + JsonSerializer.Serialize(data, StructuredJson)); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        { Buffer.Publish(category, DiagnosticSeverity.Warning, "Structured diagnostic data unavailable", ex.HResult); }
    }

    internal static void WarnSlowSave()
    {
        if (!Enabled) return;
        long now = Environment.TickCount64;
        long next = Volatile.Read(ref _nextSlowWarning);
        if (now >= next && Interlocked.CompareExchange(ref _nextSlowWarning, now + 5000, next) == next)
            Event(DiagnosticCategory.Library, "Save deadline reached; the write is settling", DiagnosticSeverity.Warning);
    }

    public static bool Enabled => Buffer.Enabled;
    internal static bool IndependentlyEnabled { get { lock (EnableGate) return _independentlyEnabled; } }
    internal static string EssentialFilePath => Path.Combine(AppProfile.LocalDirectory, "quickclip-errors.log");
    public static DiagnosticSnapshot? Read(ref DiagnosticCursor cursor) => Buffer.Read(ref cursor);
    internal static DiagnosticSnapshot? ReadIncremental(ref DiagnosticCursor cursor) => Buffer.Read(ref cursor, incremental: true);

    public static void SetEnabled(bool enabled)
    {
        lock (EnableGate)
        {
            _independentlyEnabled = enabled;
            ApplyEnabled();
        }
    }

    internal static IDisposable AcquireHistoryLogging()
    {
        var owner = new HistoryLogging();
        lock (EnableGate)
        {
            _historyOwners++;
            try { ApplyEnabled(); }
            catch { owner.Dispose(); throw; }
        }
        return owner;
    }

    private sealed class HistoryLogging : IDisposable
    {
        private bool released;
        public void Dispose()
        {
            lock (EnableGate)
            {
                if (released) return;
                released = true;
                _historyOwners--;
                ApplyEnabled();
            }
        }
    }

    private static void ApplyEnabled()
    {
        Buffer.SetEnabled(_independentlyEnabled || _historyOwners > 0);
        CaptureEngine.UpdateDiagnosticLogging();
    }

    public static void Shutdown()
    {
        DiagnosticSession.Current.RequestStop();
        _dispatcherProbe?.Dispose();
        Buffer.Dispose();
        CaptureEngine.UpdateDiagnosticLogging();
    }

    // Only source-controlled summaries and numeric status codes belong in diagnostics.
    public static void Event(DiagnosticCategory category, [ConstantExpected] string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Information, int? code = null) =>
        Buffer.Publish(category, severity, message, code);

    public static void Failure(DiagnosticCategory category, [ConstantExpected] string message, Exception? exception = null) =>
        Event(category, message, DiagnosticSeverity.Error, exception?.HResult);

    public static void Essential(DiagnosticCategory category, [ConstantExpected] string message,
        Exception? exception = null, bool crash = false)
    {
        Failure(category, message, exception);
        Failures.Write(category, message, exception, crash);
    }

    public static void Native(DiagnosticCategory category, DiagnosticSeverity severity, string message, int? code) =>
        Buffer.Publish(category, severity, message, code, realtime: true);

    // The remaining callers belong to other lanes. Compile out the calls and all argument evaluation
    // until those owners migrate to categorized events with safe payloads.
    [Conditional("QUICKCLIP_REMOVED_LEGACY_LOG")]
    public static void Write(string _) { }

    // Initialized only on an essential failure. The bounded file is independent of verbose logging.
    private static class Failures
    {
        private const long FileLimit = 128 * 1024;
        private static readonly object Gate = new();
        private static readonly long[] NextWriteAt = new long[Enum.GetValues<DiagnosticCategory>().Length];

        internal static void Write(DiagnosticCategory category, string message, Exception? exception, bool crash)
        {
            lock (Gate)
            {
                long now = Environment.TickCount64;
                if (!crash && now < NextWriteAt[(int)category]) return;
                NextWriteAt[(int)category] = now + 2_000;
                try
                {
                    string path = EssentialFilePath;
                    Directory.CreateDirectory(AppProfile.LocalDirectory);
                    if (new FileInfo(path) is { Exists: true, Length: >= FileLimit })
                        File.Move(path, path + ".old", overwrite: true);
                    using var writer = new StreamWriter(path, append: true);
                    var entry = new DiagnosticEntry(DateTimeOffset.UtcNow, category, DiagnosticSeverity.Error, message, exception?.HResult);
                    writer.WriteLine(entry.ToLine());
                    if (crash && exception != null)
                    {
                        var frames = new StackTrace(exception, fNeedFileInfo: false).GetFrames()
                            .Select(frame => frame.GetMethod())
                            .Where(method => method?.DeclaringType?.Assembly == typeof(Log).Assembly)
                            .Take(6);
                        foreach (var method in frames)
                            writer.WriteLine($"    {method!.DeclaringType!.Name}.{method.Name}");
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
