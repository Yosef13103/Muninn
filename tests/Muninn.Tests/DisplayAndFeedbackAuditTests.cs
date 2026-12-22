using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Muninn.Recording;
using Muninn.Shell;
using Muninn.Views;

namespace Muninn.Tests;

[Collection("WPF controls")]
public sealed class DisplayAndFeedbackAuditTests
{
    private static readonly MonitorInfo A = new(@"\\.\DISPLAY1", "Fixture monitor", 0, 0, 1920, 1080) { CaptureIdentity = "physical-a" };
    private static readonly MonitorInfo B = new(@"\\.\DISPLAY2", "Fixture monitor", 1920, 0, 1920, 1080) { CaptureIdentity = "physical-b" };
    private const BindingFlags InstancePrivate = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void Start_requires_an_unambiguous_verified_target_permission_and_current_master_consent()
    {
        var settings = new AppSettings { RecordingEnabled = true };
        int revision = settings.RecordingDisableRevision;
        Assert.Null(AppHost.ResolveManualTarget(settings, [A]));
        Assert.False(AppHost.CanRequestManualDisplay(settings, A, revision));

        CaptureSourcePolicy.SetDisplayPermission(settings, A.CaptureIdentity!, true);
        Assert.True(AppHost.CanRequestManualDisplay(settings, AppHost.ResolveManualTarget(settings, [A]), revision));
        Assert.Same(A, AppHost.ResolveManualTarget(settings, [A, B]));
        Assert.Null(AppHost.ResolveManualTarget(settings, [A with { CaptureIdentity = null }]));
        Assert.Null(AppHost.ResolveManualTarget(settings, []));
        Assert.Equal("", settings.RecordMonitor);
        Assert.Null(settings.RecordMonitorIdentity);

        settings.RecordMonitorIdentity = A.CaptureIdentity;
        Assert.Same(A, AppHost.ResolveManualTarget(settings, [A])); // Exact physical path suffices.
        Assert.True(CaptureSourcePolicy.TrySelectManualTarget(settings, A, _ => true));
        Assert.Same(A, AppHost.ResolveManualTarget(settings, [B, A]));
        Assert.Null(AppHost.ResolveManualTarget(settings, [A with { CaptureIdentity = B.CaptureIdentity }]));
        Assert.Null(AppHost.ResolveManualTarget(settings, [B]));
        var renamed = A with { DeviceName = B.DeviceName };
        Assert.Same(renamed, AppHost.ResolveManualTarget(settings, [renamed]));
        Assert.Null(AppHost.ResolveManualTarget(settings, [renamed, B]));
        settings.RecordMonitorIdentity = null;
        Assert.Same(A, AppHost.ResolveManualTarget(settings, [A])); // Individual grant, never inferred from legacy GDI name.

        settings.RecordingEnabled = false;
        Assert.False(AppHost.CanRequestManualDisplay(settings, A, revision));
        settings.RecordingEnabled = true;
        Assert.False(AppHost.CanRequestManualDisplay(settings, A, revision));
        CaptureSourcePolicy.SetDisplayPermission(settings, A.CaptureIdentity!, false);
        settings.AllowRecordingDisplaysByDefault = true;
        Assert.False(AppHost.CanRequestManualDisplay(settings, A, settings.RecordingDisableRevision));
    }

    [Fact]
    public void Legacy_default_allow_does_not_infer_a_manual_target_without_individual_permission()
    {
        var settings = new AppSettings { RecordingEnabled = true, AllowRecordingDisplaysByDefault = true };
        var selected = AppHost.ResolveManualTarget(settings, [A]);
        Assert.Null(selected);
        Assert.False(AppHost.CanRequestManualDisplay(settings, selected, settings.RecordingDisableRevision));
        CaptureSourcePolicy.SetDisplayPermission(settings, A.CaptureIdentity!, true);
        selected = AppHost.ResolveManualTarget(settings, [A]);
        Assert.Same(A, selected);
        Assert.True(AppHost.CanRequestManualDisplay(settings, selected, settings.RecordingDisableRevision));
        settings.AllowedRecordingDisplays = [];
        Assert.False(CaptureSourcePolicy.TrySelectManualTarget(settings, A, _ => true));
        Assert.False(AppHost.CanRequestManualDisplay(settings, selected, settings.RecordingDisableRevision));
        CaptureSourcePolicy.SetDisplayPermission(settings, A.CaptureIdentity!, false);
        Assert.False(AppHost.CanRequestManualDisplay(settings, selected, settings.RecordingDisableRevision));
    }

    [Fact]
    public void Queued_manual_consent_is_bound_to_master_epoch_target_and_current_physical_identity()
    {
        var settings = new AppSettings { RecordingEnabled = true, AllowedRecordingDisplays = [A.CaptureIdentity!] };
        var intent = AppHost.ManualDesktopIntent.Capture(settings)!;
        bool Admit(MonitorInfo display, params MonitorInfo[] connected) => Recorder.CanAdmitManualDisplay(settings,
            display.CaptureIdentity!, display.DeviceName, intent.Revision, intent, connected);

        Assert.True(Admit(A, A));
        Assert.False(Admit(A, B));
        Assert.False(Admit(A, A with { DeviceName = B.DeviceName }));
        var renamed = A with { DeviceName = B.DeviceName };
        Assert.True(Admit(renamed, renamed));
        Assert.False(Admit(A, A, renamed));
        Assert.False(Admit(A, A with { CaptureIdentity = B.CaptureIdentity }));
        CaptureSourcePolicy.SetDisplayPermission(settings, B.CaptureIdentity!, true);
        Assert.False(Admit(B, B)); // A later grant cannot authorize an older inferred start.
        Assert.True(CaptureSourcePolicy.TrySelectManualTarget(settings, B, _ => true));
        Assert.False(Admit(A, A, B));
        Assert.True(CaptureSourcePolicy.TryClearManualTarget(settings, _ => true));
        settings.RecordingEnabled = false;
        Assert.Null(AppHost.ManualDesktopIntent.Capture(settings));
        settings.RecordingEnabled = true;
        Assert.False(Admit(A, A));
        var fresh = AppHost.ManualDesktopIntent.Capture(settings)!;
        Assert.True(Recorder.CanAdmitManualDisplay(settings, A.CaptureIdentity!, A.DeviceName,
            fresh.Revision, fresh, [A]));
        CaptureSourcePolicy.SetDisplayPermission(settings, A.CaptureIdentity!, false);
        Assert.False(Recorder.CanAdmitManualDisplay(settings, A.CaptureIdentity!, A.DeviceName,
            fresh.Revision, fresh, [A]));
    }

    [Fact]
    public void Cancelled_or_rejected_manual_intent_never_starts_a_graph_and_repeated_admission_retains_buffer()
    {
        var settings = new AppSettings { RecordingEnabled = false, AllowedRecordingDisplays = [A.CaptureIdentity!] };
        int starts = 0, stops = 0;
        var lifecycle = new RecordingLifecycle(_ => { starts++; return null; }, () => stops++);
        var readiness = new ReplayReadiness();
        bool Save(bool enabled) { settings.RecordingEnabled = enabled; return true; }
        void Poll(string? manual = null) => lifecycle.Reconcile(settings.RecordingEnabled, manual, null,
            [A], _ => null, id => CaptureSourcePolicy.AllowsRecordingDisplay(settings, id));
        Assert.True(Recorder.TryChangeMaster(settings, true, Save, () => Poll()));
        Assert.Equal(RecordingMode.Armed, lifecycle.Mode);
        Assert.Equal(0, starts);
        var intent = AppHost.ManualDesktopIntent.Capture(settings)!;
        bool Apply(long sequence, long latest, bool onlyIfActive = false, bool active = false)
        {
            if (!Recorder.ManualRequestCurrent(sequence, latest, onlyIfActive, active) ||
                !Recorder.CanAdmitManualDisplay(settings, A.CaptureIdentity!, A.DeviceName,
                    intent.Revision, intent, [A])) return false;
            Poll(A.CaptureIdentity);
            return true;
        }
        Assert.False(Apply(1, 2)); // A stop was reserved before the queued start ran.
        Assert.False(Apply(2, 2, onlyIfActive: true));
        Assert.Equal(0, starts);
        Assert.True(Apply(3, 3));
        Assert.Equal(RecordingMode.ManualDesktop, lifecycle.Mode);
        var position = new CaptureEngine.ReplayPosition { Session = 1, Source = 1, FrameUs = 1_000_000 };
        long epoch = readiness.Observe(true, position, 0)!.Value;
        Assert.True(Apply(4, 4));
        Assert.Equal(1, starts);
        Assert.Equal(0, stops);
        Assert.Equal(epoch, readiness.Observe(true, position, 0));
        Assert.True(Recorder.TryChangeMaster(settings, false, Save, () => Poll()));
        Assert.Equal(RecordingMode.Off, lifecycle.Mode);
        Assert.Equal(1, stops);
        Assert.Null(readiness.Observe(false, position, 0));
        Assert.True(Recorder.TryChangeMaster(settings, true, Save, () => Poll()));
        Assert.False(Apply(5, 5));
        Assert.Equal(RecordingMode.Armed, lifecycle.Mode);
        Assert.Equal(1, starts);
    }

    [Fact]
    public Task Refreshed_display_choices_enable_start_only_for_a_safe_target() => OnDispatcher(() =>
    {
        if (!AppProfile.IsPersonal) return Task.CompletedTask;
        var settings = AppSettings.Current;
        var before = DisplaySettings(settings);
        var desktop = settings.DesktopCaptureEnabled;
        var backend = settings.CaptureBackend;
        try
        {
            SetFixtureDisplays(settings);
            settings.RecordingEnabled = true;
            settings.DesktopCaptureEnabled = true;
            settings.CaptureBackend = CaptureEngine.MonitorBackend.Automatic;
            var view = new SettingsView();

            void Check(MonitorInfo? expected, bool canStart, params MonitorInfo[] connected)
            {
                RefreshChoices(view, connected);
                Assert.Equal(canStart, view.ManualDesktopButton.IsEnabled);
                Assert.False(view.ManualDesktopButton.IsChecked);
                Assert.Equal(expected, AppHost.ResolveManualTarget(settings, connected));
                var (choices, selected) = Muninn.NativeUi.NativeSettingsView.ManualTargetChoices(settings, connected);
                if (expected == null) Assert.Equal(-1, selected);
                else
                {
                    Assert.Equal(expected.CaptureIdentity, choices[selected].Identity);
                    Assert.True(choices[selected].Selectable);
                    Assert.True(CaptureSourcePolicy.HasExplicitDisplayPermission(settings, expected.CaptureIdentity!));
                }
                var admission = ManualDesktopAdmission.Inspect(settings, true, true, () => connected);
                Assert.Equal(canStart, ManualDesktopStatus.Project(settings, admission, null, false).CanStart);
                if (canStart)
                {
                    Assert.Equal(ManualDesktopAvailability.Eligible, admission.Availability);
                    Assert.Equal(expected, admission.Target);
                    var intent = AppHost.ManualDesktopIntent.Capture(settings)! with
                    {
                        PinnedTarget = admission.Target!.CaptureIdentity
                    };
                    Assert.True(Recorder.CanAdmitManualDisplay(settings, expected!.CaptureIdentity!,
                        expected.DeviceName, intent.Revision, intent, connected));
                    Assert.False(Recorder.CanAdmitManualDisplay(settings, B.CaptureIdentity!,
                        B.DeviceName, intent.Revision, intent, connected));
                }
                else
                {
                    Assert.NotEqual(ManualDesktopAvailability.Eligible, admission.Availability);
                    Assert.Null(admission.Target);
                }
                Assert.False(CaptureSourcePolicy.HasExplicitDisplayPermission(settings, B.CaptureIdentity!));
            }

            Check(A, true, A);
            Check(A, true, A with { });
            Check(A, true, A, B); // Adding an unauthorized display cannot suppress A.
            Assert.True(CardControl<RadioButton>(view, A).IsChecked);
            Assert.False(CardControl<RadioButton>(view, B).IsChecked);
            Assert.False(CardControl<RadioButton>(view, B).IsEnabled);
            Assert.Equal("", settings.RecordMonitor);
            Assert.Null(settings.RecordMonitorIdentity); // Refresh itself is not a save.
            Check(null, false, A with { CaptureIdentity = null });
            Check(null, false, B);
            Check(null, false);
            Check(null, false, A, A with { DeviceName = B.DeviceName });
            Check(null, false, A, B with { DeviceName = A.DeviceName });
            settings.RecordMonitor = A.DeviceName;
            settings.RecordMonitorIdentity = "stale";
            Check(A, true, A);
            Assert.Equal(Visibility.Collapsed, view.SelectSingleDisplayButton.Visibility);
            Assert.Equal("stale", settings.RecordMonitorIdentity);
            settings.RecordMonitorIdentity = B.CaptureIdentity;
            Check(A, true, A, B); // Connected but unauthorized saved preference.
            settings.RecordMonitorIdentity = A.CaptureIdentity;
            Check(A, true, B, A);
            settings.RecordingEnabled = false;
            Check(A, false, A);
            settings.RecordingEnabled = true;
            settings.DesktopCaptureEnabled = false;
            Check(A, false, A);
            settings.DesktopCaptureEnabled = true;
            Assert.True(Recorder.TrySetConnectedDisplayPermission(settings, A.CaptureIdentity!, false, [A, B], _ => true));
            Check(null, false, A, B);
            Assert.Empty(settings.AllowedRecordingDisplays);
        }
        finally
        {
            RestoreDisplaySettings(settings, before);
            settings.DesktopCaptureEnabled = desktop;
            settings.CaptureBackend = backend;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void Fallback_persistence_is_transactional_and_queued_start_cannot_retarget()
    {
        var settings = new AppSettings
        {
            RecordingEnabled = true, DesktopCaptureEnabled = true,
            CaptureBackend = CaptureEngine.MonitorBackend.Automatic,
            AllowRecordingDisplaysByDefault = false, AllowedRecordingDisplays = [A.CaptureIdentity!, B.CaptureIdentity!],
            RecordMonitor = B.DeviceName, RecordMonitorIdentity = "stale"
        };
        var admission = ManualDesktopAdmission.Inspect(settings, true, true, () => [A, B]);
        Assert.Same(A, admission.Target);
        var intent = AppHost.ManualDesktopIntent.Capture(settings)! with { PinnedTarget = admission.Target!.CaptureIdentity };
        bool Admit(AppHost.ManualDesktopIntent captured, MonitorInfo target, params MonitorInfo[] connected) =>
            Recorder.CanAdmitManualDisplay(settings, target.CaptureIdentity!, target.DeviceName,
                captured.Revision, captured, connected);

        Assert.True(Admit(intent, A, A, B));
        Assert.False(Admit(intent, B, B)); // B is authorized, but was not pinned at the start click.
        Assert.False(Admit(intent, A, B));
        Assert.False(Admit(intent, A, A with { CaptureIdentity = null }));
        Assert.False(Admit(intent, A, A, A with { DeviceName = B.DeviceName }));
        Assert.False(Admit(intent, A, A, B with { DeviceName = A.DeviceName }));

        int policyRevision = settings.ManualDesktopPolicyRevision;
        Assert.False(CaptureSourcePolicy.TryNormalizeManualDefault(settings, [A, B], _ => false));
        Assert.Throws<IOException>(() => CaptureSourcePolicy.TryNormalizeManualDefault(settings, [A, B], _ => throw new IOException()));
        Assert.Equal("stale", settings.RecordMonitorIdentity);
        Assert.Equal(B.DeviceName, settings.RecordMonitor);
        Assert.Equal(policyRevision, settings.ManualDesktopPolicyRevision);
        Assert.True(Admit(intent, A, A, B));

        string? saved = null;
        bool Persist(AppSettings s) { saved = s.ToJson(); return true; }
        Assert.True(CaptureSourcePolicy.TryNormalizeManualDefault(settings, [A, B], Persist));
        var reopened = AppSettings.Parse(saved!);
        Assert.Equal(A.CaptureIdentity, reopened.RecordMonitorIdentity);
        Assert.Equal(A.DeviceName, reopened.RecordMonitor);
        Assert.Equal(new[] { A.CaptureIdentity!, B.CaptureIdentity! }, reopened.AllowedRecordingDisplays);
        Assert.False(Admit(intent, A, A, B)); // Committed migration invalidates old intent.

        var pinnedA = AppHost.ManualDesktopIntent.Capture(settings)! with { PinnedTarget = A.CaptureIdentity };
        Assert.True(Admit(pinnedA, A, A, B));
        Assert.False(Admit(pinnedA, B, B)); // Even authorized B cannot inherit A's queued start.
        policyRevision = settings.ManualDesktopPolicyRevision;
        Assert.False(Recorder.TrySetConnectedDisplayPermission(settings, A.CaptureIdentity!, false, [A, B], _ => false));
        Assert.Throws<IOException>(() => Recorder.TrySetConnectedDisplayPermission(settings, A.CaptureIdentity!, false, [A, B], _ => throw new IOException()));
        Assert.Equal(A.CaptureIdentity, settings.RecordMonitorIdentity);
        Assert.Equal(A.DeviceName, settings.RecordMonitor);
        Assert.Equal(policyRevision, settings.ManualDesktopPolicyRevision);
        Assert.True(Admit(pinnedA, A, A, B));
        Assert.True(Recorder.TrySetConnectedDisplayPermission(settings, A.CaptureIdentity!, false, [A, B], Persist));
        reopened = AppSettings.Parse(saved!);
        Assert.Equal(B.CaptureIdentity, reopened.RecordMonitorIdentity);
        Assert.Equal(B.DeviceName, reopened.RecordMonitor);
        Assert.Equal(new[] { B.CaptureIdentity! }, reopened.AllowedRecordingDisplays);
        Assert.False(Admit(pinnedA, A, A, B));
        Assert.False(Admit(pinnedA, B, A, B));
        Assert.True(Recorder.TrySetConnectedDisplayPermission(settings, A.CaptureIdentity!, true, [A, B], Persist));
        Assert.False(Admit(pinnedA, A, A, B));
        Assert.Same(B, AppHost.ResolveManualTarget(settings, [A, B]));
        var fresh = AppHost.ManualDesktopIntent.Capture(settings)! with { PinnedTarget = B.CaptureIdentity };
        Assert.True(Admit(fresh, B, A, B));
        settings.RecordingEnabled = false;
        Assert.False(Admit(fresh, B, A, B));
        Assert.Null(AppHost.ManualDesktopIntent.Capture(settings));
        settings.RecordingEnabled = true;
        Assert.False(Admit(fresh, B, A, B));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Choosing_B_changes_the_default_during_A_without_changing_its_session_or_permissions(bool allowB) =>
        OnDispatcher(() =>
        {
            if (!AppProfile.IsPersonal) return Task.CompletedTask;
            var settings = AppSettings.Current;
            var before = DisplaySettings(settings);
            try
            {
                SetFixtureDisplays(settings);
                settings.RecordingEnabled = true;
                CaptureSourcePolicy.SetDisplayPermission(settings, B.CaptureIdentity!, allowB);
                Assert.True(CaptureSourcePolicy.TrySelectManualTarget(settings, A, _ => true));
                var permissions = (settings.AllowedRecordingDisplays, settings.ExcludedGameDisplays);
                var starts = new List<CaptureActivation>();
                int stops = 0;
                var session = new RecordingLifecycle(activation => { starts.Add(activation); return null; }, () => stops++);
                void Reconcile() => session.Reconcile(settings.RecordingEnabled, A.CaptureIdentity, null,
                    [A, B], _ => null, id => CaptureSourcePolicy.AllowsRecordingDisplay(settings, id));
                Reconcile();

                var view = new SettingsView();
                RefreshChoices(view, A, B);
                var chooseB = CardControl<RadioButton>(view, B);
                chooseB.IsChecked = true;
                chooseB.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Reconcile();

                var expected = allowB ? B : A;
                Assert.Equal(expected.DeviceName, settings.RecordMonitor);
                Assert.Equal(expected.CaptureIdentity, settings.RecordMonitorIdentity);
                // A separate crop-preview selection must not overwrite the
                // explicit, serialized manual default (including after reload).
                var persisted = AppSettings.Parse(settings.ToJson());
                Assert.Equal(expected.DeviceName, persisted.RecordMonitor);
                Assert.Equal(expected.CaptureIdentity, persisted.RecordMonitorIdentity);
                view.MonitorCombo.SelectedIndex = 0; // Preview display A, not default B.
                Assert.Equal(expected.DeviceName, settings.RecordMonitor);
                Assert.Equal(expected.CaptureIdentity, settings.RecordMonitorIdentity);
                RefreshChoices(view, A, B);
                Assert.True(CardControl<RadioButton>(view, expected).IsChecked);
                Assert.Same(permissions.Item1, settings.AllowedRecordingDisplays);
                Assert.Same(permissions.Item2, settings.ExcludedGameDisplays);
                Assert.True(CaptureSourcePolicy.AllowsRecordingDisplay(settings, A.CaptureIdentity!));
                Assert.True(AppHost.CanRequestManualDisplay(settings,
                    AppHost.ResolveManualTarget(settings, [A, B]), settings.RecordingDisableRevision));
                Assert.Equal(Visibility.Collapsed, view.AllowTargetButton.Visibility);
                Assert.Equal(new CaptureDisplay(A.DeviceName, A.CaptureIdentity!), Assert.Single(starts).Display);
                Assert.Equal(0, stops);
                Assert.Equal(RecordingMode.ManualDesktop, session.Mode);

                var state = new RecorderState(true, null, "Desktop recording · Fixture monitor", [], [])
                    { Mode = RecordingMode.ManualDesktop, ReadyEpoch = 7 };
                var ready = new ReadyCapture(7, RecordingMode.ManualDesktop, A.DeviceName, state.Summary, 0, []);
                Assert.Contains("Display 1", SettingsView.ManualSessionHint(state, ready));
                Assert.DoesNotContain("Display 2", SettingsView.ManualSessionHint(state, ready));
            }
            finally { RestoreDisplaySettings(settings, before); }
            return Task.CompletedTask;
        });

    [OptInFact("MUNINN_TEST_FRONTEND_WINDOWS")]
    public Task Space_and_permission_failure_preserve_keyboard_position_across_display_rebuilds() => OnDispatcher(async () =>
    {
        if (!AppProfile.IsPersonal) return;
        var settings = AppSettings.Current;
        var before = DisplaySettings(settings);
        // The test profile forbids persistent saves. Exercise the real click and mutation
        // against fixture identities only, without enumerating or granting a real display.
        var view = new SettingsView(() => [], update => Task.FromResult(
            Recorder.TryUpdateDisplayPermission(settings, update, _ => true, () => [A, B])));
        var window = new Window
        {
            ShowInTaskbar = false, ShowActivated = true, Width = 1100, Height = 750,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -16000, Top = -16000,
            Content = view,
        };
        try
        {
            SetFixtureDisplays(settings); // Keep master off, including through the real Space handler.
            RefreshChoices(view, A, B);
            window.Show();
            window.Activate();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var permission = CardControl<CheckBox>(view, A);
            Assert.True(permission.Focus());
            Assert.Same(permission, Keyboard.FocusedElement);
            Assert.Equal("Allow recording on display 1", UIElementAutomationPeer.CreatePeerForElement(permission).GetName());
            var source = PresentationSource.FromVisual(permission)!;
            permission.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Space)
                { RoutedEvent = Keyboard.KeyDownEvent });
            permission.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Space)
                { RoutedEvent = Keyboard.KeyUpEvent });
            await WaitForPermissions(view);
            Assert.False(CaptureSourcePolicy.AllowsRecordingDisplay(settings, A.CaptureIdentity!));
            permission = CardControl<CheckBox>(view, A);
            Assert.Same(permission, Keyboard.FocusedElement);
            Assert.False(permission.IsChecked);

            var permissionSave = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            permission.IsChecked = true;
            var update = SettingsView.SnapshotDisplayPermissionUpdate(permission);
            var pending = view.UpdateDisplayPermissionsAsync(update, change => Task.Run(async () =>
            {
                await permissionSave.Task;
                return Recorder.TryUpdateDisplayPermission(settings, change, _ => false);
            }));
            RecorderRefresh(view);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            permissionSave.SetResult(false);
            Assert.False(await pending);
            permission = CardControl<CheckBox>(view, A);
            Assert.Same(permission, Keyboard.FocusedElement);
            Assert.False(permission.IsChecked);

            RecorderRefresh(view);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            permission = CardControl<CheckBox>(view, A);
            Assert.Same(permission, Keyboard.FocusedElement);
            Assert.False(CardControl<RadioButton>(view, A).IsEnabled);
            // Tab skips a disabled target. Reapprove the fixture before checking traversal.
            permission.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Space)
                { RoutedEvent = Keyboard.KeyDownEvent });
            permission.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Space)
                { RoutedEvent = Keyboard.KeyUpEvent });
            await WaitForPermissions(view);
            permission = CardControl<CheckBox>(view, A);
            Assert.True(permission.IsChecked);
            Assert.True(permission.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
            var defaultTarget = CardControl<RadioButton>(view, A);
            Assert.Same(defaultTarget, Keyboard.FocusedElement);
            Assert.Equal("Default for manual capture, display 1", UIElementAutomationPeer.CreatePeerForElement(defaultTarget).GetName());
            RefreshChoices(view, B, A with { DeviceName = @"\\.\DISPLAY3" });
            var preferred = CardControl<RadioButton>(view, A);
            Assert.Same(preferred, Keyboard.FocusedElement);
            Assert.True(preferred.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous)));
            Assert.Same(CardControl<CheckBox>(view, A), Keyboard.FocusedElement);
        }
        finally
        {
            window.Close();
            RestoreDisplaySettings(settings, before);
        }
    });

    [Fact]
    public Task Guided_feedback_has_one_focusable_preview_per_behavior_and_settings_retains_its_actions() => OnDispatcher(() =>
    {
        if (!AppProfile.IsPersonal) return Task.CompletedTask;
        var settings = AppSettings.Current;
        var before = (settings.BasicSettings, settings.GuidedSetupStep);
        try
        {
            var view = new SettingsView();
            settings.GuidedSetupStep = 7;
            view.BeginGuidedSetup();
            var guide = VisibleButtons(view.NotificationsCard);
            AssertPreview(guide, "Preview clip saved");
            AssertPreview(guide, "Preview recording icons");
            AssertPreview(guide, "Preview status banner");
            Assert.DoesNotContain(guide, button => Equals(button.Content, "Preview saved notification"));
            Assert.Equal(Visibility.Visible, view.FeedbackVisualGuide.Visibility);
            Assert.Equal(Visibility.Visible, view.GameIndicatorStatus.Visibility);
            Assert.Equal("Finishing setup enables game capture.", view.GuideCompletionNotice.Text);
            view.GameIndicatorCheck.IsChecked = false;
            Call(view, "UpdateFeedbackVisibility");
            Assert.Equal(Visibility.Collapsed, view.FeedbackRecordingStatusExample.Visibility);
            Assert.DoesNotContain("Status icons use", view.FeedbackVisualGuideHint.Text);
            view.GameIndicatorCheck.IsChecked = true;
            Call(view, "UpdateFeedbackVisibility");
            Assert.Equal(Visibility.Visible, view.FeedbackRecordingStatusExample.Visibility);
            Assert.Contains("Status icons use", view.FeedbackVisualGuideHint.Text);
            Assert.Equal(3, view.FeedbackIndicatorIcons.Children.Count);
            view.MicrophoneIndicatorCheck.IsChecked = false;
            Call(view, "UpdateFeedbackVisibility");
            Assert.Equal(Visibility.Collapsed, view.FeedbackIndicatorIcons.Children[1].Visibility);
            Assert.Contains("hidden", view.FeedbackMicLegend.Text);
            view.MicrophoneIndicatorCheck.IsChecked = true;
            Call(view, "UpdateFeedbackVisibility");
            Assert.Equal(Visibility.Visible, view.FeedbackIndicatorIcons.Children[1].Visibility);
            Assert.Contains("Mic red or amber", view.FeedbackMicLegend.Text);

            Call(view, "ExitGuide");
            view.NotificationsSection.IsChecked = true;
            settings.BasicSettings = true;
            Call(view, "UpdateSettingsExperience");
            var basic = VisibleButtons(view.NotificationsCard);
            AssertPreview(basic, "Preview clip saved");
            AssertPreview(basic, "Preview recording icons");
            AssertPreview(basic, "Preview status banner");
            Assert.Equal(Visibility.Collapsed, view.FeedbackVisualGuide.Visibility);
            settings.BasicSettings = false;
            Call(view, "UpdateSettingsExperience");
            var advanced = VisibleButtons(view.NotificationsCard);
            AssertPreview(advanced, "Preview recording icons");
            Assert.DoesNotContain(advanced, button => Equals(button.Content, "Preview clip saved"));
        }
        finally { (settings.BasicSettings, settings.GuidedSetupStep) = before; }
        return Task.CompletedTask;
    });

    private static void SetFixtureDisplays(AppSettings settings)
    {
        settings.RecordingEnabled = false;
        settings.AllowRecordingDisplaysByDefault = false;
        settings.AllowedRecordingDisplays = [A.CaptureIdentity!];
        settings.ExcludedGameDisplays = [];
        settings.RecordMonitor = "";
        settings.RecordMonitorIdentity = null;
    }

    private static (bool, bool, string[], string[], string, string?) DisplaySettings(AppSettings settings) =>
        (settings.RecordingEnabled, settings.AllowRecordingDisplaysByDefault,
            settings.AllowedRecordingDisplays, settings.ExcludedGameDisplays, settings.RecordMonitor, settings.RecordMonitorIdentity);

    private static void RestoreDisplaySettings(AppSettings settings, (bool, bool, string[], string[], string, string?) prior) =>
        (settings.RecordingEnabled, settings.AllowRecordingDisplaysByDefault, settings.AllowedRecordingDisplays,
            settings.ExcludedGameDisplays, settings.RecordMonitor, settings.RecordMonitorIdentity) = prior;

    private static void RefreshChoices(SettingsView view, params MonitorInfo[] monitors)
    {
        view.LoadDisplayChoices(AppSettings.Current, monitors);
        Call(view, "ShowGameWindowState");
    }

    private static T CardControl<T>(SettingsView view, MonitorInfo monitor) where T : ToggleButton =>
        view.DisplayCardsPanel.Children.OfType<Border>().SelectMany(card => ((StackPanel)card.Child).Children.OfType<T>())
            .Single(control => Equals(control.Tag, monitor.CaptureIdentity));

    private static void RecorderRefresh(SettingsView view) =>
        Call(view, "OnRecorderState", new RecorderState(false, null, "Unrelated update", [], []));

    private static async Task WaitForPermissions(SettingsView view)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!view.CapturePermissionCard.IsEnabled)
            await Task.Delay(10, timeout.Token);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static Button[] VisibleButtons(DependencyObject root) =>
        LogicalTreeHelper.GetChildren(root).OfType<FrameworkElement>()
            .Where(child => child.Visibility == Visibility.Visible)
            .SelectMany(child => child is Button button ? new[] { button } : VisibleButtons(child))
            .ToArray();

    private static void AssertPreview(Button[] buttons, string label)
    {
        var button = Assert.Single(buttons, item => Equals(label, item.Content));
        Assert.True(button.Focusable);
        Assert.True(button.IsTabStop);
        Assert.Equal(label, UIElementAutomationPeer.CreatePeerForElement(button).GetName());
    }

    private static void Call(SettingsView view, string name, params object[] arguments) =>
        typeof(SettingsView).GetMethod(name, InstancePrivate)!.Invoke(view, arguments);

    private static async Task OnDispatcher(Func<Task> run)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await run();
                    completion.SetResult();
                }
                catch (Exception ex) { completion.SetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}

[Collection("Exclusive routing settings file")]
public sealed class DisplayDefaultDiskPersistenceTests
{
    [Fact]
    public void Fallback_default_and_permission_commit_together_on_disk_and_rollback_on_denied_replace()
    {
        // Same isolated-profile guard as V22DesktopContractTests; never write owner settings.
        string path = Path.GetFullPath(AppSettings.FilePath);
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), path, StringComparison.OrdinalIgnoreCase);
        Assert.False(AppProfile.UsesDefaultDataRoot);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        bool saveDisabled = AppSettings.SaveDisabled;
        var a = new MonitorInfo("DISPLAY1", "Main fixture", 0, 0, 1920, 1080) { CaptureIdentity = "fixture-a" };
        var b = a with { DeviceName = "DISPLAY2", Left = 1920, CaptureIdentity = "fixture-b" };
        var s = new AppSettings { RecordingEnabled = false, AllowRecordingDisplaysByDefault = false,
            AllowedRecordingDisplays = [a.CaptureIdentity!, b.CaptureIdentity!] };
        try
        {
            AppSettings.SaveDisabled = false;
            Assert.True(s.TrySave()); // Actual null-preference file.
            s = AppSettings.Parse(File.ReadAllText(path));
            Assert.Null(s.RecordMonitorIdentity);
            Assert.True(CaptureSourcePolicy.TryNormalizeManualDefault(s, [b, a], state => state.TrySave()));
            var reopened = AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal(a.CaptureIdentity, reopened.RecordMonitorIdentity);
            Assert.Equal(a.DeviceName, reopened.RecordMonitor);
            byte[] before = File.ReadAllBytes(path);
            int revision = s.ManualDesktopPolicyRevision;
            // Deny deletion/replacement of the existing settings file on Windows.
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.False(Recorder.TrySetConnectedDisplayPermission(s, a.CaptureIdentity!, false,
                    [a, b], state => state.TrySave()));
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Equal(a.CaptureIdentity, s.RecordMonitorIdentity);
            Assert.Equal(a.DeviceName, s.RecordMonitor);
            Assert.Equal(new[] { a.CaptureIdentity!, b.CaptureIdentity! }, s.AllowedRecordingDisplays);
            Assert.Equal(revision, s.ManualDesktopPolicyRevision);
            Assert.True(Recorder.TrySetConnectedDisplayPermission(s, a.CaptureIdentity!, false,
                [a, b], state => state.TrySave()));
            reopened = AppSettings.Parse(File.ReadAllText(path));
            Assert.Equal(b.CaptureIdentity, reopened.RecordMonitorIdentity);
            Assert.Equal(b.DeviceName, reopened.RecordMonitor);
            Assert.Equal(new[] { b.CaptureIdentity! }, reopened.AllowedRecordingDisplays);
            Assert.False(CaptureSourcePolicy.HasExplicitDisplayPermission(reopened, a.CaptureIdentity!));
            Assert.Same(b, AppHost.ResolveManualTarget(reopened, [a, b]));
            Assert.Null(AppHost.ResolveManualTarget(reopened, [a]));
            Assert.False(reopened.RecordingEnabled);
        }
        finally
        {
            AppSettings.SaveDisabled = saveDisabled;
            if (previous == null) File.Delete(path); else File.WriteAllBytes(path, previous);
        }
    }
}
