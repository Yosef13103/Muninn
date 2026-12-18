using Muninn.Discovery;
using Muninn.Library;
using Muninn.Media;
using Muninn.Views;

namespace Muninn.Recording;

internal enum BeginnerSetupRecovery { None, Shortcut, Folder, Space, Capture, Settings }

internal sealed record BeginnerSetupResult(BeginnerSetupRecovery Recovery, string? Message = null)
{
    internal bool Accepted => Recovery == BeginnerSetupRecovery.None;
    internal static BeginnerSetupResult SettingsUnavailable { get; } =
        new(BeginnerSetupRecovery.Settings, "Could not save setup. Check that Muninn can write its settings.");
}

internal sealed record BeginnerSetupPreferences(string Folder, string[] Displays, RecordingQualityPreferences Quality, bool Discord = false)
{
    internal void Write(AppSettings settings)
    {
        settings.ClipsFolder = Folder;
        settings.AllowRecordingDisplaysByDefault = false;
        settings.AllowedRecordingDisplays = Displays;
        settings.AutomaticGameCaptureSource = AutomaticGameCaptureSource.GameWindowOnly;
        settings.AutomaticObsFallback = null;
        settings.DesktopCaptureEnabled = false;
        settings.PersistentDesktopDisplay = "";
        settings.DiscordCaptureEnabled = Discord;
        settings.DiscordCaptureMode = Companion.DiscordCaptureMode.DuringCalls;
        settings.RecordMic = false;
        // Playback devices contain everything routed to them, including private calls.
        // Start with video only until the user chooses devices in Audio settings.
        settings.UseAudioEndpoints = true;
        settings.EndpointTracks = [];
        Quality.Write(settings);
        settings.GuidedSetupStep = null;
        settings.BeginnerSetupPending = false;
        settings.LegacyMigrationReview = false;
        settings.ReplayOnboardingCompleted = true;
        settings.RecordingEnabled = true;
    }
}

internal sealed partial class Recorder
{
    internal async Task<BeginnerSetupResult> BeginnerSetupAsync(string folder, bool discord, CancellationToken token)
    {
        var settings = AppSettings.Current;
        if (!settings.CanRunBeginnerSetup || AppSettings.SaveDisabled)
            return BeginnerSetupResult.SettingsUnavailable;

        string? destination = CatalogPaths.LocalPath(folder);
        if (destination == null)
            return new(BeginnerSetupRecovery.Folder, "Choose a local folder for your clips.");
        var destinationCheck = await Task.Run(() => CheckBeginnerDestination(destination, settings.BufferSeconds), token)
            .ConfigureAwait(false);
        if (!destinationCheck.Accepted) return destinationCheck;

        if (!CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable)
            return new(BeginnerSetupRecovery.Capture, "Game window recording needs Windows 10 version 22H2 or later.");
        var quality = await RecordingQualityCheck.ReadAsync().WaitAsync(token).ConfigureAwait(false);
        if (quality.Recommendation is not { } recommendation)
            return new(BeginnerSetupRecovery.Capture, quality.Message);

        lock (_gate)
        {
            string[] displays = Monitors.List().Select(m => m.CaptureIdentity).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (displays.Length == 0)
                return new(BeginnerSetupRecovery.Capture, "Connect a display and try setup again.");
            token.ThrowIfCancellationRequested();
            if (!settings.TrySave(beginnerSetup: new(destination, displays, recommendation, discord)))
                return BeginnerSetupResult.SettingsUnavailable;
            RecordingFolderChanged();
            ApplySettingsCore();
        }
        StateChanged?.Invoke(State);
        return new(BeginnerSetupRecovery.None, recommendation.Fps == 30 ? quality.Message : null);
    }

    internal static BeginnerSetupResult CheckBeginnerDestination(string folder, int bufferSeconds,
        Action<string, long>? checkFreeSpace = null)
    {
        // A Windows-writable folder can still be reserved by the Library.
        try { LibraryFiles.RootPath(folder); }
        catch (ArgumentException)
        {
            return new(BeginnerSetupRecovery.Folder,
                "Choose a clips folder outside Muninn's cache, archive and project folders.");
        }
        if (SettingsView.CheckDestination(folder) is { } problem)
            return new(BeginnerSetupRecovery.Folder, problem);
        // Check that a typical full 1080p60 replay and temporary mux headroom fit.
        long bytes = RecordingPresets.VideoKbps(RecordingQuality.High, 1920, 1080, 60, "h264")
            * 125L * bufferSeconds;
        try { (checkFreeSpace ?? MediaProcessing.CheckFreeSpace)(folder, bytes); }
        catch (ExportException)
        {
            return new(BeginnerSetupRecovery.Space, "There is not enough space for clips. Choose another folder.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(BeginnerSetupRecovery.Folder, "Could not check this folder. Choose another folder.");
        }
        return new(BeginnerSetupRecovery.None);
    }
}
