using Muninn.Recording.Companion;

namespace Muninn.Recording;

internal sealed partial class Recorder
{
    internal static bool TryUpdateDiscordPolicy(AppSettings settings, bool enabled, DiscordCaptureMode mode,
        string edition, Func<AppSettings, bool> save)
    {
        var before = DiscordConfiguration.FromSettings(settings);
        return TryUpdateDiscordConfiguration(settings, before,
            before with { Enabled = enabled, Mode = mode, Edition = edition }, save);
    }

    internal static bool TryUpdateDiscordConfiguration(AppSettings settings, DiscordConfiguration requested,
        Func<AppSettings, bool> save) =>
        TryUpdateDiscordConfiguration(settings, DiscordConfiguration.FromSettings(settings), requested, save);

    internal static bool TryUpdateDiscordConfiguration(AppSettings settings, DiscordConfiguration before,
        DiscordConfiguration requested, Func<AppSettings, bool> save)
    {
        if (DiscordConfiguration.FromSettings(settings) != before || requested is not { Composition: { } composition } || !Enum.IsDefined(requested.Mode))
            return false;

        bool disablingWithMigratedEdition = !requested.Enabled && requested.Edition == "" && before.Edition == "";
        if (!disablingWithMigratedEdition &&
            (requested.Edition is null || !ActivityProbe.IsSupportedEdition(requested.Edition)))
            return false;

        if (composition.DiscordMainWindowWidthPercent is
                < AppSettings.DiscordMainWidthMinimum or > AppSettings.DiscordMainWidthMaximum ||
            composition.DiscordMaxLayoutAspectRatio is not
                (AppSettings.DiscordDefaultLayoutAspectRatio or AppSettings.DiscordStandardLayoutAspectRatio) ||
            composition.DiscordPlaceholderMode is not
                (AppSettings.DiscordMessagePlaceholder or AppSettings.DiscordImagePlaceholder) ||
            composition.DiscordPlaceholderImagePath is null)
            return false;

        if (before == requested) return true;

        try
        {
            ApplyDiscordConfiguration(settings, requested);
            if (DiscordConfiguration.FromSettings(settings) == requested && save(settings)) return true;
        }
        catch
        {
            ApplyDiscordConfiguration(settings, before);
            throw;
        }

        ApplyDiscordConfiguration(settings, before);
        return false;
    }

    private static void ApplyDiscordConfiguration(AppSettings settings, DiscordConfiguration configuration)
    {
        var composition = configuration.Composition;
        if (settings.DiscordPlaceholderImagePath != composition.DiscordPlaceholderImagePath)
            settings.DiscordPlaceholderImagePath = composition.DiscordPlaceholderImagePath;

        settings.DiscordIncludeMainWindow = composition.DiscordIncludeMainWindow;
        settings.DiscordIncludePopouts = composition.DiscordIncludePopouts;
        settings.DiscordMainWindowWidthPercent = composition.DiscordMainWindowWidthPercent;
        settings.DiscordMaxLayoutAspectRatio = composition.DiscordMaxLayoutAspectRatio;
        settings.DiscordPlaceholderMode = composition.DiscordPlaceholderMode;
        settings.DiscordCloakedMirror = configuration.CloakedMirror;
        settings.DiscordBorderChoiceMade = configuration.BorderChoiceMade;
        settings.DiscordShowCaptureBorder = configuration.ShowCaptureBorder;
        (settings.DiscordCaptureEnabled, settings.DiscordCaptureMode, settings.DiscordEdition) =
            (configuration.Enabled, configuration.Mode, configuration.Edition);
    }

    internal Task<bool> RefreshDiscordCaptureBorderAsync() => Task.Run(() =>
    {
        lock (_gate)
        {
            if (AppSettings.SaveDisabled || !_discordActive || AppSettings.Current.DiscordShowCaptureBorder) return false;
            ResetDiscordObservation(stop: true);
            ClearDiscordRetry();
            ReconcilePersonal();
        }
        StateChanged?.Invoke(State);
        return true;
    });

    internal Task<bool> SetDiscordEnabledAsync(bool enabled) => SetDiscordPolicyAsync(enabled, null, null);

    internal Task<bool> SetDiscordPolicyAsync(bool enabled, DiscordCaptureMode? requestedMode, string? requestedEdition) =>
        SetDiscordConfigurationAsync(current => current with
        {
            Enabled = enabled,
            Mode = requestedMode ?? current.Mode,
            Edition = requestedEdition ?? current.Edition
        });

    internal Task<bool> SetDiscordConfigurationAsync(DiscordConfiguration requested, DiscordConfiguration? expected = null) =>
        SetDiscordConfigurationAsync(_ => requested, expected);

    private Task<bool> SetDiscordConfigurationAsync(Func<DiscordConfiguration, DiscordConfiguration> resolve, DiscordConfiguration? expected = null) =>
        Task.Run(() =>
        {
            lock (_gate)
            {
                if (!AppProfile.IsPersonal || AppSettings.SaveDisabled) return false;
                var settings = AppSettings.Current;
                var before = DiscordConfiguration.FromSettings(settings);
                if (expected != null && before != expected) return false;
                var requested = resolve(before);
                if (!TryUpdateDiscordConfiguration(settings, before, requested, s => s.TrySave())) return false;
                if (before == requested) return true;

                bool policyChanged = (before.Enabled, before.Mode, before.Edition) !=
                    (requested.Enabled, requested.Mode, requested.Edition);
                if (policyChanged) _discordManualRequested = false;

                if (policyChanged || _discordActive)
                {
                    bool primaryRunning = IsRunning && !_discordActive && _utilityActive is null;
                    ResetDiscordObservation(stop: true);
                    ClearDiscordRetry();
                    if (!primaryRunning) ReconcilePersonal();
                    if (settings.RecordingEnabled && _poll == null) StartPolling();
                }
            }

            StateChanged?.Invoke(State);
            return true;
        });
}
