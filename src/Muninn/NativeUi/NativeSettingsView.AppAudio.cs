using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Muninn.Recording;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using ProgressBar = System.Windows.Controls.ProgressBar;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private static string DescribeAppAudio(AppAudioSelection value)
    {
        if (!value.IsValid) return UiText.Get("appaudio.invalid");
        if (value.Empty) return UiText.Get(value.MicrophoneId == null ? "appaudio.silent" : "appaudio.only.mic");
        int tracks = AudioSourcePlan.ForApps(value).AudioTracks;
        if (value.Mixer is {Enabled:true})
            return UiText.Format(value.MicrophoneId == null ? "appaudio.grouped" : "appaudio.grouped.mic", tracks);
        if (value.MicrophoneId != null) return UiText.Format("appaudio.summary", tracks);
        return tracks == 1 ? UiText.Get("appaudio.single") : UiText.Format("appaudio.summary.no.mic", tracks);
    }

    // App audio starts with every app recorded; people untick what they don't want. A saved pick of
    // specific apps, or the switch turned off by hand, stays as it was.
    private static AppAudioSelection EveryAppByDefault(AppAudioSelection saved) =>
        saved is { Mixer: null, Game: null, Chat: null, Music: null }
            ? saved with { Enabled = true, Mixer = new(Enabled: true) }
            : saved with { Enabled = true };

    // A list is a user-requested snapshot only. Never reattach a saved process by name or PID.
    private sealed class AppAudioPickers(Func<Task<IReadOnlyList<AppAudioCandidate>>>? listApps)
    {
        private IReadOnlyList<AppAudioCandidate>? apps;
        private readonly List<(ProgressBar Bar, string Id, EndpointFlow Flow)> meters = [];
        private long latestGeneration;
        private bool listing;
        private string? error;

        internal bool Missing(AppAudioSelection selection, IReadOnlyList<AudioEndpoint> endpoints, bool checkedDevices)
        {
            bool MissingProcess(AppAudioProcess? p) => p != null && apps != null && !apps.Any(a => a.Process == p);
            return (selection.Mixer is not { Enabled:true } && (MissingProcess(selection.Game) || MissingProcess(selection.Chat) || MissingProcess(selection.Music))) ||
                checkedDevices && selection.MicrophoneId is { } id && !endpoints.Any(e =>
                    EndpointAudio.SameDevice(e.Flow, e.Id, EndpointFlow.Microphone, id));
        }

        internal void UpdateMeters(AudioGraphReading? reading, AppAudioSelection saved, AppAudioSelection draft)
        {
            if (reading?.Generation is long current && current > latestGeneration) latestGeneration = current;
            bool active = draft.Enabled && saved == draft && reading?.AppAudio == draft &&
                reading.Generation == latestGeneration && latestGeneration > 0;
            foreach (var (bar, id, flow) in meters)
            {
                // Removing a role does not renumber streams in the active file.
                int index = active ? Array.FindIndex(reading!.Lanes, entry => entry.Track.Enabled &&
                    EndpointAudio.SameDevice(entry.Track.Flow, entry.Track.DeviceId, flow, id)) : -1;
                var lane = index >= 0 ? reading!.Lanes[index] : null;
                var signal = lane?.Status;
                bool valid = lane != null &&
                    signal is { Stage: EndpointStage.Streaming, HResult: >= 0, RecentPeak: not null } &&
                    signal.TrackIndex == index && signal.Flow == flow;
                bar.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;
                bar.Value = valid ? MicrophoneSignal.MeterValue(signal!.RecentPeak!.Value) : 0;
            }
        }

        private static string FriendlyName(AppAudioProcess process) => MixerConfig.Friendly(process.Name);

        private static Button ActionButton(string label, string id, Action click)
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 2, 0, 2) };
            button.SetResourceReference(FrameworkElement.StyleProperty, "StandardButton");
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) => click();
            return button;
        }

        private static void AddPicker(Panel rows, AppAudioCandidate[] choices, Action<AppAudioProcess> add)
        {
            var label = UiText.Get("appaudio.search");
            rows.Children.Add(Text(label, "Fg1", 13, FontWeights.SemiBold));
            var search = new System.Windows.Controls.TextBox { Margin = new Thickness(0, 4, 0, 6) };
            AutomationProperties.SetName(search, label);
            AutomationProperties.SetAutomationId(search, "AppAudioSearch");
            rows.Children.Add(search);
            rows.Children.Add(SourceSwitch(UiText.Get("appaudio.background"), "AppAudioBackground", false, out var background));
            var results = new StackPanel { Margin = new Thickness(0, 4, 0, 10) };
            rows.Children.Add(results);
            void Show(int count)
            {
                results.Children.Clear();
                string query = search.Text.Trim();
                // Keep the explicit picker process-specific. Surface one tray instance
                // per app unless the user requests every background process.
                var front = choices.Where(MixerConfig.Prominent).GroupBy(a => MixerConfig.KeyFor(a.Process.Name))
                    .SelectMany(g => g.Any(a => a.HasWindow) ? g.Where(a => a.HasWindow)
                        : g.OrderByDescending(a => a.HasSession).ThenBy(a => a.Process.Started).Take(1)).ToHashSet();
                var matches = choices.Where(a => (front.Contains(a) || background.IsChecked == true || query.Length > 0) &&
                    (a.Process.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    FriendlyName(a.Process).Contains(query, StringComparison.CurrentCultureIgnoreCase)))
                    .OrderByDescending(a => a.HasWindow).ThenBy(a => FriendlyName(a.Process), StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(a => a.Process.Pid).ToArray();
                if (matches.Length == 0) results.Children.Add(Note(UiText.Get("appaudio.noresults")));
                foreach (var app in matches.Take(count))
                {
                    string name = FriendlyName(app.Process);
                    if (!app.HasWindow || matches.Count(a => FriendlyName(a.Process) == name) > 1)
                        name = UiText.Format("appaudio.app.label", name, app.Process.Pid);
                    var button = ActionButton(UiText.Format("appaudio.add", name), $"AppAudioAdd{app.Process.Pid}", () => add(app.Process));
                    button.HorizontalContentAlignment = HorizontalAlignment.Left;
                    results.Children.Add(button);
                }
                if (matches.Length > count)
                    results.Children.Add(ActionButton(UiText.Get("appaudio.more"), "AppAudioMore", () => Show(count + 6)));
            }
            search.TextChanged += (_, _) => Show(6);
            background.Checked += (_, _) => Show(6);
            background.Unchecked += (_, _) => Show(6);
            Show(6);
        }

        internal void Render(Panel rows, IReadOnlyList<AudioEndpoint> endpoints, bool checkedDevices,
            Func<AppAudioSelection> read, Action<AppAudioSelection> update, Action redraw)
        {
            meters.Clear();
            void Meter(string label, string id, string? meterId, bool mic = false)
            {
                if (meterId == null) return;
                var bar = AudioLevel();
                bar.Visibility = Visibility.Collapsed;
                AutomationProperties.SetName(bar, UiText.Format("appaudio.meter", label));
                AutomationProperties.SetAutomationId(bar, id + "Meter");
                meters.Add((bar, meterId, mic ? EndpointFlow.Microphone : EndpointFlow.Playback));
                rows.Children.Add(bar);
            }

            var selection = read();
            if (selection.Mixer is {Enabled:true})
            {
                rows.Children.Add(Note(UiText.Get("appaudio.scope")));
                foreach (var (key,title) in selection.Mixer.Layout())
                    Meter(title,"MixerLane"+key,"muninn:mixer:"+key);
            }
            else
            {
                rows.Children.Add(Note(UiText.Get("appaudio.intro")));
                rows.Children.Add(Note(UiText.Get("appaudio.privacy")));
                AppAudioProcess?[] slots = [selection.Game, selection.Chat, selection.Music];
                void Change(int index, AppAudioProcess? value)
                {
                    if (read() != selection) return;
                    update(index switch
                    {
                        0 => selection with { Game = value },
                        1 => selection with { Chat = value },
                        _ => selection with { Music = value }
                    });
                    redraw();
                    rows.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
                }

                var refresh = new Button { Content = apps == null ? UiText.Get("appaudio.list") : UiText.Get("appaudio.refresh"),
                    HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 4),
                    IsEnabled = !listing && listApps != null };
                refresh.SetResourceReference(FrameworkElement.StyleProperty, "StandardButton");
                AutomationProperties.SetAutomationId(refresh, "AppAudioList");
                AutomationProperties.SetName(refresh, (string)refresh.Content);
                refresh.Click += async (_, _) =>
                {
                    if (listing || listApps == null) return;
                    listing = true;
                    refresh.IsEnabled = false;
                    try
                    {
                        apps = (await listApps()).Where(a => a.Process.IsValid).DistinctBy(a => a.Process.Pid).ToArray();
                        error = apps.Count == 0 ? UiText.Get("appaudio.empty") : null;
                    }
                    catch
                    {
                        apps = [];
                        error = UiText.Get("appaudio.failed");
                    }
                    finally { listing = false; }
                    if (read().Enabled)
                    {
                        bool restoreFocus = rows.IsKeyboardFocusWithin;
                        redraw();
                        if (restoreFocus) rows.MoveFocus(new System.Windows.Input.TraversalRequest(
                            System.Windows.Input.FocusNavigationDirection.First));
                    }
                };
                rows.Children.Add(refresh);
                if (listApps == null) rows.Children.Add(Note(UiText.Get("appaudio.preview")));
                else if (error != null) rows.Children.Add(Note(error));

                void Track(int index, string id, string lane)
                {
                    if (slots[index] is not { } process) return;
                    string label = process.IsValid ? FriendlyName(process) : UiText.Get("appaudio.invalid");
                    if (slots.Count(p => p?.Name == process.Name) > 1)
                        label = UiText.Format("appaudio.app.label", label, process.Pid);
                    if (apps != null && !apps.Any(a => a.Process == process))
                        label = UiText.Format("appaudio.unavailable", label);
                    var row = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
                    var remove = ActionButton(UiText.Get("appaudio.remove"), id + "Remove", () => Change(index, null));
                    AutomationProperties.SetName(remove, UiText.Format("appaudio.remove.name", label));
                    DockPanel.SetDock(remove, Dock.Right);
                    row.Children.Add(remove);
                    var name = Text(label, "Fg1", 13, FontWeights.SemiBold);
                    AutomationProperties.SetAutomationId(name, id);
                    row.Children.Add(name);
                    rows.Children.Add(row);
                    Meter(label, id, lane);
                }
                Track(0, "AppAudioGame", "muninn:app:game");
                Track(1, "AppAudioChat", "muninn:app:chat");
                Track(2, "AppAudioMusic", "muninn:app:music");

                int free = Array.IndexOf(slots, null);
                if (free < 0) rows.Children.Add(Note(UiText.Get("appaudio.full")));
                else if (apps is { Count: > 0 })
                    AddPicker(rows, apps.Where(a => !slots.Any(p => p?.Pid == a.Process.Pid)).ToArray(),
                        process => Change(free, process));

            }
            var mics = endpoints.Where(e => e.Flow == EndpointFlow.Microphone).ToList();
            var micId = selection.MicrophoneId;
            if (micId != null && !mics.Any(e => StringComparer.OrdinalIgnoreCase.Equals(e.Id, micId)))
                mics.Add(new(EndpointFlow.Microphone, micId, checkedDevices ? UiText.Get("appaudio.mic.missing") : UiText.Get("appaudio.unknown"), false));
            var names = mics.Select(e => e.Name).Prepend(UiText.Get("appaudio.off")).ToArray();
            var micLabel = UiText.Get("appaudio.mic");
            rows.Children.Add(Text(micLabel, "Fg1", 13, FontWeights.SemiBold));
            var picker = new ComboBox { ItemsSource = names,
                SelectedIndex = mics.FindIndex(e => StringComparer.OrdinalIgnoreCase.Equals(e.Id, micId)) + 1,
                IsEnabled = names.Length > 1, Margin = new Thickness(0, 4, 0, 8) };
            AutomationProperties.SetName(picker, micLabel);
            AutomationProperties.SetAutomationId(picker, "AppAudioMicrophone");
            AutomationProperties.SetHelpText(picker, UiText.Get("appaudio.mic.hint"));
            picker.SelectionChanged += (_, _) =>
            {
                int i = picker.SelectedIndex;
                if (i < 0 || !read().Enabled) return;
                update(read() with { MicrophoneId = i == 0 ? null : mics[i - 1].Id });
                redraw();
                if (picker.IsKeyboardFocusWithin)
                    rows.Children.OfType<ComboBox>().LastOrDefault()?.Focus();
            };
            rows.Children.Add(picker);
            Meter(micLabel, "AppAudioMicrophone", micId, true);
        }
    }
}
