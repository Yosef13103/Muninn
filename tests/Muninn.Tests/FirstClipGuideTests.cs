using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Xml.Linq;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Shell;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed class FirstClipGuideTests
{
    private static MonitorInfo Display(string device, string identity, int left = 0) =>
        new(device, "Fixture display", left, 0, 640, 360) { CaptureIdentity = identity };

    [Fact]
    public void Named_display_is_revalidated_by_identity_and_device_and_never_broadened()
    {
        var left = Display(@"\\.\DISPLAY1", "test-id-one");
        var right = Display(@"\\.\DISPLAY2", "test-id-two", 640);
        var choice = FirstClipDisplay.List([left, right]).Single(d => d.Identity == "test-id-one");
        Assert.True(choice.IsConnected([right, left]));
        Assert.False(choice.IsConnected([right]));
        Assert.False(choice.IsConnected([left with { CaptureIdentity = "changed" }]));
        Assert.False(choice.IsConnected([left with { DeviceName = @"\\.\DISPLAY3" }]));
        // A duplicated identity is ambiguous: neither copy is offered or accepted.
        Assert.Empty(FirstClipDisplay.List([left, left with { DeviceName = @"\\.\DISPLAY3" }]));
        Assert.False(choice.IsConnected([left, left with { DeviceName = @"\\.\DISPLAY3" }]));
        Assert.Empty(FirstClipDisplay.List([Display(@"\\.\DISPLAY4", "") , new MonitorInfo("", "x", 0, 0, 1, 1) { CaptureIdentity = "id" }]));
    }

    [Fact]
    public void Arming_grants_exactly_the_chosen_display_and_no_other_source()
    {
        using var profile = new GuideProfile();
        var settings = AppSettings.Load(profile.Settings);
        Assert.True(FirstClipGuideState.CanArm(settings));
        Assert.False(settings.RecordingEnabled);
        Assert.Empty(settings.AllowedRecordingDisplays);
        var quality = new RecordingQualityPreferences(720, 30, RecordingQuality.Medium, "h264_qsv");
        Assert.False(settings.TrySave(beginnerSetup: new(profile.Directory, " ", quality)));
        Assert.False(settings.RecordingEnabled);
        Assert.True(settings.TrySave(beginnerSetup: new(profile.Directory, "test-id-two", quality)));
        var loaded = AppSettings.Load(profile.Settings);
        Assert.Equal(["test-id-two"], loaded.AllowedRecordingDisplays);
        Assert.False(loaded.AllowRecordingDisplaysByDefault);
        Assert.Equal(AutomaticGameCaptureSource.GameWindowOnly, loaded.AutomaticGameCaptureSource);
        Assert.False(loaded.DesktopCaptureEnabled);
        Assert.False(loaded.DiscordCaptureEnabled);
        Assert.False(loaded.Camera.Enabled);
        Assert.False(loaded.RecordMic);
        Assert.True(loaded.UseAudioEndpoints);
        Assert.Empty(loaded.EndpointTracks);
        Assert.True(loaded.RecordingEnabled);
        Assert.True(loaded.ReplayOnboardingCompleted);
        Assert.False(loaded.ShouldShowFirstClipGuide);
        Assert.Equal(quality, RecordingQualityPreferences.Read(loaded));
    }

    [Fact]
    public void Arming_keeps_audio_and_microphone_choices_the_person_made()
    {
        using var profile = new GuideProfile();
        var settings = AppSettings.Load(profile.Settings);
        settings.RecordMic = true;
        settings.UseAudioEndpoints = true;
        settings.EndpointTracks = [new EndpointTrack(EndpointFlow.Playback, "fixture-endpoint", "Fixture output")];
        Assert.True(FirstClipGuideState.CanArm(settings));
        Assert.True(settings.TrySave(beginnerSetup: new(profile.Directory, "test-id-one", FirstClipGuideState.Factory)));
        var loaded = AppSettings.Load(profile.Settings);
        Assert.True(loaded.RecordMic);
        Assert.Single(loaded.EndpointTracks);
    }

    [Fact]
    public void Returning_upgraded_and_customised_profiles_are_never_armed_by_the_guide()
    {
        using var profile = new GuideProfile();
        var fresh = AppSettings.Load(profile.Settings);
        foreach (Action<AppSettings> customise in new Action<AppSettings>[]
        {
            s => s.AllowedRecordingDisplays = ["prior-choice"],
            s => s.AllowRecordingDisplaysByDefault = true,
            s => s.PersistentDesktopDisplay = "prior-desktop",
            s => s.DiscordCaptureEnabled = true,
            s => s.AutomaticGameCaptureSource = AutomaticGameCaptureSource.AllowDisplayFallback,
            s => s.LegacyMigrationReview = true,
        })
        {
            var s = AppSettings.Load(profile.Settings);
            customise(s);
            Assert.False(FirstClipGuideState.CanArm(s));
            Assert.False(s.TrySave(beginnerSetup: new(profile.Directory, "test-id-one", FirstClipGuideState.Factory)));
            Assert.False(s.RecordingEnabled);
        }
        Assert.True(FirstClipGuideState.CanArm(fresh));
    }

    [Fact]
    public void Recommendation_replaces_only_the_untouched_factory_quality()
    {
        var recommended = new RecordingQualityPreferences(1080, 60, RecordingQuality.High, "h264_nvenc");
        var chosen = new RecordingQualityPreferences(1440, 120, RecordingQuality.Ultra, "hevc_nvenc");
        Assert.Equal(recommended, FirstClipGuideState.QualityToArm(FirstClipGuideState.Factory, recommended));
        Assert.Equal(chosen, FirstClipGuideState.QualityToArm(chosen, recommended));
        Assert.Equal(FirstClipGuideState.Factory, RecordingQualityPreferences.Read(new AppSettings()));
    }

    [Fact]
    public void Readiness_is_never_reported_ready_without_running_buffer_epoch_and_registered_shortcut()
    {
        var state = new RecorderState(false, null, "", [], []) { Mode = RecordingMode.GameTriggered };
        Hotkey registered = new(1, 0x79);
        Assert.Equal(FirstClipReadiness.Off, NativeWindow.ReadinessOf(false, state with { Running = true, ReadyEpoch = 5 }, registered));
        Assert.Equal(FirstClipReadiness.NeedsTarget, NativeWindow.ReadinessOf(true, state, registered));
        Assert.Equal(FirstClipReadiness.DisplayNotAllowed, NativeWindow.ReadinessOf(true, state with { DisplayDenied = true }, registered));
        Assert.Equal(FirstClipReadiness.Filling, NativeWindow.ReadinessOf(true, state with { Running = true }, registered));
        Assert.Equal(FirstClipReadiness.Filling, NativeWindow.ReadinessOf(true, state with { Running = true, ReadyEpoch = 5, Mode = RecordingMode.Recovering }, registered));
        Assert.Equal(FirstClipReadiness.ShortcutMissing, NativeWindow.ReadinessOf(true, state with { Running = true, ReadyEpoch = 5 }, null));
        Assert.Equal(FirstClipReadiness.ShortcutMissing, NativeWindow.ReadinessOf(true, state with { Running = true, ReadyEpoch = 5 }, new Hotkey(0, 0)));
        Assert.Equal(FirstClipReadiness.Failed, NativeWindow.ReadinessOf(true, state with { Running = true, ReadyEpoch = 5, Error = "Unable" }, registered));
        Assert.Equal(FirstClipReadiness.Failed, NativeWindow.ReadinessOf(true, state with { Mode = RecordingMode.Unavailable }, registered));
        Assert.Equal(FirstClipReadiness.Ready, NativeWindow.ReadinessOf(true, state with { Running = true, ReadyEpoch = 5 }, registered));
        Assert.True(NativeWindow.BeginnerCanSave(state with { Running = true, ReadyEpoch = 5 }, registered));
        Assert.False(NativeWindow.BeginnerCanSave(state with { Running = true, ReadyEpoch = 5 }, null));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(3, 3)]
    [InlineData(6, 6)]
    [InlineData(99, 0)]
    public void Saved_guide_step_is_bounded(int saved, int step) => Assert.Equal((FirstClipGuideStep)step, FirstClipGuideState.Step(saved));

    [Fact]
    public void Explore_progress_is_bounded_resumable_and_independent()
    {
        Assert.Equal(ExploreStop.Overview, FirstClipGuideState.Stop(-4));
        Assert.Equal(ExploreStop.Overview, FirstClipGuideState.Stop(40));
        Assert.Equal(ExploreStop.OverlapJoin, FirstClipGuideState.Stop(2));
        int seen = FirstClipGuideState.MarkSeen(0, ExploreStop.Overview);
        Assert.Equal(0, seen);
        Assert.Equal(ExploreStop.AutoFrame, FirstClipGuideState.NextUnseen(seen));
        seen = FirstClipGuideState.MarkSeen(seen, ExploreStop.AutoFrame);
        seen = FirstClipGuideState.MarkSeen(seen, ExploreStop.EditExport);
        Assert.Equal(2, FirstClipGuideState.SeenCount(seen));
        Assert.Equal(ExploreStop.OverlapJoin, FirstClipGuideState.NextUnseen(seen));
        Assert.Equal(1, FirstClipGuideState.SeenCount(1 | 1 << 20)); // unknown bits from a newer build are ignored
        seen = FirstClipGuideState.MarkSeen(seen, ExploreStop.OverlapJoin);
        Assert.Equal(ExploreStop.Overview, FirstClipGuideState.NextUnseen(seen));

        using var profile = new GuideProfile();
        var settings = AppSettings.Load(profile.Settings);
        Assert.True(settings.TrySave());
        string before = File.ReadAllText(profile.Settings);
        Assert.DoesNotContain("Explore", before);
        Assert.DoesNotContain("FirstClipGuide", before);
        settings.ExploreGuideStep = 2;
        settings.ExploreStopsSeen = seen;
        Assert.True(settings.TrySave());
        var resumed = AppSettings.Load(profile.Settings);
        Assert.Equal(ExploreStop.OverlapJoin, FirstClipGuideState.Stop(resumed.ExploreGuideStep));
        Assert.Equal(0, resumed.FirstClipGuideStep);
        Assert.False(resumed.RecordingEnabled);
        Assert.Empty(resumed.AllowedRecordingDisplays);
        Assert.True(resumed.ShouldShowFirstClipGuide);
    }

    [Fact]
    public void Older_profile_without_guide_fields_loads_unchanged()
    {
        using var profile = new GuideProfile();
        File.WriteAllText(profile.Settings, """{"BufferSeconds":90,"BeginnerSetupPending":true}""");
        var settings = AppSettings.Load(profile.Settings);
        Assert.Equal(0, settings.FirstClipGuideStep);
        Assert.Equal(0, settings.ExploreGuideStep);
        Assert.Equal(0, settings.ExploreStopsSeen);
        Assert.False(settings.FirstClipGuideDeferred);
        Assert.Equal(90, settings.BufferSeconds);
    }

    private static string SourceRoot([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));

    private static string[] GuideSources() =>
    [
        Path.Combine(SourceRoot(), "src", "Muninn", "NativeUi", "NativeWindow.BeginnerSetup.cs"),
        Path.Combine(SourceRoot(), "src", "Muninn", "NativeUi", "NativeWindow.Guides.cs"),
        Path.Combine(SourceRoot(), "src", "Muninn", "NativeUi", "NativeWindow.Explore.cs"),
        Path.Combine(SourceRoot(), "src", "Muninn", "NativeUi", "NativeWindow.GuideArt.cs"),
    ];

    [Fact]
    public void Every_guide_string_is_a_catalog_sentence_with_matching_plurals_and_placeholders()
    {
        var catalog = XDocument.Load(Path.Combine(SourceRoot(), "src", "Muninn", "NativeUi", "GuideStrings.resx"))
            .Root!.Elements("data").ToDictionary(e => (string)e.Attribute("name")!, e => (string)e.Element("value")!);
        string code = string.Concat(GuideSources().Select(File.ReadAllText));
        var used = Regex.Matches(code, "\"((?:guide|explore)\\.[a-z0-9.\\-]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        var plural = Regex.Matches(code, "GuideText\\.Plural\\(\"([a-z0-9.\\-]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        foreach (var key in used)
        {
            if (plural.Contains(key))
            {
                Assert.True(catalog.ContainsKey(key + ".one"), key + ".one");
                Assert.True(catalog.ContainsKey(key + ".other"), key + ".other");
                Assert.Equal(Placeholders(catalog[key + ".one"]), Placeholders(catalog[key + ".other"]));
            }
            else Assert.True(catalog.ContainsKey(key), key);
        }
        Assert.All(catalog, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value), entry.Key));
        // The embedded catalog resolves, so a missing key would be visible, never silently English-in-code.
        UiText.Culture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(catalog.Count, GuideText.Keys().Count);
            Assert.Equal("Review setup", GuideText.Get("guide.welcome.review"));
            Assert.Equal("Last 1 minute", GuideText.Plural("guide.replay.minutes", 1));
            Assert.Equal("Last 2 minutes", GuideText.Plural("guide.replay.minutes", 2));
            Assert.Equal("guide.not-a-key", GuideText.Get("guide.not-a-key"));
        }
        finally { UiText.Culture = null; }

        static string[] Placeholders(string text) =>
            Regex.Matches(text, "\\{(\\d+)").Select(m => m.Groups[1].Value).Distinct().Order().ToArray();
    }

    [Fact]
    public void Guide_sources_use_tokens_catalog_text_and_the_single_border_consent_source()
    {
        foreach (var file in GuideSources())
        {
            string code = File.ReadAllText(file);
            string name = Path.GetFileName(file);
            Assert.DoesNotMatch("#[0-9A-Fa-f]{6}\\b", code);
            Assert.DoesNotMatch("\\b(Colors|Brushes)\\.", code);
            Assert.DoesNotMatch("Color\\.FromA?Rgb", code);
            // Whole catalog sentences only: no joined fragments or interpolated user-visible text.
            Assert.DoesNotMatch("GuideText\\.\\w+\\([^;]*\\)\\s*\\+", code);
            Assert.DoesNotMatch("\\$\"", code);
            // Border consent stays in its existing one-time offer and Settings; the guide never asks Windows.
            Assert.DoesNotContain("ReadDiscordBorderPermission", code);
            Assert.DoesNotContain("ApplyWindowsCaptureBorderChoiceAsync", code);
            // Only the recorder transaction grants a display, and only the one that was chosen.
            Assert.DoesNotContain("AllowedRecordingDisplays =", code);
            Assert.DoesNotContain("RecordMic =", code);
            Assert.True(code.Contains("GuideText.") || name == "NativeWindow.Guides.cs", name);
        }
        string explore = File.ReadAllText(GuideSources()[2]);
        // The tour writes no files and starts nothing.
        foreach (var forbidden in new[] { "File.", "Directory.", "Process.Start", "Recorder.Instance", "App.Host", "RequestRecording", "Export(" })
            Assert.DoesNotContain(forbidden, explore);
    }

    [Fact]
    public Task Explore_tour_is_keyboard_complete_unclipped_and_changes_only_its_own_progress() => NativeOverlayTests.Sta(() =>
    {
        bool saveDisabled = AppSettings.SaveDisabled;
        AppSettings.SaveDisabled = true;
        var settings = AppSettings.Current;
        var (step, seen) = (settings.ExploreGuideStep, settings.ExploreStopsSeen);
        string recording = RecordingSnapshot(settings);
        var displays = NativeWindow.ExploreDisplays;
        // Auto Frame picks its sample from display geometry: ultrawide PCs see 21:9, others a 4:3 game on 16:9.
        var variants = new (MonitorInfo[] Displays, string Note)[]
        {
            ([new MonitorInfo(@"\\.\DISPLAY1", "Wide", 0, 0, 3440, 1440)], "explore.autoframe.note"),
            ([new MonitorInfo(@"\\.\DISPLAY1", "Standard", 0, 0, 1920, 1080)], "explore.autoframe.note.standard"),
        };
        try
        {
            settings.ExploreGuideStep = 0;
            settings.ExploreStopsSeen = 0;
            var window = new NativeWindow();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            foreach (var variant in variants)
            foreach (double scale in new[] { 1.0, 2.0 })
            foreach (double width in new[] { 1200.0, 360.0 })
            {
                NativeWindow.ExploreDisplays = () => variant.Displays;
                (settings.ExploreGuideStep, settings.ExploreStopsSeen) = (0, 0);
                bool sampled = false;
                var surface = (ScrollViewer)typeof(NativeWindow).GetMethod("BuildExploreGuide", flags)!.Invoke(window, [])!;
                var host = new Border { Child = surface, LayoutTransform = new ScaleTransform(scale, scale) };
                host.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/Design.xaml", UriKind.Relative) });
                void Layout() { host.Measure(new Size(width, 900)); host.Arrange(new Rect(0, 0, width, 900)); host.UpdateLayout(); }
                Layout();
                for (int stop = 0; stop <= 3; stop++)
                {
                    var controls = Walk(surface).OfType<Control>().Where(c => c.Focusable && Shown(c) && c.IsEnabled && c is not ScrollViewer).ToArray();
                    Assert.NotEmpty(controls);
                    foreach (var control in controls)
                    {
                        string id = AutomationProperties.GetAutomationId(control);
                        string label = AutomationProperties.GetName(control);
                        Assert.False(string.IsNullOrWhiteSpace(label), id);
                        Assert.DoesNotMatch("^(guide|explore)\\.", label);
                        Assert.NotNull(control.FocusVisualStyle);
                        // The ring reaches NativeFocusRing.Reach past the control; it must stay inside the viewport horizontally.
                        var bounds = control.TransformToAncestor(surface).TransformBounds(new Rect(control.RenderSize));
                        Assert.True(bounds.Left >= NativeFocusRing.Reach - 0.5, $"{id} left {bounds.Left} at {width}/{scale}");
                        Assert.True(bounds.Right <= surface.ViewportWidth - NativeFocusRing.Reach + 0.5, $"{id} right {bounds.Right} of {surface.ViewportWidth} at {width}/{scale}");
                    }
                    Assert.True(surface.ExtentWidth <= surface.ViewportWidth + 0.5, $"no horizontal overflow at {width}/{scale}");
                    if (stop == 1)
                    {
                        Assert.Contains(Walk(surface).OfType<TextBlock>(), t => t.Text == GuideText.Get(variant.Note).ToUpper(GuideText.Ui));
                        sampled = true;
                    }
                    var next = controls.OfType<Button>().FirstOrDefault(b => AutomationProperties.GetAutomationId(b) is "ExploreResume" or "ExploreNext");
                    if (next == null) break;
                    next.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Layout();
                }
                // Every interactive sample control works without touching anything outside the tour.
                foreach (var toggle in Walk(surface).OfType<ToggleButton>().ToArray()) toggle.IsChecked = true;
                foreach (var button in Walk(surface).OfType<Button>().Where(b => AutomationProperties.GetAutomationId(b) is "ExploreOverlapToggle" or "ExploreExport").ToArray())
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.True(sampled, $"Auto Frame shown at {width}/{scale}");
                host.Child = null;
            }
            Assert.Equal(7, settings.ExploreStopsSeen);
            Assert.Equal(recording, RecordingSnapshot(settings));
        }
        finally
        {
            (settings.ExploreGuideStep, settings.ExploreStopsSeen) = (step, seen);
            NativeWindow.ExploreDisplays = displays;
            AppSettings.SaveDisabled = saveDisabled;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void Auto_frame_sample_is_ultrawide_only_when_a_display_is_two_to_one_or_wider()
    {
        static MonitorInfo Display(int width, int height) => new(@"\\.\DISPLAY1", "Sample", 0, 0, width, height);
        Assert.False(FirstClipGuideState.HasUltrawide([]));
        Assert.False(FirstClipGuideState.HasUltrawide([Display(1920, 1080), Display(2560, 1600), Display(1080, 1920)]));
        Assert.False(FirstClipGuideState.HasUltrawide([Display(3440, 0)]));
        Assert.True(FirstClipGuideState.HasUltrawide([Display(1920, 1080), Display(3440, 1440)]));
        Assert.True(FirstClipGuideState.HasUltrawide([Display(2560, 1080)]));
        Assert.True(FirstClipGuideState.HasUltrawide([Display(5120, 1440)]));
    }

    private sealed class FakeHost
    {
        internal RecorderState State = new(false, null, "", [], []) { Mode = RecordingMode.Armed };
        internal Hotkey? Registered;
        internal MonitorInfo[] Monitors = [Display(@"\\.\DISPLAY1", "test-id-one"), Display(@"\\.\DISPLAY2", "test-id-two", 640)];
        internal readonly List<(string Folder, Hotkey Shortcut, FirstClipDisplay Display)> Arms = [];
        internal BeginnerSetupResult Next = new(BeginnerSetupRecovery.None);
        internal int TurnOns;
        internal FirstClipHost Port(AppSettings settings) => new(() => true, () => new Hotkey(1, 0x79), () => Registered, () => State,
            () => Monitors,
            (folder, shortcut, display, _) =>
            {
                Arms.Add((folder, shortcut, display));
                // The real transaction is covered above; here only its observable outcome is simulated in memory.
                if (Next.Accepted) (settings.RecordingEnabled, settings.ReplayOnboardingCompleted) = (true, true);
                return Task.FromResult(Next);
            },
            () => { TurnOns++; return Task.FromResult(true); });
    }

    [Fact]
    public Task Setup_guide_drives_review_and_automatic_paths_with_one_named_display_and_truthful_results() => NativeOverlayTests.Sta(async () =>
    {
        bool saveDisabled = AppSettings.SaveDisabled;
        AppSettings.SaveDisabled = true;
        var settings = AppSettings.Current;
        var saved = (settings.BeginnerSetupPending, settings.LegacyMigrationReview, settings.RecordingEnabled, settings.ReplayOnboardingCompleted,
            settings.FirstClipGuideStep, settings.FirstClipGuideDeferred, settings.AllowedRecordingDisplays, settings.AllowRecordingDisplaysByDefault,
            settings.DiscordCaptureEnabled, settings.PersistentDesktopDisplay, settings.AutomaticGameCaptureSource);
        try
        {
            (settings.BeginnerSetupPending, settings.LegacyMigrationReview, settings.RecordingEnabled, settings.ReplayOnboardingCompleted) = (true, false, false, false);
            (settings.FirstClipGuideStep, settings.AllowedRecordingDisplays, settings.AllowRecordingDisplaysByDefault) = (0, [], false);
            (settings.DiscordCaptureEnabled, settings.PersistentDesktopDisplay) = (false, "");
            settings.AutomaticGameCaptureSource = AutomaticGameCaptureSource.GameWindowOnly;
            Assert.True(FirstClipGuideState.CanArm(settings));
            var window = new NativeWindow();
            var fake = new FakeHost();
            var build = typeof(NativeWindow).GetMethod("BuildBeginnerSetup", BindingFlags.Instance | BindingFlags.NonPublic)!;
            ScrollViewer surface = null!;
            var host = new Border();
            host.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/Design.xaml", UriKind.Relative) });
            void Open(double width = 1200, double scale = 1)
            {
                surface = (ScrollViewer)build.Invoke(window, [fake.Port(settings)])!;
                host.Child = surface;
                host.LayoutTransform = new ScaleTransform(scale, scale);
                Layout(width);
            }
            void Layout(double width = 1200) { host.Measure(new Size(width, 900)); host.Arrange(new Rect(0, 0, width, 900)); host.UpdateLayout(); }
            T Find<T>(string id) where T : FrameworkElement =>
                Walk(surface).OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == id);
            bool Has(string id) => Walk(surface).OfType<FrameworkElement>().Any(e => AutomationProperties.GetAutomationId(e) == id && Shown(e));
            void Click(string id) { Find<Button>(id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Layout(); }
            string Status() => AutomationProperties.GetName(Find<TextBlock>("BeginnerSetupStatus"));

            // Welcome: both setup paths, the optional tour and a non-destructive exit; recording stated as off.
            Open();
            foreach (var id in new[] { "BeginnerSetupReview", "BeginnerSetupSkip", "BeginnerSetupExplore", "BeginnerSetupLater", "BeginnerSetupClose" })
                Assert.True(Has(id), id);
            Assert.Contains("Recording is off", Status());
            AssertLayout(surface, "welcome");

            // Automatic with two displays: nothing is preselected and the primary stays unavailable.
            Click("BeginnerSetupSkip");
            Assert.Equal((int)FirstClipGuideStep.Automatic, settings.FirstClipGuideStep);
            var submit = Find<Button>("BeginnerSetupSubmit");
            Assert.False(submit.IsEnabled);
            Assert.All(Walk(surface).OfType<RadioButton>(), r => Assert.False(r.IsChecked));
            Walk(surface).OfType<RadioButton>().Single(r => AutomationProperties.GetAutomationId(r) == "BeginnerSetupDisplay.DISPLAY2").IsChecked = true;
            Layout();
            submit = Find<Button>("BeginnerSetupSubmit");
            Assert.True(submit.IsEnabled);
            Assert.Contains(fake.Monitors[1].Label, AutomationProperties.GetName(submit));

            // A display that changed before commit is refused and the choice is cleared, never broadened.
            fake.Next = new(BeginnerSetupRecovery.Display);
            Click("BeginnerSetupSubmit");
            await Settle();
            Assert.Equal("test-id-two", Assert.Single(fake.Arms).Display.Identity);
            Assert.Contains("Blocking", Status());
            Assert.False(settings.RecordingEnabled);
            Assert.False(Find<Button>("BeginnerSetupSubmit").IsEnabled);

            // Review path: five steps, optional sound can be skipped, the check needs a chosen display.
            Click("BeginnerSetupReviewInstead");
            Assert.Equal((int)FirstClipGuideStep.Records, settings.FirstClipGuideStep);
            Assert.True(Has("BeginnerSetupFolder"));
            Click("BeginnerSetupNext");
            Assert.True(Has("BeginnerSetupBorderSettings"));
            Click("BeginnerSetupNext");
            Assert.True(Has("BeginnerSetupSkipStep"));
            Click("BeginnerSetupSkipStep");
            Assert.True(Has("BeginnerSetupChangeShortcut"));
            Click("BeginnerSetupNext");
            Assert.Equal((int)FirstClipGuideStep.Check, settings.FirstClipGuideStep);
            Assert.False(Find<Button>("BeginnerSetupSubmit").IsEnabled);
            Click("BeginnerSetupChooseDisplay");
            Walk(surface).OfType<RadioButton>().Single(r => AutomationProperties.GetAutomationId(r) == "BeginnerSetupDisplay.DISPLAY1").IsChecked = true;
            Click("BeginnerSetupNext");
            Click("BeginnerSetupNext");
            Click("BeginnerSetupNext");
            AssertLayout(surface, "check");

            // Arming succeeds: the result is truthful as the recorder state changes, and only ready once all hold.
            fake.Next = new(BeginnerSetupRecovery.None);
            Click("BeginnerSetupSubmit");
            await Settle();
            Assert.Equal("test-id-one", fake.Arms[^1].Display.Identity);
            Assert.Contains("Open a supported game", Status());
            fake.State = fake.State with { Running = true, Mode = RecordingMode.GameTriggered };
            Open(); // a fresh view reads the same live state the timer polls
            Assert.Contains("filling", Status());
            fake.State = fake.State with { ReadyEpoch = 3 };
            Open(); // a fresh view reads the same live state the timer polls
            Assert.Contains("Warning", Status());
            Assert.True(Has("BeginnerSetupShortcutSettings"));
            fake.Registered = new Hotkey(1, 0x79);
            Open(); // a fresh view reads the same live state the timer polls
            Assert.StartsWith("Ready", Status());
            Assert.True(Has("BeginnerSetupOpenClips"));
            fake.State = fake.State with { Error = "Fixture failure" };
            Open(); // a fresh view reads the same live state the timer polls
            Assert.Contains("Blocking", Status());

            // Upgraded profiles keep everything; only an explicit turn-on with kept settings is offered.
            (settings.RecordingEnabled, settings.ReplayOnboardingCompleted, settings.LegacyMigrationReview) = (false, false, true);
            settings.AllowedRecordingDisplays = [];
            Open(360, 2);
            Assert.False(Has("BeginnerSetupSubmit"));
            Assert.False(Has("BeginnerSetupSkip"));
            AssertLayout(surface, "kept 360px 200%");
            Click("BeginnerSetupTurnOnKept");
            await Settle();
            Assert.Equal(1, fake.TurnOns);
            Assert.Equal(2, fake.Arms.Count);
        }
        finally
        {
            (settings.BeginnerSetupPending, settings.LegacyMigrationReview, settings.RecordingEnabled, settings.ReplayOnboardingCompleted,
                settings.FirstClipGuideStep, settings.FirstClipGuideDeferred, settings.AllowedRecordingDisplays, settings.AllowRecordingDisplaysByDefault,
                settings.DiscordCaptureEnabled, settings.PersistentDesktopDisplay, settings.AutomaticGameCaptureSource) = saved;
            AppSettings.SaveDisabled = saveDisabled;
        }
    });

    [Fact]
    public Task Automatic_setup_with_one_display_names_it_on_a_single_explicit_action() => NativeOverlayTests.Sta(() =>
    {
        bool saveDisabled = AppSettings.SaveDisabled;
        AppSettings.SaveDisabled = true;
        var settings = AppSettings.Current;
        var saved = (settings.BeginnerSetupPending, settings.FirstClipGuideStep, settings.RecordingEnabled, settings.ReplayOnboardingCompleted, settings.LegacyMigrationReview,
            settings.AllowedRecordingDisplays, settings.AllowRecordingDisplaysByDefault, settings.DiscordCaptureEnabled, settings.PersistentDesktopDisplay, settings.AutomaticGameCaptureSource);
        try
        {
            (settings.BeginnerSetupPending, settings.FirstClipGuideStep, settings.RecordingEnabled, settings.ReplayOnboardingCompleted, settings.LegacyMigrationReview) =
                (true, (int)FirstClipGuideStep.Automatic, false, false, false);
            (settings.AllowedRecordingDisplays, settings.AllowRecordingDisplaysByDefault, settings.DiscordCaptureEnabled, settings.PersistentDesktopDisplay) = ([], false, false, "");
            settings.AutomaticGameCaptureSource = AutomaticGameCaptureSource.GameWindowOnly;
            Assert.True(FirstClipGuideState.CanArm(settings));
            var fake = new FakeHost();
            fake.Monitors = [fake.Monitors[0]];
            var surface = (ScrollViewer)typeof(NativeWindow).GetMethod("BuildBeginnerSetup", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(new NativeWindow(), [fake.Port(settings)])!;
            var host = new Border { Child = surface };
            host.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/Design.xaml", UriKind.Relative) });
            host.Measure(new Size(1200, 900));
            host.Arrange(new Rect(0, 0, 1200, 900));
            host.UpdateLayout();
            var submit = Walk(surface).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "BeginnerSetupSubmit");
            Assert.True(submit.IsEnabled);
            Assert.Contains(fake.Monitors[0].Label, AutomationProperties.GetName(submit));
            Assert.Empty(fake.Arms);
            Assert.False(settings.RecordingEnabled);
            Assert.Empty(settings.AllowedRecordingDisplays);
        }
        finally
        {
            (settings.BeginnerSetupPending, settings.FirstClipGuideStep, settings.RecordingEnabled, settings.ReplayOnboardingCompleted, settings.LegacyMigrationReview,
                settings.AllowedRecordingDisplays, settings.AllowRecordingDisplaysByDefault, settings.DiscordCaptureEnabled, settings.PersistentDesktopDisplay, settings.AutomaticGameCaptureSource) = saved;
            AppSettings.SaveDisabled = saveDisabled;
        }
        return Task.CompletedTask;
    });

    private static async Task Settle(int milliseconds = 50)
    {
        await Task.Delay(milliseconds);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static void AssertLayout(ScrollViewer surface, string label)
    {
        var controls = Walk(surface).OfType<Control>().Where(c => c.Focusable && Shown(c) && c is not ScrollViewer).ToArray();
        Assert.NotEmpty(controls);
        foreach (var control in controls)
        {
            string id = AutomationProperties.GetAutomationId(control);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)), $"{label}: {id}");
            Assert.DoesNotMatch("^(guide|explore)\\.", AutomationProperties.GetName(control));
            Assert.NotNull(control.FocusVisualStyle);
            var bounds = control.TransformToAncestor(surface).TransformBounds(new Rect(control.RenderSize));
            Assert.True(bounds.Left >= NativeFocusRing.Reach - 0.5 && bounds.Right <= surface.ViewportWidth - NativeFocusRing.Reach + 0.5,
                $"{label}: {id} {bounds} in {surface.ViewportWidth}");
        }
        Assert.True(surface.ExtentWidth <= surface.ViewportWidth + 0.5, $"{label}: horizontal overflow");
    }

    private static string RecordingSnapshot(AppSettings s) => string.Join("|", s.RecordingEnabled, s.ReplayOnboardingCompleted,
        string.Join(",", s.AllowedRecordingDisplays), s.AllowRecordingDisplaysByDefault, s.DesktopCaptureEnabled, s.DiscordCaptureEnabled,
        s.RecordMic, s.UseAudioEndpoints, s.EndpointTracks.Count, s.ClipsFolder, RecordingQualityPreferences.Read(s), s.BufferSeconds,
        s.FirstClipGuideStep, s.FirstClipGuideDeferred, s.OverlapMode);

    // Offscreen trees have no presentation source, so IsVisible is false; check the Visibility chain instead.
    private static bool Shown(DependencyObject element)
    {
        for (var e = element; e != null; e = VisualTreeHelper.GetParent(e))
            if (e is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Walk(child)) yield return nested;
        }
    }

    private sealed class GuideProfile : IDisposable
    {
        private readonly bool saveDisabled = AppSettings.SaveDisabled;
        internal string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("muninn-guide-").FullName;
        internal GuideProfile() => AppSettings.SaveDisabled = false;
        internal string Settings => Path.Combine(Directory, "settings.json");
        public void Dispose()
        {
            AppSettings.SaveDisabled = saveDisabled;
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
