using Muninn.Library;
using Muninn.Media;
using Muninn.Views;

namespace Muninn.Recording;

internal sealed partial class Recorder
{
    internal Task<bool> SetRecordingFolderAsync(string expected, string folder, bool keepPrevious = true) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
            if (!TryChangeRecordingFolder(AppSettings.Current, folder, s => s.TrySave(), expected, keepPrevious)) return false;
            RecordingFolderChanged();
            return true;
        }
    });

    internal void RecordingFolderChanged()
    {
        if (_archive is not { } archive) return;
        _ = archive.WarmUpAsync(AppSettings.Current.ClipsFolder);
        if (!AppProfile.UsesDefaultDataRoot) archive.Wake();
    }

    internal Task<bool> IsRecordingDestinationHddAsync(string destination, CancellationToken token) =>
        _archive?.WarmUpAsync(destination).WaitAsync(token) ?? RecordingDestinationMedia.IsConfirmedHddAsync(destination, token);

    internal static bool TryChangeRecordingFolder(AppSettings settings, string folder, Func<AppSettings, bool> save,
        string? expected = null, bool keepPrevious = true)
    {
        if (expected != null && !SavedRecordingFolders.Paths.Equals(expected, settings.ClipsFolder)) return false;
        var plan = SavedRecordingFolders.PlanChange(settings, folder, keepPrevious);
        if (SavedRecordingFolders.Paths.Equals(settings.ClipsFolder, plan.Destination)) return true;
        if (SettingsView.CheckDestination(plan.Destination) is not null) return false;
        var previous = (settings.ClipsFolder, settings.AdditionalClipSources);
        try
        {
            (settings.ClipsFolder, settings.AdditionalClipSources) = plan;
            if (save(settings)) return true;
        }
        catch
        {
            (settings.ClipsFolder, settings.AdditionalClipSources) = previous;
            throw;
        }
        (settings.ClipsFolder, settings.AdditionalClipSources) = previous;
        return false;
    }

    internal Task<bool> RemoveRecordingSourceAsync(string expected, string source) => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
            return TryRemoveRecordingSource(AppSettings.Current, source, s => s.TrySave(), expected);
        }
    });

    internal static bool TryRemoveRecordingSource(AppSettings settings, string source, Func<AppSettings,bool> save, string expected)
    {
        if (!SavedRecordingFolders.Paths.Equals(expected, settings.ClipsFolder)) return false;
        var sources = SavedRecordingFolders.Additional(settings);
        if (!sources.Contains(source, SavedRecordingFolders.Paths)) return false;
        var before = settings.AdditionalClipSources;
        try
        {
            settings.AdditionalClipSources = sources.Where(path => !SavedRecordingFolders.Paths.Equals(path, source)).ToArray();
            if (save(settings)) return true;
        }
        catch
        {
            settings.AdditionalClipSources = before;
            throw;
        }
        settings.AdditionalClipSources = before;
        return false;
    }

    internal Task<bool> BeginSetupReviewAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
            return TryBeginSetupReview(AppSettings.Current, s => s.TrySave());
        }
    });

    // A completed user's review uses the existing persisted step, not a fresh
    // onboarding transaction. It must never arm or probe the recorder.
    internal static bool TryBeginSetupReview(AppSettings settings, Func<AppSettings, bool> save)
    {
        if (!settings.ReplayOnboardingCompleted) return false;
        if (settings.GuidedSetupStep is >= 0 and <= LastSetupStep) return true;
        return TrySetReviewStep(settings, FirstSetupStep, save);
    }

    /// <summary>The setup tour opens on display capture.</summary>
    internal const int FirstSetupStep = 6;
    /// <summary>The highest persisted setup stage ID.</summary>
    internal const int LastSetupStep = 11;

    internal static bool TryFinishSetupReview(AppSettings settings, Func<AppSettings, bool> save) =>
        settings.ReplayOnboardingCompleted && settings.GuidedSetupStep == 8 &&
        TrySetReviewStep(settings, null, save);

    private static bool TrySetReviewStep(AppSettings settings, int? step, Func<AppSettings, bool> save)
    {
        var previous = settings.GuidedSetupStep;
        settings.GuidedSetupStep = step;
        try
        {
            if (save(settings)) return true;
        }
        catch
        {
            settings.GuidedSetupStep = previous;
            throw;
        }
        settings.GuidedSetupStep = previous;
        return false;
    }

    internal Task<string?> CompleteSetupAsync() => Task.Run(() =>
    {
        string? error;
        lock (_gate)
        {
            if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return "Setup is not available.";
            var settings = AppSettings.Current;
            if (settings.ReplayOnboardingCompleted)
                return TryFinishSetupReview(settings, s => s.TrySave()) ? null : "Could not finish setup review.";
            if (settings.GuidedSetupStep != 8) return "Review all setup steps before enabling recording.";
            if (SettingsView.CheckDestination(settings.ClipsFolder) is { } folderError) return folderError;
            if (SettingsView.ValidateDisplaySetup(settings, Monitors.List()) is { } displayError) return displayError;
            var available = VideoEncoders.GetAvailableAsync().GetAwaiter().GetResult();
            var encoder = settings.RecordEncoder.Length == 0 ? RecordingPresets.DefaultEncoder(available)?.Id : settings.RecordEncoder;
            if (!CaptureEngine.IsAvailable || encoder == null || !available.Contains(encoder))
                return "No recording encoder is ready. Review video quality before finishing.";

            if (settings.RecordingEnabled && State.Error is { Length: > 0 } existingError) return existingError;
            error = CompleteSetupTransaction(settings, enabled => settings.TrySave(enabled), () =>
            {
                ApplySettingsCore();
                return State.Error;
            }, s => s.TrySave(), () => { settings.RecordingEnabled = false; ApplySettingsCore(); });
        }
        StateChanged?.Invoke(State);
        return error;
    });

    // Called under the recorder gate. A failed finish must not claim completion
    // or leave a newly enabled recorder active when persistence fails.
    internal static string? CompleteSetupTransaction(AppSettings settings, Func<bool, bool> saveMaster,
        Func<string?> apply, Func<AppSettings, bool> saveCompletion, Action stopInMemory)
    {
        if (settings.GuidedSetupStep != 8) return "Review all setup steps before enabling recording.";
        bool wasEnabled = settings.RecordingEnabled;
        var before = (settings.GuidedSetupStep, settings.ReplayOnboardingCompleted);
        string? error;
        try
        {
            if (!wasEnabled && !saveMaster(true)) return "Could not save the recording setting.";
            error = !wasEnabled ? apply() : null;
            if (error == null && SettingsView.SaveGuideCompletion(settings, saveCompletion)) return null;
            error ??= "Could not save setup completion.";
        }
        catch (Exception ex)
        {
            Log.Essential(DiagnosticCategory.Settings, "Native setup completion failed", ex);
            error = "Could not apply recording settings.";
        }
        (settings.GuidedSetupStep, settings.ReplayOnboardingCompleted) = before;
        if (!wasEnabled && settings.RecordingEnabled)
        {
            try
            {
                if (saveMaster(false)) { apply(); return error; }
            }
            catch (Exception ex) { Log.Essential(DiagnosticCategory.Settings, "Native setup rollback failed", ex); }
            stopInMemory();
            return "Recording stopped, but the off state could not be saved. Check settings file access before restarting.";
        }
        return error;
    }
}
