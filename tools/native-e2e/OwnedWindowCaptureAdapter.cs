#if OWNED_WINDOW_CAPTURE_ADAPTER
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using QuickClip;
using QuickClip.Recording;

namespace MuninnE2E;

// Implemented by the trusted launcher compiled into the qualification host.
    // RequireCurrent must synchronously authenticate and recheck its dedicated
    // environment lease, including the process/job and desktop ownership bindings.
public abstract class OwnedWindowCaptureAdapterBroker : IAsyncDisposable
{
    public abstract CancellationToken Revoked { get; }
    public abstract int SessionId { get; }
    public abstract string WindowStation { get; }
    public abstract string Desktop { get; }
    public abstract string DisplayIdentity { get; }
    public abstract string SourceExecutable { get; }
    public abstract string SourceSha256 { get; }
    public abstract void RequireCurrent();
    public abstract Task<(Process Child, nint Window)> LaunchSourceAsync(int sourceCode, CancellationToken cancellation);
    public abstract ValueTask DisposeAsync();
}

public static class OwnedWindowCaptureAdapter
{
    private static int entered;
    private static readonly TimeSpan MaximumRunAge = TimeSpan.FromSeconds(45);

    public sealed record Result(string ClipPath, long ReadyEpoch, int SourceCode);

    public static async Task<Result> RunAsync(OwnedWindowCaptureAdapterBroker broker,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(broker);
        if (Interlocked.Exchange(ref entered, 1) != 0)
            throw new InvalidOperationException("Owned capture requires a fresh host process.");

        RuntimeAdmission? admission = null;
        Process? child = null;
        OwnedWindowCaptureAdapterLifetime? lifetime = null;
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellation, broker.Revoked);
            var token = bounded.Token;
            lifetime = new(token, TimeProvider.System, MaximumRunAge);
            bounded.CancelAfter(MaximumRunAge);
            lifetime.Begin();
            using var revoke = token.Register(lifetime.Revoke);
            using var parent = Process.GetCurrentProcess();
            lifetime.RequireCurrent(broker.RequireCurrent);
            var sessionId = broker.SessionId;
            var station = broker.WindowStation;
            var desktop = broker.Desktop;
            var displayIdentity = broker.DisplayIdentity;
            var sourceExecutable = broker.SourceExecutable;
            var sourceSha = broker.SourceSha256;

            void RequireIsolation(uint sourceThread = 0) => lifetime.RequireCurrent(() =>
            {
                broker.RequireCurrent();
                if (parent.SessionId != sessionId || sessionId <= 0 || broker.SessionId != sessionId ||
                    broker.WindowStation != station || broker.Desktop != desktop ||
                    broker.DisplayIdentity != displayIdentity || broker.SourceExecutable != sourceExecutable ||
                    broker.SourceSha256 != sourceSha ||
                    !SameName(GetProcessWindowStation(), station) ||
                    !SameName(GetThreadDesktop(GetCurrentThreadId()), desktop) ||
                    (sourceThread != 0 && !SameName(GetThreadDesktop(sourceThread), desktop)))
                    throw new InvalidOperationException("Owned graphical session or desktop changed.");
                RequireInputDesktop(desktop);
            });

            RequireIsolation();
            admission = RuntimeAdmission.Acquire(false, token);
            var lease = admission.RequireExclusiveCaptureHandle();
            RequireIsolation();
            var workspace = Core10.Workspace;
            var sourceImage = CandidatePin.Contained(sourceExecutable, Path.Combine(workspace, "3. Branches"));
            using var pinnedImage = File.Open(sourceImage, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pinnedImage)) != sourceSha)
                throw new InvalidOperationException("Owned source pin mismatch.");

            var fixtureId = Guid.NewGuid();
            string root = CandidatePin.Contained(Path.Combine(workspace, "5. Data", "Fixtures",
                "capture-" + fixtureId.ToString("N")), workspace, false);
            if (Directory.Exists(root) || File.Exists(root))
                throw new IOException("Fresh owned fixture directory required.");
            string profile = Path.Combine(root, "profile"), media = Path.Combine(root, "media");
            string temp = Path.Combine(profile, "temp");
            Directory.CreateDirectory(temp);
            Directory.CreateDirectory(media);
            Environment.SetEnvironmentVariable("TEMP", temp);
            Environment.SetEnvironmentVariable("TMP", temp);
            Environment.SetEnvironmentVariable(AppProfile.PersonalDataVariable, profile);
            if (!AppProfile.IsPersonal || App.Host != null ||
                !OwnedUtilityFixtureScope.SamePath(AppProfile.SettingsDirectory, Path.Combine(profile, "settings")) ||
                !OwnedUtilityFixtureScope.SamePath(AppProfile.LocalDirectory, Path.Combine(profile, "local")))
                throw new InvalidOperationException("Fresh Personal fixture profile required.");

            RequireIsolation();
            int sourceCode = System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, 65536);
            var source = await broker.LaunchSourceAsync(sourceCode, token).ConfigureAwait(false);
            child = source.Child;
            var process = admission.ObserveOwnedCaptureSource(child, parent, sourceImage, sourceSha, sessionId);
            var window = admission.VerifyOwnedCaptureWindow(child, parent, process, source.Window);
            RequireIsolation(window.ThreadId);
            var owner = new WindowOwner(window.Hwnd, window.ThreadId, window.ProcessId, window.CreationFileTime);
            var monitor = Monitors.FindPhysicalDisplay(Monitors.List(), displayIdentity);
            if (monitor == null || !StringComparer.OrdinalIgnoreCase.Equals(Monitors.ForWindow(owner), monitor.DeviceName))
                throw new InvalidOperationException("Owned source is outside the broker's physical display.");
            var rule = UtilityRecordingPolicy.Normalize(new UtilityRule(fixtureId, "Owned synthetic pattern", sourceImage,
                true, UtilityCondition.WhileVisible)) ?? throw new InvalidOperationException("Owned source rule refused.");
            var target = new UtilityTarget(rule, owner, new CaptureDisplay(monitor.DeviceName, monitor.CaptureIdentity!));

            void RequireSource() => lifetime.RequireCurrent(() =>
            {
                RequireIsolation(window.ThreadId);
                if (!OnCurrentDesktop(window.Hwnd) ||
                    !ReferenceEquals(admission.RequireExclusiveCaptureHandle(), lease) ||
                    admission.VerifyOwnedCaptureWindow(child, parent, process, window.Hwnd) != window)
                    throw new InvalidOperationException("Owned capture source or lease changed.");
            });

            var scope = new OwnedUtilityFixtureScope(workspace, fixtureId, target, sourceSha, lease, RequireSource, token);
            var settings = AppSettings.Current;
            if (settings.LoadedFromFile || settings.RecordingEnabled || !scope.PathsCurrent())
                throw new InvalidOperationException("Owned capture settings root is already in use.");
            settings.ClipsFolder = media;
            settings.UseAudioEndpoints = true;
            settings.EndpointTracks = [];
            settings.RecordMic = false;
            settings.CaptureCursor = false;
            settings.DiscordCaptureEnabled = false;
            settings.DesktopCaptureEnabled = false;
            settings.AllowRecordingDisplaysByDefault = false;
            settings.AllowedRecordingDisplays = [target.Display.Identity];
            settings.UtilityRecordingRules = [rule];
            settings.AdditionalClipSources = [];
            settings.OverlapMode = ReplayOverlapMode.Separate;
            settings.BufferSeconds = 5;
            settings.RecordFps = 30;
            settings.RecordResolution = 0;
            settings.RecordEncoder = "hevc_nvenc";
            if (!OwnedUtilityFixtureScope.SafeSettings(settings, target, media))
                throw new InvalidOperationException("Owned video-only capture settings refused.");

            RequireSource();
            admission.EndNonAppAdmission();
            var result = await Recorder.Instance.RunOwnedUtilityFixtureAsync(scope, token).ConfigureAwait(false);
            RequireSource();
            return new(result.Clip.Path, result.ReadyEpoch, sourceCode);
        }
        finally
        {
            lifetime?.Revoke();
            try
            {
                await broker.DisposeAsync().ConfigureAwait(false);
                if (child != null && !child.WaitForExit(5000))
                    throw new IOException("Owned source survived broker cleanup.");
            }
            finally
            {
                child?.Dispose();
                admission?.Dispose();
            }
        }
    }

    // The broker invokes this in its authenticated child mode. Main exposes
    // no command that creates this broker or admits a recorder.
    public static int RunSyntheticSource(OwnedWindowCaptureAdapterBroker broker, int sourceCode)
    {
        ArgumentNullException.ThrowIfNull(broker);
        var lifetime = new OwnedWindowCaptureAdapterLifetime(broker.Revoked, TimeProvider.System, MaximumRunAge);
        lifetime.Begin();
        return SyntheticCaptureFixture.RunBrokerSource(sourceCode, () => lifetime.RequireCurrent(() =>
        {
            broker.RequireCurrent();
            using var self = Process.GetCurrentProcess();
            var desktop = broker.Desktop;
            if (self.SessionId != broker.SessionId || broker.SessionId <= 0 ||
                !SameName(GetProcessWindowStation(), broker.WindowStation) ||
                !SameName(GetThreadDesktop(GetCurrentThreadId()), desktop))
                throw new InvalidOperationException("Owned synthetic source desktop refused.");
            RequireInputDesktop(desktop);
        }));
    }

    private static void RequireInputDesktop(string desktop)
    {
        var input = OpenInputDesktop(0, false, 0x0001); // DESKTOP_READOBJECTS
        try
        {
            if (!SameName(input, desktop))
                throw new InvalidOperationException("Owned input desktop changed.");
        }
        finally { if (input != 0) CloseDesktop(input); }
    }

    private static bool OnCurrentDesktop(nint expected)
    {
        bool found = false;
        var desktop = GetThreadDesktop(GetCurrentThreadId());
        return desktop != 0 && EnumDesktopWindows(desktop, (hwnd, _) =>
        {
            found |= hwnd == expected;
            return true;
        }, 0) && found;
    }

    private static bool SameName(nint handle, string expected)
    {
        var name = new StringBuilder(256);
        return handle != 0 && !string.IsNullOrWhiteSpace(expected) &&
            GetUserObjectInformationW(handle, 2, name, name.Capacity * sizeof(char), out _) &&
            StringComparer.OrdinalIgnoreCase.Equals(name.ToString(), expected);
    }

    [DllImport("user32.dll")] private static extern nint GetProcessWindowStation();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    private delegate bool EnumWindow(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(nint desktop, EnumWindow callback, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, StringBuilder value,
        int bytes, out int needed);
}
#endif
