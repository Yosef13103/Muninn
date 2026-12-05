using System.Diagnostics;
using System.Security.Cryptography;

namespace QuickClip.Recording;

// One-shot in-process qualification restriction, NOT permission. A trusted QA
// adapter must retain the actual exclusive runtime lease and verify isolated
// desktop, exact owned source and silent fixture. No CLI or persisted bypass.
internal sealed class OwnedUtilityFixtureScope
{
    private readonly FileStream runtimeLease;
    private readonly Action requireCurrentIsolation;
    private readonly CancellationToken cancellation;
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly OwnedFixtureFence fence = new();
    private readonly string workspace, profile, media;
    private readonly Obs.ObsGameTarget incarnation;
    internal UtilityTarget Target { get; }
    internal bool Attempted => fence.Attempted;

    internal OwnedUtilityFixtureScope(string workspace, Guid session, UtilityTarget target,
        string executableSha256, FileStream runtimeLease, Action requireCurrentIsolation,
        CancellationToken cancellation)
    {
        this.workspace = Path.GetFullPath(workspace);
        var root = Path.Combine(this.workspace, "5. Data", "Fixtures", "capture-" + session.ToString("N"));
        profile = Path.Combine(root, "profile");
        media = Path.Combine(root, "media");
        Target = target;
        this.runtimeLease = runtimeLease ?? throw new ArgumentNullException(nameof(runtimeLease));
        this.requireCurrentIsolation = requireCurrentIsolation ?? throw new ArgumentNullException(nameof(requireCurrentIsolation));
        this.cancellation = cancellation;
        if (session == Guid.Empty || target.Owner.Handle == IntPtr.Zero ||
            target.Owner.ProcessId == 0 || target.Owner.ThreadId == 0 || target.Owner.Started <= 0 ||
            !target.Rule.Enabled || target.Rule.Id == Guid.Empty ||
            !Contained(target.Rule.Executable, this.workspace) ||
            !PathsCurrent() || !LeaseCurrent(runtimeLease, this.workspace))
            throw new InvalidOperationException("Owned fixture paths, source or runtime lease are not admitted.");
        cancellation.ThrowIfCancellationRequested();
        requireCurrentIsolation();
        var described = Obs.ObsTargetAdmission.Describe(target.Owner.Handle.ToInt64(), Obs.Win32TargetProbe.Instance);
        if (described is not { } identity || !MatchesIncarnation(target.Owner, identity))
            throw new InvalidOperationException("Owned fixture window incarnation could not be verified.");
        incarnation = identity;
        using var executable = File.OpenRead(target.Rule.Executable);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(executable)), executableSha256,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Owned fixture executable changed.");
    }

    // Native exact-window proof is specific to Win10 19045 + HEVC NVENC.
    // This is a scoped qualification route, not a new product availability
    // setting. Normal game/utility policy remains unchanged.
    internal static bool WindowRouteAvailable(bool ordinarySupported, bool scopeInstalled, int build) =>
        ordinarySupported || scopeInstalled && build == 19045;

    internal static string? SelectWin10Encoder(RecordingVideoOptions options, IReadOnlySet<string> available) =>
        (options.EncoderId.Length == 0 || options.EncoderId == "hevc_nvenc") &&
        available.Contains("hevc_nvenc") ? "hevc_nvenc" : null;

    internal static bool MatchesIncarnation(WindowOwner owner, Obs.ObsGameTarget identity) =>
        identity.Hwnd == owner.Handle.ToInt64() && identity.Pid == owner.ProcessId &&
        identity.ProcessCreated == owner.Started && identity.Window.ThreadId == owner.ThreadId;

    // Explicit endpoint mode with an EMPTY plan is video-only. Null means
    // legacy desktop loopback, not silence. No enumeration or substitution.
    internal static bool SafeSettings(AppSettings s, UtilityTarget target, string media) =>
        s.UseAudioEndpoints && s.EndpointTracks.Count == 0 && EndpointAudio.Plan(s) is { Count: 0 } &&
        !s.RecordMic && !s.Camera.Enabled && !s.Voice.Enabled && !s.CaptureCursor &&
        !s.DiscordCaptureEnabled && !s.AllowRecordingDisplaysByDefault &&
        s.AllowedRecordingDisplays is { Length: 1 } &&
        CaptureSourcePolicy.AllowsRecordingDisplay(s, target.Display.Identity) &&
        UtilityRecordingPolicy.Get(s).Where(rule => rule.Id != Guid.Empty && rule.Enabled)
            .SequenceEqual(new[] { target.Rule }) &&
        s.OverlapMode == ReplayOverlapMode.Separate && s.AdditionalClipSources.Length == 0 &&
        s.BufferSeconds is >= 2 and <= 30 && s.RecordFps is >= 10 and <= 60 &&
        s.RecordResolution is >= 0 and <= 720 && SamePath(s.ClipsFolder, media);

    internal static bool ExactTarget(UtilityTarget expected, UtilityTarget? actual) =>
        actual != null && expected == actual;

    internal bool Current(AppSettings settings) => fence.CheckCurrent(() =>
    {
        try
        {
            if (fence.Revoked || cancellation.IsCancellationRequested ||
                Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(45) ||
                !PathsCurrent() || !LeaseCurrent(runtimeLease, workspace) || !SafeSettings(settings, Target, media)) return false;
            requireCurrentIsolation(); // actual trusted adapter, not a manifest/boolean grant
            return Obs.ObsTargetAdmission.Evaluate(incarnation, Obs.Win32TargetProbe.Instance, 0) == Obs.TargetVerdict.Admitted &&
                GameDetector.IsObservableOwner(Target.Owner) &&
                string.Equals(ProcessScan.ExePath(Target.Owner.ProcessId), Target.Rule.Executable, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Monitors.ForWindow(Target.Owner), Target.Display.Device, StringComparison.OrdinalIgnoreCase) &&
                Monitors.FindPhysicalDisplay(Monitors.List(), Target.Display.Identity) is { } display &&
                string.Equals(display.DeviceName, Target.Display.Device, StringComparison.OrdinalIgnoreCase) &&
                GameDetector.WindowSize(Target.Owner.Handle) is (>= 16 and <= 1280, >= 16 and <= 720) &&
                !cancellation.IsCancellationRequested && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(45) &&
                LeaseCurrent(runtimeLease, workspace);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    });

    internal static bool MatchesNativeTarget(UtilityTarget target, CaptureEngine.MonitorBackend backend,
        string? device, string? identity, WindowOwner? owner, bool utility, bool companion) =>
        utility && !companion && backend == CaptureEngine.MonitorBackend.GameWindowGraphics &&
        owner == target.Owner && device == target.Display.Device && identity == target.Display.Identity;

    internal bool TryBeginNativeStart() => fence.TryBegin();
    internal void Revoke() => fence.Revoke();
    internal bool SafeMediaPath(string path) => Contained(path, media, allowMissing: true);

    internal bool PathsCurrent() => !AppProfile.UsesDefaultDataRoot && !AppSettings.SaveDisabled &&
        Environment.GetEnvironmentVariable(AppProfile.PersonalDataVariable) is { Length: > 0 } portable &&
        SamePath(portable, profile) &&
        SamePath(AppProfile.SettingsDirectory, Path.Combine(profile, "settings")) &&
        SamePath(AppProfile.LocalDirectory, Path.Combine(profile, "local")) &&
        SamePath(AppProfile.TempDirectory, Path.Combine(profile, "temp")) &&
        SamePath(AppProfile.ClipsDirectory, Path.Combine(profile, "clips")) &&
        SamePath(AppProfile.SharedDirectory, Path.Combine(profile, "shared")) &&
        Contained(profile, workspace) && Contained(media, workspace) &&
        Contained(AppSettings.FilePath, profile, allowMissing: true) &&
        Contained(AppProfile.SettingsDirectory, profile, allowMissing: true) &&
        Contained(AppProfile.LocalDirectory, profile, allowMissing: true) &&
        Contained(AppProfile.TempDirectory, profile, allowMissing: true) &&
        Contained(AppProfile.ClipsDirectory, profile, allowMissing: true) &&
        Contained(AppProfile.SharedDirectory, profile, allowMissing: true);

    internal static bool LeaseCurrent(FileStream runtimeLease, string workspace)
    {
        if (!runtimeLease.CanRead || !runtimeLease.CanWrite ||
            runtimeLease.SafeFileHandle.IsClosed || runtimeLease.SafeFileHandle.IsInvalid ||
            !SamePath(runtimeLease.Name, Path.Combine(workspace, "4. Shared", "Locks", "native-preview-runtime.lock")) ||
            !Contained(runtimeLease.Name, workspace)) return false;
        // Retained actual FileShare.None handle in this process. This is not
        // proof of desktop/audio isolation; the trusted driver must verify it.
        foreach (var access in new[] { FileAccess.Read, FileAccess.Write })
        {
            try
            {
                using var probe = File.Open(runtimeLease.Name, FileMode.Open, access, FileShare.ReadWrite);
                return false;
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32) { }
        }
        return true;
    }

    internal static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    internal static bool Contained(string path, string root, bool allowMissing = false)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(root)) return false;
            path = Path.GetFullPath(path);
            root = Path.GetFullPath(root);
            var relative = Path.GetRelativePath(root, path);
            if (Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return false;
            for (string? current = path; current != null; current = Path.GetDirectoryName(current))
            {
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
                }
                catch (FileNotFoundException) when (allowMissing) { }
                catch (DirectoryNotFoundException) when (allowMissing) { }
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }
}

// No retry/replacement after a native attempt or revocation.
internal sealed class OwnedFixtureFence
{
    private int state; // 0 fresh, 1 attempted, 2 revoked before attempt, 3 revoked after attempt
    internal bool Attempted => (Volatile.Read(ref state) & 1) != 0;
    internal bool Revoked => (Volatile.Read(ref state) & 2) != 0;
    internal bool TryBegin() => Interlocked.CompareExchange(ref state, 1, 0) == 0;
    internal void Revoke() => Interlocked.Or(ref state, 2);

    // A failed observation terminates this one-shot capability, including
    // failure during a save check. A later valid observation cannot revive it.
    internal bool CheckCurrent(Func<bool> verify)
    {
        if (Revoked) return false;
        if (!verify())
        {
            Revoke();
            return false;
        }
        // Cancellation/revocation can race the trusted isolation callback.
        return !Revoked;
    }
}

internal sealed partial class Recorder
{
    // Never remove the restriction in this disposable process, even on failure.
    private OwnedUtilityFixtureScope? _ownedFixture;
    private int _ownedFixtureTopologyRevision;
    private bool FixtureCurrent(OwnedUtilityFixtureScope scope, AppSettings settings) =>
        _ownedFixtureTopologyRevision == Volatile.Read(ref _displayTopologyRevision) && scope.Current(settings);

    // Scope admission is not ordinary utility discovery. Once installed, this
    // disposable recorder may only reconcile the already-owned target; no
    // foreground/catalog scan can substitute a different game or companion.
    private void ReconcileOwnedFixture(AppSettings settings, OwnedUtilityFixtureScope scope)
    {
        void End(string reason)
        {
            scope.Revoke();
            StopCore();
            Error = reason;
        }
        if (!settings.RecordingEnabled || !FixtureCurrent(scope, settings) ||
            scope.Attempted && !IsRunning || _manualDisplay != null || _observedGame != null || _discordActive)
        {
            End("Owned fixture recording authorization ended.");
            return;
        }
        _lifecycle.Reconcile(true, null, null, [], _ => null, _ => false);
        if (!UtilityStillAllowed(settings, scope.Target))
        {
            End("Owned fixture is not eligible for fixed-window capture.");
            return;
        }
        if (IsRunning && (!OwnedUtilityFixtureScope.ExactTarget(scope.Target, _utilityActive) ||
            CaptureEngine.VideoSourceLoss() != CaptureEngine.VideoLoss.None))
        {
            End("Owned fixture video source ended.");
            return;
        }
        Error = null;
        if (ReconcileUtility(settings, scope.Target))
        {
            End(Error ?? "Owned fixture could not start.");
            return;
        }
        ObservePersonalReadiness(settings);
    }

    internal static async Task DrainOwnedFixtureAfterAsync(Action cleanup, Func<Task> drain)
    {
        try { cleanup(); }
        finally { await drain().ConfigureAwait(false); }
    }

    internal async Task<(SavedClip Clip, ReplaySaveReceipt Receipt, long ReadyEpoch)> RunOwnedUtilityFixtureAsync(
        OwnedUtilityFixtureScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(TimeSpan.FromSeconds(45));
        var token = bounded.Token;
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled || App.Host != null || _ownedFixture != null ||
                IsRunning || _poll != null || AppSettings.Current.RecordingEnabled ||
                _voiceClipping != null || !OwnedUtilityFixtureScope.WindowRouteAvailable(
                    CaptureSourcePolicy.GameWindowOptionsAvailable, true, Environment.OSVersion.Version.Build) ||
                !scope.Current(AppSettings.Current))
                throw new InvalidOperationException("Owned fixture recorder admission refused.");
            _ownedFixtureTopologyRevision = Volatile.Read(ref _displayTopologyRevision);
            _ownedFixture = scope;
        }
        using var revoke = token.Register(scope.Revoke);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!await ChangeRecordingEnabledAsync(true).ConfigureAwait(false))
                throw new IOException("Could not persist recording master.");
            long epoch, source;
            Guid session;
            Task<(SavedClip Clip, ReplaySaveReceipt Receipt)?> pending;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    if (!FixtureCurrent(scope, AppSettings.Current) || !AppSettings.Current.RecordingEnabled ||
                        Error != null || scope.Attempted && !IsRunning)
                        throw new IOException("Owned fixture source or recorder authorization ended.");
                    if (State is { Mode: RecordingMode.Utility, Running: true, ReadyEpoch: long ready } &&
                        OwnedUtilityFixtureScope.ExactTarget(scope.Target, _utilityActive) &&
                        CaptureEngine.GetReplayEpochPosition(out long sourceStart) is { } pos &&
                        sourceStart >= 0 && pos.FrameUs - sourceStart >= 2_000_000)
                    {
                        epoch = ready;
                        session = _replaySession;
                        source = pos.Source;
                        // Dispatch while holding the same gate as the readiness
                        // observation; the ordinary save worker rechecks it.
                        pending = SaveCoreAsync(null, token);
                        break;
                    }
                }
                await Task.Delay(100, token).ConfigureAwait(false);
            }
            // Same ordinary Save Clip core (null duration); normal production
            // readiness, native epoch mux, publication and receipt events run.
            var result = await pending.ConfigureAwait(false)
                ?? throw new IOException("Owned fixture replay save was rejected.");
            if (!result.Receipt.UtilityWindowSource || result.Receipt.SpansCaptureEpochs ||
                result.Receipt.SessionId != session || result.Receipt.FirstSourceId != source ||
                result.Receipt.LastSourceId != source || !scope.SafeMediaPath(result.Clip.Path) ||
                !OwnedUtilityFixtureScope.SamePath(result.Clip.Path, result.Receipt.Path))
                throw new IOException("Owned fixture replay receipt did not match the authorized route.");
            return (result.Clip, result.Receipt, epoch);
        }
        finally
        {
            scope.Revoke();
            await DrainOwnedFixtureAfterAsync(() =>
            {
                lock (_gate)
                {
                    try
                    {
                        if (!scope.PathsCurrent() || !AppSettings.Current.TrySave(false))
                        {
                            AppSettings.Current.RecordingEnabled = false;
                            throw new IOException("Owned fixture master off could not be persisted.");
                        }
                    }
                    finally { StopCore(); }
                }
                StateChanged?.Invoke(State);
            }, FinishReplayAdmissionsAsync).ConfigureAwait(false);
        }
    }
}
