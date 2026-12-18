using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QuickClip.Views;
using QuickClip.Recording;
using QuickClip.Shell;
using Button = System.Windows.Controls.Button;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private readonly Dictionary<string, RadioButton> guideCategories = new(StringComparer.Ordinal);

    internal static bool ShouldOfferSetup(AppSettings settings) =>
        !settings.ReplayOnboardingCompleted && (!settings.LoadedFromFile || settings.GuidedSetupStep.HasValue);

    private readonly Border setupGuideSlot = new();
    private Border? setupReviewRow;
    private Func<bool>? canShowSetupReview;
    private Func<bool>? setupGuideActive;

    internal void AttachSetupGuide(SetupGuide guide)
    {
        guide.Attach(setupGuideSlot, ApplyFilter, resolveTargets:GuideTargets);
        recordingPageChanged+=guide.RefreshTargets;
        setupGuideActive=()=>guide.Active||guide.ShowingCompletion;
        ApplyFilter();
        Present(guide.Refresh);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (IsLoaded && IsVisible && ReferenceEquals(setupGuideSlot.Child, guide.Card))
                guide.OfferOnEntry();
        }));
    }

    private IEnumerable<FrameworkElement> GuideTargets(int step)
    {
        if(search.Text.Length>0||selected!=GuideCategory(step))return [];
        string[] names=step switch
        {
            0=>["Instant replay"],4=>["Picture","Motion and detail"],6=>["Displays"],
            3=>["Sources"],2=>["Recording hotkeys"],7=>["Clip notifications","Feedback channels"],
            8=>["Clips folder and exports"],_=>[],
        };
        return sections.Where(s=>s.Key==selected).SelectMany(s=>s.Groups)
            .Where(g=>names.Contains(g.Label)).Select(g=>g.Root).ToArray();
    }

    // Stable persisted IDs keep old settings readable. The native route order follows
    // V2.2; legacy save-location (1) resumes at the beginning rather than skipping consent.
    internal static readonly int[] NativeGuideStages = [0,4,6,3,5,9,2,7,8];
    internal static int GuideIndex(int stage) => Math.Max(0,Array.IndexOf(NativeGuideStages,stage));
    internal static string GuideCategory(int stage) => stage switch
    {
        4 => "quality", 6 => "capture", 3 => "audio", 5 or 9 => "games",
        2 => "hotkeys", 7 => "notifications", 8 => "storage", _ => "recording",
    };
    internal static (string Title,string Hint) GuideWords(int stage) => stage switch
    {
        0 => ("Instant replay and clip length","Choose how far back Save clip reaches."),
        4 => ("Video quality","Choose the recording picture, detail and frame rate."),
        6 => ("Allowed displays","Only allow displays you want recorded. Display capture can include private messages."),
        3 => ("Audio sources","Choose the audio sources you want included in new clips."),
        5 => ("Games to record","Review detected games and choose which may record."),
        9 => ("Discord companion","Review Discord companion preferences. You can open its settings below."),
        2 => ("Save shortcut","Choose a shortcut for saving clips."),
        7 => ("Notifications","Choose the feedback you want when saving clips."),
        8 => ("Save location","Choose where clips go and review your choices before finishing."),
        _ => ("Instant replay and clip length","Choose how far back Save clip reaches."),
    };
    internal void SelectSetupStep(int step)
    {
        var category = GuideCategory(step);
        guideCategories[category].IsChecked = true;
        Select(category);
    }

    // Keep the same guide across workspaces. Recorder transactions still own completion and consent.
    internal sealed class SetupGuide(AppSettings settings, Func<bool> admitted, Func<int, bool> saveStep,
        Func<Task<bool>> beginReview, Func<Task<string?>> complete, Action<int> navigate)
    {
        private Border? slot;
        private Action? updateWorkspace;
        private bool offeredOnEntry, busy, wired, gamesOnly;
        private Func<int,IEnumerable<FrameworkElement>>? resolveTargets;
        private readonly NativeSetupRipple ripple=new();
        internal int HighlightedTargets=>ripple.TargetCount;
        internal bool Active { get; private set; }
        internal bool ShowingCompletion { get; private set; }
        internal SetupGuideCard Card { get; } = new();
        private int Step => NativeGuideStages[GuideIndex(settings.GuidedSetupStep ?? 0)];
        internal bool OnGamesStep => Active && Step is 5 or 9;
        internal bool OnDiscordStep => Active && Step == 9;

        internal void Attach(Border? host, Action? update = null, bool gamesOnly = false,Func<int,IEnumerable<FrameworkElement>>? resolveTargets=null)
        {
            ripple.Clear();
            if (slot != null)
            {
                slot.Loaded-=SlotLoaded;slot.Unloaded-=SlotUnloaded;
                slot.IsVisibleChanged-=SlotChanged;slot.IsEnabledChanged-=SlotChanged;
                slot.Child = null;
            }
            slot = host;
            if (host == null) ShowingCompletion = false;
            updateWorkspace = update;
            this.gamesOnly = gamesOnly;
            this.resolveTargets=resolveTargets;
            if (host == null) return;
            if (!wired)
            {
                Card.Start.Click += (_, _) =>
                {
                    if (ShowingCompletion)
                    {
                        ShowingCompletion = false;
                        Card.SetStatus("");
                        Changed();
                        return;
                    }
                    Move(Step);
                };
                Card.Back.Click += (_, _) => { int index=GuideIndex(Step); if(index>0)Move(NativeGuideStages[index-1]); };
                Card.Pause.Click += (_, _) =>
                {
                    if (!CanAct()) return;
                    Active = false;
                    Card.SetStatus("Progress saved. Recording preference unchanged.");
                    Changed();
                };
                Card.Next.Click += async (_, _) => await ContinueAsync();
                wired = true;
            }
            host.Child = Card;
            host.Loaded+=SlotLoaded;host.Unloaded+=SlotUnloaded;
            host.IsVisibleChanged+=SlotChanged;host.IsEnabledChanged+=SlotChanged;
            Changed();
        }

        internal void OfferOnEntry()
        {
            if (offeredOnEntry || !CanAct()) return;
            offeredOnEntry = true;
            if (ShouldOfferSetup(settings)) Move(Step);
        }

        internal void Refresh()
        {
            Card.Show(settings, Step, Active, busy, ShowingCompletion);
            if (gamesOnly && !OnGamesStep) Card.Visibility = Visibility.Collapsed;
            RefreshTargets();
        }

        private void SlotLoaded(object sender,RoutedEventArgs e)=>RefreshTargets();
        private void SlotUnloaded(object sender,RoutedEventArgs e)=>ripple.Clear();
        private void SlotChanged(object sender,DependencyPropertyChangedEventArgs e)=>RefreshTargets();

        internal void RefreshTargets()
        {
            if(!Active||busy||slot is not {IsEnabled:true,Visibility:Visibility.Visible}||!admitted())
            {ripple.Clear();return;}
            if(gamesOnly)
            {
                if(!OnGamesStep){ripple.Clear();return;}
                DependencyObject? root=slot;
                while(root!=null&&root is not NativeGamesView)root=LogicalTreeHelper.GetParent(root);
                string id=OnDiscordStep?"DiscordAppCard":"GameTable";
                ripple.SetTargets(root==null?[]:Descendants(root).OfType<FrameworkElement>()
                    .Where(e=>AutomationProperties.GetAutomationId(e)==id));
            }
            else ripple.SetTargets(resolveTargets?.Invoke(Step)??[]);
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach(var nested in Descendants(child))yield return nested;
        }
        private bool CanAct() => slot is { IsEnabled: true } && admitted() && !busy;
        private void Changed()
        {
            Refresh();
            updateWorkspace?.Invoke();
        }

        private void Move(int step)
        {
            if (!CanAct() || !NativeGuideStages.Contains(step)) return;
            if (!saveStep(step))
            {
                Card.SetStatus("Could not save setup progress.",error:true);
                return;
            }
            Active = true;
            Card.SetStatus("");
            Changed();
            navigate(step);
        }

        internal async Task<bool> ReviewAsync()
        {
            if (!CanAct() || !settings.ReplayOnboardingCompleted || Active || ShowingCompletion) return false;
            var initiatingSlot = slot;
            busy = true;
            bool accepted;
            try { accepted = await beginReview(); }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Could not begin guided setup review", ex);
                accepted = false;
            }
            finally { busy = false; }
            if (!accepted || !CanAct() || slot != initiatingSlot) return false;
            Active = true;
            Card.SetStatus("");
            Changed();
            navigate(Step);
            return true;
        }

        private async Task ContinueAsync()
        {
            if (!Active || !CanAct()) return;
            int index=GuideIndex(Step);
            if (index < NativeGuideStages.Length - 1)
            {
                Move(NativeGuideStages[index+1]);
                return;
            }
            busy = true;
            bool firstCompletion = !settings.ReplayOnboardingCompleted;
            var initiatingSlot = slot;
            Card.SetStatus(settings.ReplayOnboardingCompleted ? "Finishing setup review..." :
                "Checking recording destination, displays and encoder...");
            Changed();
            try
            {
                var error = await complete();
                if (error == null)
                {
                    Active = false;
                    ShowingCompletion = firstCompletion && settings.ReplayOnboardingCompleted &&
                        slot != null && ReferenceEquals(slot, initiatingSlot);
                }
                Card.SetStatus(error??"",error:error!=null);
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Could not complete guided setup", ex);
                Card.SetStatus("Could not finish guided setup. Try again.",error:true);
            }
            finally
            {
                busy = false;
                Changed();
            }
        }
    }

    /// <summary>Presentation of the nine persisted guide stages. It renders a step it is given
    /// and exposes the actions; progress, validation and consent stay with the caller.</summary>
    internal sealed class SetupGuideCard : Border
    {
        private readonly UniformGrid progress = new() { Rows = 1, Columns = NativeGuideStages.Length, Margin = new Thickness(0, 0, -4, 12) };
        private readonly TextBlock position = Text("", "Fg3", 12, FontWeights.Normal);
        private readonly TextBlock title = Text("", "Fg1", 18, FontWeights.SemiBold);
        private readonly TextBlock hint = Note("");
        private readonly TextBlock where = Text("", "Fg3", 12, FontWeights.Normal);
        private readonly NativeSettingsColumnsPanel review = new()
        {
            MinColumnWidth = 180, MaxColumns = 3, ColumnGap = 8, RowGap = 8, Margin = new Thickness(0, 12, 0, 0),
        };
        private readonly List<TextBlock> reviewValues = new();
        private readonly DockPanel footer = new() { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };

        internal Button Start { get; } = GuideButton("Guided setup", "StartNativeGuidedSetup", "PrimaryButton");
        internal Button Back { get; } = GuideButton("Back", "NativeSetupBack", "StandardButton");
        internal Button Next { get; } = GuideButton("Continue", "NativeSetupNext", "PrimaryButton");
        internal Button Pause { get; } = GuideButton("Pause setup", "NativeSetupPause", "GhostButton");
        internal TextBlock Status { get; } = Note("");

        internal void SetStatus(string message,bool error=false)
        {
            Status.Text=message;
            Status.SetResourceReference(TextBlock.ForegroundProperty,error?"Err":"Fg3");
            AutomationProperties.SetItemStatus(Status,error?"Error":"");
        }

        internal SetupGuideCard()
        {
            Padding = new Thickness(16, 14, 16, 14);
            Margin = new Thickness(0, 14, 0, 6);
            CornerRadius = new CornerRadius(12);
            BorderThickness = new Thickness(1);
            SetResourceReference(BackgroundProperty, "Raised");
            SetResourceReference(BorderBrushProperty, "Line");
            AutomationProperties.SetAutomationId(this, "NativeGuidedSetup");
            AutomationProperties.SetAutomationId(progress, "NativeSetupProgress");
            AutomationProperties.SetAutomationId(position, "NativeSetupPosition");
            AutomationProperties.SetAutomationId(title, "NativeSetupTitle");
            AutomationProperties.SetAutomationId(review, "NativeSetupReview");
            AutomationProperties.SetAutomationId(Status, "NativeSetupStatus");
            AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
            AutomationProperties.SetLiveSetting(position, AutomationLiveSetting.Polite);
            AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);
            title.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
            for (int i = 0; i < NativeGuideStages.Length; i++)
                progress.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 4, 0) });

            var top = new DockPanel();
            DockPanel.SetDock(Pause, Dock.Right);
            top.Children.Add(Pause);
            position.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(position);

            var heading = new DockPanel();
            DockPanel.SetDock(Start, Dock.Right);
            Start.Margin = new Thickness(16, 0, 0, 0);
            Start.VerticalAlignment = VerticalAlignment.Center;
            heading.Children.Add(Start);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(title);
            words.Children.Add(hint);
            where.Margin = new Thickness(0, 4, 0, 0);
            words.Children.Add(where);
            heading.Children.Add(words);

            DockPanel.SetDock(Back, Dock.Left);
            DockPanel.SetDock(Next, Dock.Right);
            Back.TabIndex = 0; Next.TabIndex = 1;
            System.Windows.Input.KeyboardNavigation.SetTabNavigation(footer, System.Windows.Input.KeyboardNavigationMode.Local);
            footer.Children.Add(Back);
            footer.Children.Add(Next);

            var layout = new StackPanel();
            foreach (var part in new UIElement[] { progress, top, heading, review, Status, footer }) layout.Children.Add(part);
            Child = layout;
        }

        private static Button GuideButton(string label, string id, string style)
        {
            var button = new Button { Content = label };
            button.SetResourceReference(StyleProperty, style);
            AutomationProperties.SetAutomationId(button, id);
            return button;
        }

        internal void Show(AppSettings settings, int step, bool active, bool busy, bool completedNow = false)
        {
            int count = NativeGuideStages.Length, last = count - 1;
            int index=GuideIndex(step);
            Visibility = settings.ReplayOnboardingCompleted && !active && !completedNow && !settings.GuidedSetupStep.HasValue ? Visibility.Collapsed : Visibility.Visible;
            var shown = active ? Visibility.Visible : Visibility.Collapsed;
            progress.Visibility = position.Visibility = footer.Visibility = shown;
            Back.Visibility = Next.Visibility = Pause.Visibility = shown;
            Start.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            Start.IsEnabled = !busy;
            for (int i = 0; i < count; i++)
                ((Border)progress.Children[i]).SetResourceReference(BackgroundProperty, i <= index ? "AccentFg" : "Press");
            AutomationProperties.SetName(progress, $"Step {index + 1} of {count}");
            position.Text = $"Step {index + 1} of {count}";
            title.Text = completedNow ? "You're ready to make memories." : active ? GuideWords(step).Title : "Recording setup";
            hint.Text = completedNow ? "Never lose a memory. Muninn is the name of Odin's raven, traditionally interpreted as memory." :
                active ? GuideWords(step).Hint :
                settings.ReplayOnboardingCompleted ? "Resume reviewing your preferences. Recording remains unchanged." :
                "Configure recording sources, permissions and feedback before enabling replay.";
            where.Text = completedNow ? (RecordingHotkeys.Read(settings, RecordingCommand.SaveClip) is { IsEmpty: false } shortcut
                ? $"Save a moment with {shortcut}. Recording permissions still apply."
                : "Set a Save clip shortcut in Hotkeys. Recording permissions still apply.") : active ? step switch
            {
                8 => "Set this below in Storage & library.", 2 => "Set this below in Hotkeys.", 3 => "Set this below in Audio.",
                4 => "Set this below in Video quality.", 6 => "Set this below in Capture & displays.",
                7 => "Set this below in Notifications.", 9 => "Open Discord settings below to review the companion.", _ => "",
            } : "";
            where.Visibility = where.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Start.Content = completedNow ? "Done" : settings.GuidedSetupStep.HasValue ? "Resume setup" : "Guided setup";
            AutomationProperties.SetName(Start, (string)Start.Content);
            Back.IsEnabled = !busy && index > 0;
            Next.IsEnabled = Pause.IsEnabled = !busy;
            Next.Content = index == last
                ? settings.ReplayOnboardingCompleted ? "Finish review" : "Enable recording and finish"
                : "Next";
            AutomationProperties.SetName(Next, (string)Next.Content);
            review.Visibility = active && index == last ? Visibility.Visible : Visibility.Collapsed;
            if (review.Visibility != Visibility.Visible) return;
            var values = Review(settings);
            // Keep the review controls stable when a preference changes or validation starts.
            for (int i = 0; i < values.Length; i++)
            {
                var (label, value) = values[i];
                if (i < reviewValues.Count)
                {
                    if (reviewValues[i].Text != value) reviewValues[i].Text = value;
                    continue;
                }
                var words = new StackPanel();
                words.Children.Add(Text(label, "Fg2", 12, FontWeights.Normal));
                var valueText = Text(value, "Fg1", null, FontWeights.SemiBold);
                reviewValues.Add(valueText);
                words.Children.Add(valueText);
                var tile = new Border { Child = words, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
                tile.SetResourceReference(BackgroundProperty, "Panel");
                tile.SetResourceReference(BorderBrushProperty, "Line2");
                review.Children.Add(tile);
            }
        }

        // Stored choices only. Displays and encoder are checked by the real completion request.
        internal static (string Label, string Value)[] Review(AppSettings settings) =>
        [
            ("Save location", settings.ClipsFolder),
            ("Save shortcut", RecordingHotkeys.Read(settings, RecordingCommand.SaveClip) is { IsEmpty: false } key ? key.ToString() : "Not assigned"),
            ("Clip length", RecordingPresets.DurationLabel(settings.BufferSeconds)),
            ("Picture", PictureLabel(settings)),
            ("Frame rate", settings.RecordFps + " fps"),
            ("Detail", RecordingPresets.Label(settings.RecordQuality)),
        ];
    }

    private void BuildRecordingFolder(GroupUi group, AppSettings settings)
    {
        var host = App.Host!;
        bool Admitted() => NativeWindow.LiveRecorderAllowed && ReferenceEquals(App.Host, host) &&
            IsLoaded && IsVisible && Window.GetWindow(this) is NativeWindow;
        var keep = new System.Windows.Controls.CheckBox { Content="Keep previous folder in Gallery when changing location",
            IsChecked=true, Margin=new Thickness(0,4,0,8) };
        AutomationProperties.SetAutomationId(keep,"KeepPreviousRecordingFolder");
        var sources = new StackPanel { Margin=new Thickness(0,8,0,0) };
        var sourceStatus=RecordingStatus("RetainedRecordingFolderResult");
        var wrapper=new StackPanel();
        var diskWarning=Note("This destination is backed by hard disks. Saving and combining clips may take longer, especially during other disk activity.");
        AutomationProperties.SetAutomationId(diskWarning,"RecordingDestinationHddWarning");
        diskWarning.SetResourceReference(TextBlock.ForegroundProperty,"Warn");
        diskWarning.Visibility=Visibility.Collapsed;
        CancellationTokenSource? diskProbe=null;
        async Task RefreshDiskWarningAsync()
        {
            diskProbe?.Cancel();
            var probe=new CancellationTokenSource();diskProbe=probe;
            diskWarning.Visibility=Visibility.Collapsed;
            string destination=settings.ClipsFolder;
            try
            {
                bool confirmed=await Recorder.Instance.IsRecordingDestinationHddAsync(destination,probe.Token);
                if(ReferenceEquals(diskProbe,probe)&&!probe.IsCancellationRequested&&wrapper.IsLoaded&&Admitted()&&
                    QuickClip.Library.SavedRecordingFolders.Paths.Equals(destination,settings.ClipsFolder))
                    diskWarning.Visibility=confirmed?Visibility.Visible:Visibility.Collapsed;
            }
            catch(OperationCanceledException){}
            finally{if(ReferenceEquals(diskProbe,probe))diskProbe=null;probe.Dispose();}
        }
        wrapper.Loaded+=async(_,_)=>await RefreshDiskWarningAsync();
        wrapper.Unloaded+=(_,_)=>diskProbe?.Cancel();
        bool sourceBusy=false,keepConfirmed=true;
        void RefreshSources()
        {
            sources.Children.Clear();
            var roots=QuickClip.Library.SavedRecordingFolders.Additional(settings);
            sources.Children.Add(Note(roots.Length==0?"No additional Gallery folders.":"Additional Gallery folders"));
            foreach(var source in roots)
            {
                var item=new DockPanel { Margin=new Thickness(0,4,0,4), LastChildFill=true };
                var remove=ActionButton("Remove from Gallery","RemoveRecordingFolder:"+source);
                DockPanel.SetDock(remove,Dock.Right);item.Children.Add(remove);
                var pathLabel=Note(source);pathLabel.TextWrapping=TextWrapping.Wrap;item.Children.Add(pathLabel);
                remove.Click+=async(_,_)=>{
                    if(sourceBusy||!Admitted()||!sources.IsEnabled||Window.GetWindow(this) is not NativeWindow owner)return;
                    sourceBusy=true;wrapper.IsEnabled=false;
                    var expected=settings.ClipsFolder;
                    try
                    {
                        if(!await owner.ConfirmOperationOverlayAsync("Remove Gallery folder?",
                            $"Stop showing recordings from this folder:\n{source}\n\nFiles remain on disk. Nothing is deleted.",
                            "Remove from Gallery",warning:false,confirmId:"ConfirmRemoveRecordingFolder"))return;
                        if(!Admitted())return;
                        bool accepted=await host.RequestRemoveRecordingSourceAsync(expected,source);
                        sourceStatus.Text=accepted?"Folder removed from Gallery. Media was not deleted.":"Folder removal not confirmed.";
                        sourceStatus.SetResourceReference(TextBlock.ForegroundProperty,accepted?"Ok":"Err");
                        if(accepted){RefreshSources();owner.RequestRecorderLibraryRefresh();}
                    }
                    catch(Exception ex)
                    {
                        Log.Failure(DiagnosticCategory.Settings,"Additional Gallery folder removal failed",ex);
                        sourceStatus.Text="Could not remove the Gallery folder.";
                        sourceStatus.SetResourceReference(TextBlock.ForegroundProperty,"Err");
                    }
                    finally{sourceBusy=false;wrapper.IsEnabled=true;}
                };
                sources.Children.Add(item);
            }
        }
        var panel = CreateRecordingFolderControls(()=>Admitted()&&!sourceBusy, () => settings.ClipsFolder,
            original => Admitted() && Window.GetWindow(this) is NativeWindow pickerOwner
                ? ChooseRecordingFolderAsync(pickerOwner, original)
                : Task.FromResult<string?>(null),
            async folder =>
            {
                bool requestedKeep=keep.IsChecked==true;
                bool invalidPrevious=requestedKeep&&!QuickClip.Library.SavedRecordingFolders.CanRetainPrevious(settings);
                keepConfirmed=requestedKeep&&!invalidPrevious;
                return Admitted() && Window.GetWindow(this) is NativeWindow window &&
                    await window.ConfirmOperationOverlayAsync("Change recordings location?",
                        $"New clips will use this folder:\n{folder}\n\nExisting recordings stay in place. "+
                        (invalidPrevious?"The previous folder is not a safe Gallery source and cannot be retained. Your media remains on disk.":keepConfirmed?"The previous folder remains a Gallery source.":"The previous folder will no longer appear in Gallery."),
                        keepConfirmed?"Change and keep old folder":"Change without old folder", warning:true,confirmId:"ConfirmRecordingFolderChange");
            },
            (expected,folder)=>host.RequestRecordingFolderAsync(expected,folder,keepConfirmed),
            () => {RefreshSources();_=RefreshDiskWarningAsync();if (Admitted() && Window.GetWindow(this) is NativeWindow window) window.RequestRecorderLibraryRefresh();},
            busy=>{keep.IsEnabled=!busy;sources.IsEnabled=!busy;});
        wrapper.Children.Add(keep);wrapper.Children.Add(panel);wrapper.Children.Add(diskWarning);wrapper.Children.Add(sources);wrapper.Children.Add(sourceStatus);
        RefreshSources();
        Row(group, "Clips", "Choose a local writable recording destination. Existing media is never moved.", wrapper);
    }

    // Use the native Explorer folder picker owned by Muninn. Yield before opening
    // the modal so the pending control state is painted; validation remains off
    // the dispatcher. Test delegates never open a physical dialog.
    internal async Task<string?> ChooseRecordingFolderAsync(NativeWindow window, string initial,
        Func<string,string?>? chooseNative = null)
    {
        if(chooseNative==null)
        {
            if(!window.IsLoaded||!window.IsVisible)return null;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            if(!window.IsLoaded||!window.IsVisible)return null;
            var picker=new Microsoft.Win32.OpenFolderDialog
            {
                Title="Choose recordings folder",
                Multiselect=false
            };
            if(Directory.Exists(initial))picker.InitialDirectory=initial;
            chooseNative=_=>picker.ShowDialog(window)==true?picker.FolderName:null;
        }
        var chosen=chooseNative(initial);
        if(string.IsNullOrWhiteSpace(chosen))return null;
        return (await Task.Run(()=>InspectRecordingFolder(chosen,true))).Path;
    }

    internal sealed record RecordingFolderListing(string Path, string[] Children, bool Truncated);

    internal static RecordingFolderListing InspectRecordingFolder(string requested, bool selectFolder)
    {
        string path = QuickClip.Discovery.CatalogPaths.LocalPath(requested.Trim()) ??
            throw new ArgumentException("Choose a local absolute path.");
        if (new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new ArgumentException("Choose a fixed local drive.");
        bool root = QuickClip.Library.SavedRecordingFolders.Paths.Equals(path, Path.GetPathRoot(path));
        if (selectFolder || !root) path = QuickClip.Library.LibraryFiles.RootPath(path);
        if (QuickClip.Library.LibraryFiles.InspectPath(path, directory: true) != QuickClip.Library.ClipAvailability.Available)
            throw new ArgumentException("Folder unavailable.");
        if (selectFolder) return new(path, [], false);
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint | FileAttributes.Offline };
        var children = Directory.EnumerateDirectories(path, "*", options).Take(257).ToArray();
        var eligible = new List<string>();
        foreach (var child in children.Take(256))
        {
            try
            {
                string safe = QuickClip.Library.LibraryFiles.RootPath(child);
                if (QuickClip.Library.LibraryFiles.InspectPath(safe, directory: true) == QuickClip.Library.ClipAvailability.Available)
                    eligible.Add(safe);
            }
            catch (ArgumentException) { }
        }
        return new(path, eligible.Order(StringComparer.OrdinalIgnoreCase).ToArray(), children.Length > 256);
    }

    // The same controls run with the admitted host or disposable test delegates.
    internal FrameworkElement CreateRecordingFolderControls(Func<bool> admitted, Func<string> readFolder,
        Func<string, Task<string?>> pickFolder, Func<string, Task<bool>> confirm, Func<string, string, Task<bool>> save,
        Action refreshLibrary, Action<bool>? onBusy = null)
    {
        var panel = new StackPanel { MinWidth = 240 };
        var location = Note(readFolder());
        AutomationProperties.SetAutomationId(location, "RecordingFolderLocation");
        var status = RecordingStatus("RecordingFolderResult");
        var choose = ActionButton("Choose recordings folder", "ChooseRecordingFolder");
        panel.Children.Add(location); panel.Children.Add(choose); panel.Children.Add(status);
        bool busy = false;
        choose.Click += async (_, _) =>
        {
            if (busy || !admitted()) return;
            busy = true;
            choose.IsEnabled = false;
            onBusy?.Invoke(true);
            status.Text = "Choosing folder...";
            status.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
            try
            {
                var original = readFolder();
                bool StillCurrent()
                {
                    if (!admitted()) return false;
                    var current = readFolder();
                    location.Text = current;
                    if (QuickClip.Library.SavedRecordingFolders.Paths.Equals(original, current)) return true;
                    status.Text = "The recording destination changed. Choose a folder again.";
                    return false;
                }
                var selected = await pickFolder(original);
                if (string.IsNullOrWhiteSpace(selected)) { status.Text=""; return; }
                if (!StillCurrent()) return;
                if (QuickClip.Library.SavedRecordingFolders.Paths.Equals(original, selected)) { status.Text="Already using this folder."; return; }
                status.Text="Awaiting confirmation...";
                if (!await confirm(selected)) { status.Text="Change cancelled."; return; }
                if (!StillCurrent()) return;
                status.Text="Saving recording destination...";
                var accepted = await save(original, selected);
                location.Text = readFolder();
                status.SetResourceReference(TextBlock.ForegroundProperty,accepted?"Ok":"Err");
                status.Text = accepted ? "Recording destination saved. Reconciling library sources now." : "Change not confirmed. See the current destination above.";
                if (accepted && admitted()) refreshLibrary();
            }
            catch (Exception ex)
            {
                Log.Failure(DiagnosticCategory.Settings, "Recording destination change failed", ex);
                if (admitted()) location.Text = readFolder();
                status.SetResourceReference(TextBlock.ForegroundProperty,"Err");
                status.Text = "Could not verify the recording destination change.";
            }
            finally
            {
                busy = false;
                choose.IsEnabled = true;
                onBusy?.Invoke(false);
            }
        };
        return panel;
    }
}
