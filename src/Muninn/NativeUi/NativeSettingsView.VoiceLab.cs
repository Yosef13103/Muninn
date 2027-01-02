using System.Globalization;
using System.Resources;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Muninn.Recording.Voice;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private static readonly ResourceManager VoiceStrings = new("Muninn.NativeUi.VoiceStrings", typeof(NativeSettingsView).Assembly);

    internal static string VoiceText(string key) => VoiceStrings.GetString(key, UiText.Culture) ?? key;

    private void BuildVoiceLab(SectionUi section)
    {
        if (!AppProfile.IsPersonal) return;
        var group = Group(section, VoiceText("title"));
        var choose = ActionButton(VoiceText("choose"), "VoiceChooseModels");
        var download = ActionButton(VoiceText("download"), "VoiceDownloadModels");
        download.Margin = choose.Margin = new Thickness(0, 0, 8, 6); // one line, one level
        var model = Note("");
        model.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(model, "VoiceModelState");
        AutomationProperties.SetLiveSetting(model, AutomationLiveSetting.Polite);
        var buttons = new WrapPanel { Children = { download, choose } };
        Row(group, VoiceText("models"), VoiceText("files"), new StackPanel { Children = { buttons, model } });

        var consent = new CheckBox { Content = VoiceText("consent") };
        AutomationProperties.SetAutomationId(consent, "VoiceMicConsent");
        consent.SetResourceReference(ForegroundProperty, "Fg1");
        Row(group, VoiceText("mic"), VoiceText("privacy"), consent);

        var enroll = ActionButton(VoiceText("enroll"), "VoiceEnroll");
        var test = ActionButton(VoiceText("test"), "VoiceTest");
        var arm = ActionButton(VoiceText("arm"), "VoiceArm");
        var stop = ActionButton(VoiceText("stop"), "VoiceStop");
        var forget = ActionButton(VoiceText("forget"), "VoiceForget");
        var status = Note("");
        status.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(status, "VoiceStatus");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var actions = new WrapPanel { Children = { enroll, test, arm, stop, forget } };
        var controls = new StackPanel { Children = { actions, status } };
        Row(group, VoiceText("phrase"), VoiceText("instructions"), controls);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        VoiceLab? lab = null;
        string? result = null;
        bool downloadStopped = false;
        bool Live() => NativeWindow.LiveRecorderAllowed && lab is { Available: true } && App.Host?.VoiceLab == lab;

        void Refresh()
        {
            bool live = Live();
            bool busy = lab?.Checking == true;
            bool active = lab?.Activity != null;
            bool ready = live && !busy && lab?.Models?.State == VoiceModelState.Ready;
            bool trained = lab?.Phrase == VoiceProfileState.Ready;
            choose.IsEnabled = live && !busy && !active;
            download.IsEnabled = lab?.Downloading == true || choose.IsEnabled && !ready;
            download.Content = VoiceText(lab?.Downloading == true ? "cancelDownload" : "download");
            consent.IsEnabled = ready || active;
            enroll.IsEnabled = ready && !active && consent.IsChecked == true;
            test.IsEnabled = arm.IsEnabled = enroll.IsEnabled && trained;
            stop.IsEnabled = active;
            forget.IsEnabled = choose.IsEnabled && lab?.Phrase != VoiceProfileState.Missing;
            model.Text = VoiceText(lab is { LocalProfile: false } ? "localProfile" :
                !live ? "preview" : lab?.Downloading == true ? "downloading" : busy ? "checking" :
                downloadStopped && !ready ? "downloadStopped" : lab?.Models?.State switch
            {
                VoiceModelState.Ready => "ready",
                VoiceModelState.Tampered => "mismatch",
                VoiceModelState.Unreadable => "unreadable",
                _ => "missing"
            });
            if (lab?.Status is { } state)
            {
                if (state.ModelProblem != null)
                {
                    lab.Stop();
                    result = "failed";
                    Refresh();
                    return;
                }
                if (lab.Activity != VoiceAction.Arm && state.Mode == "idle")
                {
                    lab.Stop();
                    result = state.Message ?? "ended";
                    Refresh();
                    return;
                }
                status.Text = !state.Available ? VoiceText("paused")
                    : !lab.Receiving ? VoiceText("starting")
                    : state.Mode == "enrolling" ? string.Format(UiText.Culture ?? CultureInfo.CurrentCulture,
                        VoiceText("progress"), state.Samples, VoiceText(state.Message ?? "speak"))
                    : state.Mode == "testing" ? VoiceText(state.LastScore == null ? "testing" : state.LastMatch ? "match" : "miss")
                    : VoiceText("armed");
            }
            else status.Text = VoiceText(result ?? (trained ? "saved" :
                lab?.Phrase is null or VoiceProfileState.Missing ? "empty" : "invalid"));
            timer.IsEnabled = controls.IsVisible && (active || busy);
        }

        void Start(VoiceAction action)
        {
            if (!controls.IsVisible || !Live()) return;
            result = lab!.Start(action, consent.IsChecked == true, AppSettings.Current.Voice.Sensitivity) ? null : "noMic";
            Refresh();
        }

        void Stop()
        {
            lab?.Stop();
            result = null;
            Refresh();
        }

        timer.Tick += (_, _) => Refresh();
        consent.Checked += (_, _) => Refresh();
        consent.Unchecked += (_, _) => Stop();
        enroll.Click += (_, _) => Start(VoiceAction.Enroll);
        test.Click += (_, _) => Start(VoiceAction.Test);
        arm.Click += (_, _) => Start(VoiceAction.Arm);
        stop.Click += (_, _) => consent.IsChecked = false;
        forget.Click += (_, _) =>
        {
            if (!Live() || Window.GetWindow(this) is not { } owner ||
                !Views.ModalDialog.AskConfirmation(owner, VoiceText("confirm"), VoiceText("title"), VoiceText("forget"))) return;
            result = lab!.Forget() ? "deleted" : "deleteFailed";
            Refresh();
        };
        download.Click += async (_, _) =>
        {
            if (lab is not { } current || !Live()) return;
            if (current.Downloading) { current.CancelDownload(); return; }
            result = null;
            consent.IsChecked = false;
            var task = current.DownloadAsync();
            Refresh();
            downloadStopped = !await task;
            Refresh();
        };
        choose.Click += async (_, _) =>
        {
            if (!Live() || Window.GetWindow(this) is not { } owner) return;
            var picker = new Microsoft.Win32.OpenFolderDialog { Title = VoiceText("choose") };
            if (picker.ShowDialog(owner) != true || !Live()) return;
            downloadStopped = false;
            result = null;
            var check = lab!.CheckAsync(picker.FolderName);
            Refresh();
            await check;
            Refresh();
        };
        controls.IsVisibleChanged += async (_, _) =>
        {
            if (!controls.IsVisible)
            {
                timer.Stop();
                if (lab?.Activity != VoiceAction.Arm) consent.IsChecked = false;
                return;
            }
            lab = NativeWindow.LiveRecorderAllowed ? App.Host?.VoiceLab : null;
            consent.IsChecked = lab?.Activity == VoiceAction.Arm;
            if (lab is { Models: null })
            {
                var check = lab.CheckDefaultAsync();
                Refresh();
                await check;
            }
            Refresh();
        };
        Refresh();
    }
}
