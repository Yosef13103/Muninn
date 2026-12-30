using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Muninn.NativeUi;
using Muninn.Recording;
using Muninn.Shell;
using Muninn.Themes;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using ShapePath = System.Windows.Shapes.Path;

namespace Muninn.Tests;

[Collection("Exclusive routing settings file")]
public sealed class NativeSettingsAcceptanceRecTests
{
    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var element in Walk(child)) yield return element;
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Walk(root).OfType<T>().Single(e => AutomationProperties.GetAutomationId(e) == id);

    private static void Click(DependencyObject root, string id) =>
        Find<Button>(root, id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static NativeSettingsView View(Action? games = null, string theme = "Dark")
    {
        var model = new NativeSettingsModel(theme, false, 1, "Watch", 60, [30, 60], "Separate", ["Separate"]);
        var view = new NativeSettingsView(model, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, _ => {}, games);
        view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/Design.xaml", UriKind.Relative) });
        view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Muninn;component/NativeUi/SettingsControls.xaml", UriKind.Relative) });
        var document = new ThemeDocument(theme, ThemePalette.Get(theme == "Custom" ? ThemeChoice.Slate : ThemeResources.ThemeChoiceFrom(theme)));
        var legacy = new ResourceDictionary();
        new ThemeResources().ApplyPreview(legacy, document, false);
        view.Resources.MergedDictionaries.Add(legacy);
        foreach (var (key, brush) in NativeThemePreferences.BrushesFor(document)) view.Resources[key] = brush;
        view.Background = (Brush)view.Resources["Panel"];
        return view;
    }

    private static Task Sta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static void Arrange(FrameworkElement view, int width)
    {
        for (int pass = 0; pass < 4; pass++)
        {
            view.Measure(new Size(width, 900));
            view.Arrange(new Rect(0, 0, width, 900));
            view.UpdateLayout();
        }
    }

    // An offscreen tree has no PresentationSource and IsVisible is false even
    // when every ancestor participates in layout. Verify the visibility chain
    // plus arranged bounds and actual rendered output instead.
    private static bool VisibleLayout(FrameworkElement element)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        for (DependencyObject? node = element; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    private static void Render(FrameworkElement view, string name, int width)
    {
        string? output = Environment.GetEnvironmentVariable("MUNINN_AC_REC_EVIDENCE");
        if (output == null) return;
        var bitmap = new RenderTargetBitmap(width, 900, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(output, name + ".png"));
        png.Save(file);
    }

    [Fact]
    public async Task S05_directional_arrow_and_standard_button_invoke_keep_navigation_in_existing_workspace_callback()
    {
        await Sta(() =>
        {
            Assert.False(NativeWindow.LiveRecorderAllowed);
            foreach (string theme in new[] { "Dark", "Light", "Onyx", "Custom" })
            {
                int invokes = 0;
                var view = View(() => invokes++, theme);
                var games = Find<Button>(view, "SettingsCategory:games");
                var arrow = Find<ShapePath>(view, "GamesWorkspaceArrow");
                Assert.True(games.Focusable && games.IsEnabled && games.IsTabStop);
                Assert.Equal("Games & apps", AutomationProperties.GetName(games));
                Assert.Contains("this Muninn window", AutomationProperties.GetHelpText(games));
                Assert.False(arrow.IsHitTestVisible);
                Assert.Equal(Dock.Right, DockPanel.GetDock(arrow));
                foreach (int width in new[] { 1500, 864 })
                {
                    Arrange(view, width);
                    if (width == 864) { Click(view, "SettingsCategories"); Arrange(view, width); }
                    Assert.True(VisibleLayout(games), $"Games layout {theme}/{width}");
                    Assert.True(arrow.ActualWidth >= 12 && arrow.ActualHeight >= 12);
                    Assert.NotNull(arrow.Stroke);
                    var rect = arrow.TransformToAncestor(games).TransformBounds(new Rect(arrow.RenderSize));
                    Assert.True(rect.Left >= 0 && rect.Right <= games.ActualWidth + 1);
                    var title = Walk(games).OfType<TextBlock>().Single(t => t.Text == "Games & apps");
                    Assert.True(title.ActualWidth > 40);
                    Assert.True(title.TransformToAncestor(games).TransformBounds(new Rect(title.RenderSize)).Right <= rect.Left + 1);
                    Render(view, $"S05-{theme}-{width}", width);
                }
                // Routed Click is the shared WPF activation used by mouse and keyboard;
                // UIA Invoke additionally exercises the actual button's standard peer.
                Click(view, "SettingsCategory:games");
                Assert.Equal(1, invokes);
                var peer = new ButtonAutomationPeer(games);
                var invoke = Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke));
                invoke.Invoke();
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Assert.Equal(2, invokes);
                games.IsEnabled = false;
                Click(view, "SettingsCategory:games");
                Assert.Equal(2, invokes);
            }
            var unavailable = View();
            var disabled = Find<Button>(unavailable, "SettingsCategory:games");
            Assert.False(disabled.IsEnabled);
        });
    }

    [Fact]
    public async Task S01_R02_external_player_actual_controls_persist_reload_validate_and_rollback()
    {
        await Sta(() =>
        {
            Assert.True(AppSettings.SaveDisabled);
            Assert.False(NativeWindow.LiveRecorderAllowed);
            string path = Path.GetFullPath(AppSettings.FilePath);
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), path, StringComparison.OrdinalIgnoreCase);
            byte[]? old = File.Exists(path) ? File.ReadAllBytes(path) : null;
            var folder = Directory.CreateTempSubdirectory("ac-rec-player-");
            string custom = Path.Combine(folder.FullName, "fixture player.exe");
            string vlc = Path.Combine(folder.FullName, "vlc.exe");
            string clip = Path.Combine(folder.FullName, "fixture clip.mp4");
            File.WriteAllText(custom, "fixture, never executed");
            File.WriteAllText(vlc, "fixture, never executed");
            File.WriteAllText(clip, "fixture, never opened");
            try
            {
                var settings = new AppSettings();
                string? chosen = custom, discovered = null;
                int browsing = 0, discovery = 0, saves = 0;
                var view = View();
                var panel = view.CreateExternalPlayerPanel(settings,
                    () => { browsing++; return chosen; }, () => { discovery++; return discovered; },
                    requested => NativeSettingsView.TryExternalPlayerPreference(settings, requested,
                        () => { saves++; return settings.TrySave(); }));
                string Label() => Find<TextBlock>(panel, "CurrentExternalPlayer").Text;
                string Status() => Find<TextBlock>(panel, "ExternalPlayerPreferenceStatus").Text;
                Assert.Equal(0, browsing + discovery + saves);
                Assert.Equal("Windows default app", Label());
                Assert.False(Find<Button>(panel, "ResetExternalPlayer").IsEnabled);
                AppSettings.SaveDisabled = false;
                Click(panel, "ChooseExternalPlayer");
                Assert.Equal(1, browsing);
                Assert.Equal(1, saves);
                Assert.Equal("fixture player", Label());
                Assert.Contains("saved", Status());
                var loaded = Load();
                Assert.Equal(custom, loaded.ExternalPlayerPath);
                var start = ExternalPlayer.BuildStartInfo(clip, loaded.ExternalPlayerPath);
                Assert.Equal(custom, start.FileName);
                Assert.False(start.UseShellExecute);
                Assert.Equal(clip, Assert.Single(start.ArgumentList));
                byte[] committed = File.ReadAllBytes(path);
                chosen = Path.Combine(folder.FullName, "missing.exe");
                Click(panel, "ChooseExternalPlayer");
                Assert.Contains("existing player executable", Status());
                Assert.Equal(1, saves);
                chosen = null;
                Click(panel, "ChooseExternalPlayer");
                Assert.Contains("cancelled", Status());
                Click(panel, "ChooseExternalVlc");
                Assert.Contains("not found", Status());
                Assert.Equal(1, saves);
                Assert.Equal(committed, File.ReadAllBytes(path));
                discovered = vlc;
                using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Click(panel, "ChooseExternalVlc");
                    Assert.Contains("Previous selection retained", Status());
                }
                Assert.Equal(custom, settings.ExternalPlayerPath);
                Assert.Equal("fixture player", Label());
                Assert.Equal(committed, File.ReadAllBytes(path));
                Click(panel, "ChooseExternalVlc");
                Assert.Equal("VLC media player", Label());
                Assert.Equal(vlc, Load().ExternalPlayerPath);
                File.Delete(vlc);
                // Missing saved executable is not silently replaced during construction.
                var reopened = view.CreateExternalPlayerPanel(Load(), null, null, null);
                Assert.Equal("VLC media player", Find<TextBlock>(reopened, "CurrentExternalPlayer").Text);
                Assert.Equal("Selected", AutomationProperties.GetItemStatus(Find<Button>(reopened, "ChooseExternalVlc")));
                Assert.Equal(System.Windows.Visibility.Collapsed, Find<Button>(reopened, "ChooseExternalVlc").Visibility);
                Assert.Equal("", AutomationProperties.GetItemStatus(Find<Button>(reopened, "ChooseExternalPlayer")));
                Assert.False(Find<Button>(reopened, "ResetExternalPlayer").IsEnabled);
                Assert.Throws<IOException>(() => ExternalPlayer.BuildStartInfo(clip, Load().ExternalPlayerPath));
                Click(panel, "ResetExternalPlayer");
                Assert.Null(Load().ExternalPlayerPath);
                Assert.Equal("Windows default app", Label());
                Assert.True(ExternalPlayer.BuildStartInfo(clip, Load().ExternalPlayerPath).UseShellExecute);
                Assert.Equal(4, saves);
            }
            finally
            {
                AppSettings.SaveDisabled = true;
                if (old == null) { if (File.Exists(path)) File.Delete(path); }
                else File.WriteAllBytes(path, old);
                folder.Delete(recursive: true);
            }
        });
    }

    [Fact]
    public async Task General_actual_category_renders_external_preference_without_preview_side_effects()
    {
        await Sta(() =>
        {
            Assert.True(AppSettings.SaveDisabled);
            Assert.False(NativeWindow.LiveRecorderAllowed);
            var settings = AppSettings.Current;
            string? before = settings.ExternalPlayerPath;
            try
            {
                settings.ExternalPlayerPath = "fixture-player.exe";
                foreach (string theme in new[] { "Dark", "Light", "Onyx", "Custom" })
                {
                    var view = View(theme: theme);
                    Find<RadioButton>(view, "SettingsCategory:general").IsChecked = true;
                    var panel = Find<StackPanel>(view, "ExternalPlayerPreferences");
                    Assert.Equal("fixture-player", Find<TextBlock>(panel, "CurrentExternalPlayer").Text);
                    foreach (string id in new[] { "ChooseExternalPlayer", "ChooseExternalVlc", "ResetExternalPlayer" })
                    {
                        Assert.False(Find<Button>(panel, id).IsEnabled);
                        Click(panel, id);
                    }
                    Assert.Equal("fixture-player.exe", settings.ExternalPlayerPath);
                    foreach (int width in new[] { 1500, 864 })
                    {
                        Arrange(view, width);
                        Assert.True(VisibleLayout(panel) && panel.ActualWidth > 100, $"External player layout {theme}/{width}, width {panel.ActualWidth}");
                        foreach (var button in Walk(panel).OfType<Button>())
                        {
                            var rect = button.TransformToAncestor(panel).TransformBounds(new Rect(button.RenderSize));
                            Assert.True(rect.Left >= -1 && rect.Right <= panel.ActualWidth + 1);
                        }
                        Render(view, $"S01-R02-{theme}-{width}", width);
                    }
                }
            }
            finally { settings.ExternalPlayerPath = before; }
        });
    }

    private static AppSettings Load() =>
        AppSettings.Load(AppSettings.FilePath);

    private static object? InWorkspace(NativeWindow window, string method, params object[] args) =>
        typeof(NativeWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);

    [Fact]
    public Task L7_09_returning_to_settings_restores_category_search_and_bounded_scroll() => NativeOverlayTests.Sta(async () =>
    {
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var window = new NativeWindow();
        var workspace = Assert.IsType<ContentControl>(window.FindName("OtherWorkspace"));
        var root = (FrameworkElement)window.Content;
        void Layout(int height)
        {
            root.Measure(new Size(1300, height));
            root.Arrange(new Rect(0, 0, 1300, height));
            root.UpdateLayout();
        }
        async Task<NativeSettingsView> OpenSettings(int height)
        {
            await (Task)InWorkspace(window, "ShowNativeWorkspaceAsync", "Settings")!;
            Layout(height);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Layout(height);
            return Assert.IsType<NativeSettingsView>(workspace.Content);
        }

        try
        {
            var initialEditorMode = AppSettings.Current.NativeDefaultEditorMode;
            var settings = await OpenSettings(500);
            Find<RadioButton>(settings, "SettingsCategory:quality").IsChecked = true;
            Find<TextBox>(settings, "SettingsSearch").Text = "recording";
            Layout(500);
            var scroll = Find<ScrollViewer>(settings, "SettingsContentScroll");
            Assert.True(scroll.ScrollableHeight > 150);
            scroll.ScrollToVerticalOffset(150);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Layout(500);
            Assert.Equal(150, scroll.VerticalOffset, 3);

            Click(settings, "SettingsCategory:games");
            Assert.IsType<NativeGamesView>(workspace.Content);
            settings = await OpenSettings(500);
            Assert.True(Find<RadioButton>(settings, "SettingsCategory:quality").IsChecked);
            Assert.Equal("recording", Find<TextBox>(settings, "SettingsSearch").Text);
            scroll = Find<ScrollViewer>(settings, "SettingsContentScroll");
            Assert.Equal(150, scroll.VerticalOffset, 3);
            // Ranked results and advanced rows change the extent. Grow the viewport
            // so the saved offset falls beyond the end regardless of result count.
            int tallWindow = 500 + (int)Math.Ceiling(scroll.ScrollableHeight);

            Click(settings, "SettingsCategory:games");
            settings = await OpenSettings(tallWindow);
            scroll = Find<ScrollViewer>(settings, "SettingsContentScroll");
            Assert.True(scroll.ScrollableHeight < 150);
            Assert.Equal(scroll.ScrollableHeight, scroll.VerticalOffset, 3);
            Assert.Equal(initialEditorMode, AppSettings.Current.NativeDefaultEditorMode);
        }
        finally { InWorkspace(window, "DisposeWindow"); }
    });

    [Fact]
    public Task L6_04_review_uses_persisted_progress_and_rehosts_the_actual_guide_in_games() => NativeOverlayTests.Sta(async () =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        string path = AppSettings.FilePath;
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        byte[]? priorFile = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var settings = AppSettings.Current;
        var previous = (settings.ReplayOnboardingCompleted, settings.GuidedSetupStep, settings.RecordingEnabled, settings.BeginnerSetupPending);
        var window = new NativeWindow();
        var workspace = Assert.IsType<ContentControl>(window.FindName("OtherWorkspace"));
        try
        {
            settings.BeginnerSetupPending = false;
            settings.ReplayOnboardingCompleted = true;
            settings.GuidedSetupStep = null;
            settings.RecordingEnabled = false;
            AppSettings.SaveDisabled = false;
            Assert.True(settings.TrySave());

            // Admit only preference transactions against the disposable settings file.
            // The shell constructs the real workspaces and no window is shown.
            var guide = new NativeSettingsView.SetupGuide(settings, () => true,
                step => NativeSettingCommit.TrySet(() => settings.GuidedSetupStep, v => settings.GuidedSetupStep = v,
                    (int?)step, () => settings.TrySave()),
                () => Task.FromResult(Recorder.TryBeginSetupReview(settings, s => s.TrySave())),
                () => Task.FromResult(Recorder.TryFinishSetupReview(settings, s => s.TrySave()) ? null : "Could not finish review."),
                step => InWorkspace(window, "NavigateSetupStep", step));
            typeof(NativeWindow).GetField("setupGuide", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, guide);
            await (Task)InWorkspace(window, "ShowNativeWorkspaceAsync", "Settings")!;
            var view = Assert.IsType<NativeSettingsView>(workspace.Content);
            Assert.Equal(Visibility.Collapsed, guide.Card.Visibility);
            Find<RadioButton>(view, "SettingsCategory:general").IsChecked = true;
            Click(view, "ReviewNativeGuidedSetup");
            Assert.Equal(6, Load().GuidedSetupStep);
            Assert.True(guide.Active);
            Assert.Equal(1, guide.HighlightedTargets);

            Click(view, "NativeSetupNext");
            var games = Assert.IsType<NativeGamesView>(workspace.Content);
            Assert.Same(guide.Card, games.SetupCoach.HostedContent);
            Assert.Equal(5, Load().GuidedSetupStep);
            Assert.True(guide.HighlightedTargets > 0);

            Click(games, "NativeSetupPause");
            Assert.Same(games, workspace.Content);
            Assert.Equal(Visibility.Collapsed, games.SetupCoach.Visibility);
            Assert.Equal(0, guide.HighlightedTargets);
            Assert.Equal(5, Load().GuidedSetupStep);
            await (Task)InWorkspace(window, "ShowNativeWorkspaceAsync", "Settings")!;
            view = Assert.IsType<NativeSettingsView>(workspace.Content);
            Find<RadioButton>(view, "SettingsCategory:general").IsChecked = true;
            Click(view, "ReviewNativeGuidedSetup");
            games = Assert.IsType<NativeGamesView>(workspace.Content);
            Assert.Equal(5, Load().GuidedSetupStep);

            Click(games, "NativeSetupBack");
            view = Assert.IsType<NativeSettingsView>(workspace.Content);
            Assert.Equal(6, Load().GuidedSetupStep);
            Click(view, "NativeSetupNext");
            games = Assert.IsType<NativeGamesView>(workspace.Content);

            Click(games, "NativeSetupNext");
            Assert.Same(games, workspace.Content);
            Assert.True(guide.OnDiscordStep);
            Assert.Equal(9, Load().GuidedSetupStep);
            Assert.Equal(1, guide.HighlightedTargets);
            Click(games, "NativeSetupNext");
            view = Assert.IsType<NativeSettingsView>(workspace.Content);
            Assert.Equal(0, Load().GuidedSetupStep);
            Assert.Equal(2, guide.HighlightedTargets);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Click(view, "NativeSetupNext");
            Assert.Same(view, workspace.Content);
            Assert.Equal(0, Load().GuidedSetupStep);
            Assert.Contains("Could not save", guide.Card.Status.Text);

            Click(view, "NativeSetupNext");
            Assert.Equal(10, Load().GuidedSetupStep);
            Assert.Equal(1, guide.HighlightedTargets);
            Click(view, "NativeSetupNext");
            Assert.True(Find<RadioButton>(view, "SettingsCategory:quality").IsChecked);
            Assert.Equal(11, Load().GuidedSetupStep);
            Click(view, "NativeSetupNext");
            Assert.Equal(4, Load().GuidedSetupStep);
            Click(view, "NativeSetupNext");
            Assert.True(Find<RadioButton>(view, "SettingsCategory:audio").IsChecked);
            Assert.Equal(3, Load().GuidedSetupStep);
            Assert.Equal(1, guide.HighlightedTargets);
            Click(view, "NativeSetupNext");
            Assert.True(Find<RadioButton>(view, "SettingsCategory:hotkeys").IsChecked);
            Assert.Equal(2, Load().GuidedSetupStep);
            Click(view, "NativeSetupNext");
            Assert.True(Find<RadioButton>(view, "SettingsCategory:storage").IsChecked);
            Assert.Equal("Review and finish", guide.Card.Next.Content);
            Click(view, "NativeSetupNext");
            Assert.True(guide.ShowingSummary);
            Assert.Equal(0, guide.HighlightedTargets);
            Assert.Equal("Finish review", guide.Card.Next.Content);
            Click(view, "NativeSetupNext");
            Assert.Equal(Visibility.Collapsed, guide.Card.Visibility);
            var restored = Load();
            Assert.Null(restored.GuidedSetupStep);
            Assert.True(restored.ReplayOnboardingCompleted);
            Assert.False(restored.RecordingEnabled);
        }
        finally
        {
            InWorkspace(window, "DisposeWindow");
            AppSettings.SaveDisabled = true;
            (settings.ReplayOnboardingCompleted, settings.GuidedSetupStep, settings.RecordingEnabled, settings.BeginnerSetupPending) = previous;
            if (priorFile == null) File.Delete(path);
            else File.WriteAllBytes(path, priorFile);
        }
    });
}
