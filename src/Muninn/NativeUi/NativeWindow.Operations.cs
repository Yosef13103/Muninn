using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Muninn.Gallery;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private bool libraryReady,libraryMutation,recoveryReady;
    private int modalDepth;
    private string defaultOpenMode="Watch";
    private WebLibraryImport? importer;
    private bool importAdmission, montageAdmission, standaloneOpen;

    private async Task InitializeLibraryAsync()
    {
        if(libraryReady||libraryMutation)return;
        libraryMutation=true;
        try
        {
            recoveryReady=await session.RecoverAsync(lifetime.Token);
            if(!recoveryReady)Notify("Media jobs are active. Recovery can be rechecked from Jobs.");
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){return;}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native recovery incomplete",ex);Notify("Recovery needs attention. Retained files have not been discarded.");}
        finally{libraryMutation=false;}
        if(closed)return;
        libraryReady=true;StartGalleryWatcher();OfferMediaTour();
        int generation=queryGeneration;
        if(IsGallery&&!HasGalleryFilters&&newest&&Muninn.Library.PersonalLibrary.Enabled)
        {
            try
            {
                var cached=await session.ReadStartupGalleryAsync(lifetime.Token);
                if(closed||!IsGallery||generation!=queryGeneration)return;
                if(cached.Items.Length>0&&!HasGalleryFilters&&newest&&CurrentGalleryScope(cached))
                {
                    galleryWindow=cached;clips=cached.Items;total=cached.Total;
                    loading=false;gallerySkeletonVisible=false;
                    BuildHeader();BuildRows(false);
                }
            }
            catch(OperationCanceledException) when(lifetime.IsCancellationRequested){return;}
            catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Gallery cache unavailable",ex);}
        }
        if(!closed&&IsGallery&&generation==queryGeneration)
            await RefreshAsync(true,preserveScroll:true,background:clips.Length>0);
    }

    private static bool CurrentGalleryScope(NativeGalleryWindow window) =>
        window.Snapshot.SourcePolicy==Muninn.Library.GalleryReadScope.PolicyKey(AppSettings.Current);

    private async Task ReturnToLibraryAsync()
    {
        if(!DismissJobsPage())return;
        var launchCard=page is "Player" or "Editor"?galleryLaunchCard:null;
        galleryLaunchCard=null;
        DetachTrashWorkspace();
        LeaveSettingsWorkspace();
        StopDiscoveryView();page="Clips";OtherWorkspace.Content=null;OtherWorkspace.Visibility=Visibility.Collapsed;GalleryHeader.Visibility=Visibility.Visible;
        if(galleryWindow!=null&&!CurrentGalleryScope(galleryWindow))
        {
            galleryWindow=null;clips=[];total=offset=0;selection.Clear();summary=new(0,false);BuildSidebar();
            GalleryList.ItemsSource=null;loading=gallerySkeletonVisible=true;
        }
        GalleryList.Visibility=Visibility.Visible;SetRail(true);ApplyViewport();
        if(launchCard!=null)FocusInWindow(Search);
        var refresh=pendingDiskChanges.Pending&&!libraryMutation&&!session.MutationActive&&diskRefresh is not {IsCompleted:false}
            ?ReloadLibraryAsync(pendingDiskChanges.Drain()):RefreshAsync(true);
        int generation=queryGeneration;
        await refresh;
        if(launchCard!=null&&!closed&&IsGallery&&generation==queryGeneration&&ReferenceEquals(WindowFocus,Search))
        {
            ++galleryAnchorGeneration;
            RestoreGalleryAction(launchCard);
        }
        ScheduleGalleryChanges();
    }

    private async Task OpenFileAsync()
    {
        if(closed||transition||libraryMutation||session.MutationActive||modalDepth>0||!libraryReady)return;
        var extensions=string.Join(";",Muninn.Shell.ShellIntegration.Extensions.Select(e=>"*"+e));
        var picker=new Microsoft.Win32.OpenFileDialog{Title="Open a local media file (no import)",Filter="Media files|"+extensions,
            CheckFileExists=true,CheckPathExists=true,DereferenceLinks=false,Multiselect=false};
        bool accepted;modalDepth++;InvalidateMediaLayout();
        try{accepted=picker.ShowDialog(this)==true;}
        finally{modalDepth--;QueueMediaLayout();}
        if(accepted)await OpenSelectedFileAsync(picker.FileName);
    }
    // The native picker is the only production caller with a path.
    internal async Task OpenSelectedFileAsync(string path)
    {
        if(closed||transition||libraryMutation||session.MutationActive||modalDepth>0||!libraryReady)return;
        if(standaloneOpen)return;
        standaloneOpen=true;
        var originalPage=page;int originalGeneration=queryGeneration;
        var originalClip=activeClip?.Id;
        (ClipDto Clip,NativeLibrarySession.StandaloneMedia? Standalone) selected;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(MediaLoadTimeout);
        mediaRead=deadline;
        try
        {
            var token=deadline.Token;
            selected=await Task.Run(()=>session.OpenSelectedFileAsync(path,token),token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
        }
        catch(OperationCanceledException) when(!closingPending&&!lifetime.IsCancellationRequested)
        {Notify("Opening this file timed out. Check the drive and try again.");return;}
        catch(OperationCanceledException){return;}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Native open rejected",ex);Notify(ex is ExportException?ex.Message:"The selected file could not be verified.");return;}
        finally{standaloneOpen=false;if(ReferenceEquals(mediaRead,deadline))mediaRead=null;}
        if(closed||closingPending||page!=originalPage||queryGeneration!=originalGeneration||activeClip?.Id!=originalClip)return;
        string target=activeClip!=null&&mode!="Watch"?mode:AppSettings.Current.NativeDefaultEditorMode;
        await OpenClipAsync(selected.Clip,target,null,selected.Standalone);
        if(standaloneMedia!=null&&activeClip?.Id==selected.Clip.Id&&edit!=null)
            Notify("Opened without copying. Edits are session-only; Export creates a new file.");
    }
    private Task<string?> SelectImportFileAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed)return Task.FromResult<string?>(null);
        var picker=new Microsoft.Win32.OpenFileDialog
        {
            Title="Import a video copy",Filter="Video files|*.mp4;*.mkv;*.mov;*.webm;*.m4v",
            Multiselect=false,CheckFileExists=true,CheckPathExists=true
        };
        modalDepth++;
        try { return Task.FromResult(picker.ShowDialog(this)==true?picker.FileName:null); }
        finally { modalDepth--; }
    }

    private async Task ImportAsync()
    {
        if(!libraryReady||libraryMutation||transition||!IsGallery||closed||importAdmission)return;
        importAdmission=true;
        try
        {
            importer??=session.CreateImporter(SelectImportFileAsync);
            if(await importer.SubmitAsync(lifetime.Token))Notify("Import queued. Follow progress in Jobs.");
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native import submission rejected",ex);if(!closed)Notify("Import could not be queued. Choose a local video outside the library with a unique filename.");}
        finally{importAdmission=false;if(!closed&&IsGallery)BuildHeader();}
    }

    internal static bool MontageTitleValid(string value)
    {
        var title=value.Trim();return title.Length is >=1 and <=80&&!title.Any(char.IsControl);
    }
    private async Task CombineSelectedAsync()
    {
        if (!IsGallery || !libraryReady || libraryMutation || session.MutationActive || loading || modalDepth>0 || transition || closed) return;
        var ordered = clips.Where(c => selection.Contains(c.Id)).ToList();
        if (ordered.Count != selection.Count || ordered.Count is < 2 or > 16)
        { Notify("Select 2–16 clips on the current page."); return; }
        if(montageAdmission)return;
        montageAdmission=true;
        int generation=queryGeneration;
        try
        {
            string outputTitle="";bool useSoftware=false;
            var accepted=await ShowInWindowOverlayAsync("Create sequential montage",900,overlay=>{
            overlay.AllowOutsideDismiss=()=>true;
            var panel = new Grid();
            panel.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            panel.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
            panel.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});

            var top = new StackPanel{Margin=new Thickness(24,18,24,12)};
            top.Children.Add(T("Sequential montage",20,"Fg1",true));
            var intro=T(InterfaceText.Get("montage.intro"),13,"Fg2");
            intro.TextWrapping=TextWrapping.Wrap;intro.Margin=new Thickness(0,4,0,0);top.Children.Add(intro);
            panel.Children.Add(top);
            var body=new Grid{Margin=new Thickness(24,0,24,12)};
            body.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            body.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
            body.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var titleBlock=new StackPanel{Margin=new Thickness(0,0,0,12)};
            titleBlock.Children.Add(T("Output title",12,"Fg2"));
            var name=new TextBox{Text="Montage",MaxLength=80,Margin=new Thickness(0,5,0,0)};
            Auto(name,"MontageTitle","Montage title");titleBlock.Children.Add(name);body.Children.Add(titleBlock);
            var list=new ListBox{MaxHeight=310,Padding=new Thickness(8),BorderThickness=new Thickness(1),HorizontalContentAlignment=HorizontalAlignment.Stretch,SelectionMode=SelectionMode.Single};
            Res(list,Control.BackgroundProperty,"Sunken");Res(list,Control.BorderBrushProperty,"Line");
            Auto(list,"MontageOrder","Ordered clips");
            Grid.SetRow(list,1);body.Children.Add(list);
            var options=new StackPanel{Margin=new Thickness(0,12,0,0)};
            var software=new CheckBox{Content="Software H.264 encoding",Margin=new Thickness(0,4,0,8)};
            Auto(software,"MontageSoftware","Software H.264 encoding");options.Children.Add(software);
            var outputInfo=T("",12,"Fg2");outputInfo.TextWrapping=TextWrapping.Wrap;options.Children.Add(outputInfo);
            Grid.SetRow(options,2);body.Children.Add(options);Grid.SetRow(body,1);panel.Children.Add(body);
            var footer=new Border{Padding=new Thickness(24,12,24,12),BorderThickness=new Thickness(0,1,0,0)};
            Res(footer,Border.BorderBrushProperty,"Line");
            var footerGrid=new NativeReflowRow{MinLead=180};
            var actions=H();
            var cancel=Btn("Cancel",()=>overlay.RequestDismiss(false));Append(actions,cancel);
            var create=Btn("Create MP4",()=>{if(MontageTitleValid(name.Text)){outputTitle=name.Text;useSoftware=software.IsChecked==true;overlay.Complete();}},"layers","PrimaryButton",32,"MontageCreate");
            Append(actions,create,8);
            var summary=T("",13,"Fg2");summary.TextWrapping=TextWrapping.Wrap;Auto(summary,"MontageSummary","Montage summary");footerGrid.Children.Add(summary);footerGrid.Children.Add(actions);
            footer.Child=footerGrid;Grid.SetRow(footer,2);panel.Children.Add(footer);
            void Move(int from,int to)
            {
                if(from<0||to<0||to>=ordered.Count||from==to)return;
                var clip=ordered[from];ordered.RemoveAt(from);ordered.Insert(to,clip);Rebuild(to);
            }
            void Rebuild(int selected)
            {
                list.Items.Clear();
                bool known=ordered.All(c=>c.DurationSeconds is double v&&double.IsFinite(v)&&v>0);
                double duration=known?ordered.Sum(c=>c.DurationSeconds!.Value):0;
                double elapsed=0;
                for(int i=0;i<ordered.Count;i++)
                {
                    int index=i;var clip=ordered[i];
                    var row=new Grid{MinHeight=58,Margin=new Thickness(2,2,2,2)};
                    foreach(var column in new[]{new GridLength(30),new GridLength(64),new GridLength(2,GridUnitType.Star),new GridLength(1,GridUnitType.Star),GridLength.Auto})
                        row.ColumnDefinitions.Add(new ColumnDefinition{Width=column});
                    row.Children.Add(T((i+1).ToString(),12,"Fg3",true));
                    var image=new System.Windows.Shapes.Rectangle{Width=64,Height=36,RadiusX=5,RadiusY=5};
                    Res(image,System.Windows.Shapes.Shape.FillProperty,"Skel");Grid.SetColumn(image,1);row.Children.Add(image);AttachThumbnail(image,clip,64);
                    var info=new StackPanel{Margin=new Thickness(10,0,10,0),VerticalAlignment=VerticalAlignment.Center};
                    var heading=T(clip.Title,13,"Fg1",true);heading.ToolTip=clip.Title;info.Children.Add(heading);
                    info.Children.Add(T($"{clip.Game} \u00b7 {Time(clip.DurationSeconds)}",12,"Fg2"));
                    Grid.SetColumn(info,2);row.Children.Add(info);
                    var track=new Grid{Height=18,Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center};
                    var trackBg=Surface("Raised2",4);track.Children.Add(trackBg);
                    if(known&&duration>0)
                    {
                        track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(elapsed,GridUnitType.Star)});
                        track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(clip.DurationSeconds!.Value,GridUnitType.Star)});
                        track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(Math.Max(0,duration-elapsed-clip.DurationSeconds.Value),GridUnitType.Star)});
                        Grid.SetColumnSpan(trackBg,3);var segment=Surface("Accent",4);Grid.SetColumn(segment,1);track.Children.Add(segment);
                        elapsed+=clip.DurationSeconds.Value;
                        track.ToolTip=InterfaceText.Get("montage.position");
                    }
                    else track.ToolTip=InterfaceText.Get("montage.length.unknown");
                    Grid.SetColumn(track,3);row.Children.Add(track);
                    var reorder=H();var up=Btn("",()=>Move(index,index-1),"chevu","GhostButton",28,"MontageUp:"+clip.Id);
                    var down=Btn("",()=>Move(index,index+1),"chevd","GhostButton",28,"MontageDown:"+clip.Id);
                    up.Width=down.Width=30;up.IsEnabled=index>0;down.IsEnabled=index<ordered.Count-1;
                    up.ToolTip = "Move " + clip.Title + " up"; down.ToolTip = "Move " + clip.Title + " down";
                    Auto(up,"MontageUp:"+clip.Id,"Move "+clip.Title+" up");Auto(down,"MontageDown:"+clip.Id,"Move "+clip.Title+" down");
                    Append(reorder,up);Append(reorder,down,4);
                    var grip = new NativeLiveReorder.Grip { VerticalAlignment = VerticalAlignment.Center };
                    Auto(grip,"MontageGrip:"+clip.Id,"Drag to reorder "+clip.Title);Append(reorder,grip,4);
                    Grid.SetColumn(reorder,4);row.Children.Add(reorder);
                    var item=new ListBoxItem{Content=row,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(4,0,4,0)};
                    Auto(item,"MontageItem:"+clip.Id,clip.Title);list.Items.Add(item);
                }
                list.SelectedIndex=Math.Clamp(selected,0,ordered.Count-1);
                summary.Text=known?$"{ordered.Count} clips \u00b7 Estimated {Time(duration)}":InterfaceText.Format("montage.summary.unknown",ordered.Count);
                outputInfo.Text=InterfaceText.Get("montage.output");
                create.IsEnabled=MontageTitleValid(name.Text)&&(!known||duration<=3600);
                if(known&&duration>3600)outputInfo.Text=InterfaceText.Get("montage.limit");
            }
            name.TextChanged+=(_,_)=>{create.IsEnabled=MontageTitleValid(name.Text)&&(!ordered.All(c=>c.DurationSeconds is double v&&double.IsFinite(v)&&v>0)||ordered.Sum(c=>c.DurationSeconds??0)<=3600);};
            NativeLiveReorder.KeyboardMove(list, delta => Move(list.SelectedIndex, list.SelectedIndex + delta));
            NativeLiveReorder.Attach(list, () => { }, Move, _ => { }, installTemplate: false);
            Rebuild(0);overlay.InitialFocus=name;return panel;
            });
            if (accepted != true) return;
            var afterExport=AppSettings.Current.NativeAfterExport;
            var copyRequest=afterExport==AppSettings.ExportCopy ? ClipSharing.BeginClipboardCopy() : null;
            var orderedIds=ordered.Select(c=>c.Id).ToArray();
            var token=lifetime.Token;
            var job=await Task.Run(()=>session.Editor.SubmitMontageAsync(orderedIds,outputTitle,useSoftware,token),token);
            if(closed)return;
            if(afterExport!=AppSettings.ExportNothing)_=CompleteExportActionAsync([Guid.ParseExact(job.Id,"N")],afterExport,copyRequest);
            Notify($"Montage queued: {job.Name}. Follow progress in Jobs.");
            if(IsGallery&&generation==queryGeneration)SettleBulkSelection(orderedIds);
        }
        catch (OperationCanceledException) {}
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Native montage submission rejected", ex); if(!closed)Notify("Could not queue montage. Check the selected recordings and destination."); }
        finally { montageAdmission=false; if (!closed&&IsGallery) BuildHeader(); }
    }

    private async Task BulkFavoriteAsync(bool value)
    {
        if(!libraryReady||libraryMutation||transition||!IsGallery||selection.Count==0)return;
        libraryMutation=true;var ids=selection.ToArray();int changed=0,unchanged=0,failed=0;var failedIds=new List<string>();
        try
        {
            foreach(var id in ids)
            {
                lifetime.Token.ThrowIfCancellationRequested();
                try{if(await session.SetFavoriteAsync(id,value,lifetime.Token))changed++;else unchanged++;}
                catch(OperationCanceledException){throw;}
                catch(Exception ex){failed++;failedIds.Add(id);Log.Failure(DiagnosticCategory.Library,"Bulk annotation item rejected",ex);}
            }
            // Applied clips leave the selection; clips that were rejected stay for a retry.
            SettleBulkSelection(ids,failedIds.Count==0?null:failedIds);
            await RefreshAsync(true,preserveScroll:true,background:true);Notify($"{changed} updated, {unchanged} unchanged, {failed} not updated.");
        }
        catch(OperationCanceledException){}
        finally{libraryMutation=false;if(!closed)BuildHeader();}
    }

    private async Task EditAnnotationsAsync(ClipDto clip)
    {
        if(standaloneMedia!=null&&activeClip?.Id==clip.Id){Notify("Library metadata requires an indexed clip.");return;}
        if(!libraryReady||libraryMutation||transition||session.MutationActive||(!IsGallery&&activeClip?.Id!=clip.Id)||closed)return;
        libraryMutation=true;
        try
        {
            var current=await session.Annotations.ReadAsync(clip.Id,lifetime.Token);
            if(closed)return;
            var accepted=await ShowClipDetailsOverlayAsync(current,
                ()=>activeClip?.Id==clip.Id?Math.Clamp(CurrentEditorPosition,0,info?.Duration??double.MaxValue):0,
                async request=>{
                    var saved=await session.SaveAnnotationAsync(clip.Id,request,lifetime.Token);
                    ApplyAnnotation(clip,saved);
                });
            if(accepted==true&&!closed&&IsGallery)await RefreshAsync(true,preserveScroll:true,background:true);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native annotation read failed",ex);Notify("Clip details unavailable.");}
        finally{libraryMutation=false;if(!closed)BuildHeader();}
    }

    private Task QueueReplaceAsync()=>QueueReplaceWithSizeAsync(null);
    private async Task QueueReplaceWithSizeAsync(ExportSizeChoice? sizeChoice)
    {
        if(standaloneMedia!=null){Notify("Standalone files cannot be replaced. Export a new file.");return;}
        if(edit==null||activeClip==null||transition||modalDepth>0)return;
        if(!recoveryReady){Notify("Recheck recovery from Jobs before replacing clips.");return;}
        string detail=edit.Selection.Ranges.Length>1?InterfaceText.Get("replace.combined"):"Replace this clip with the current edit?";
        if(!await ConfirmOperationOverlayAsync("Replace clip",detail+" "+InterfaceText.Get("replace.undo"),"Replace clip",warning:true,confirmId:"ConfirmReplaceClip"))return;
        await SubmitReplacementAsync(sizeChoice);
    }
    private async Task<WebExportJob?> SubmitReplacementAsync(ExportSizeChoice? sizeChoice=null)
    {
        if(standaloneMedia!=null||edit==null||activeClip==null||transition||!recoveryReady)return null;
        transition=true;edit.FlushGesture();edit.IsEnabled=false;
        bool left=false,released=false;
        try
        {
            if(!await SaveDraftAsync())return null;
            var id=activeClip.Id;var value=edit.Selection;
            if(fullscreen!=null)ToggleVideoFullscreen();
            left=true;await DisposeMediaAsync();
            var returning=ReturnToLibraryAsync();
            transition=false;released=true;
            var token=lifetime.Token;
            try
            {
                var job=await Task.Run(()=>session.ReplaceAsync(id,value,token,sizeChoice),token);
                if(!closed)Notify(InterfaceText.Get("replace.queued"));
                return job;
            }
            finally { await returning; }
        }
        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Native replacement submission failed",ex);if(!closed)Notify("Replacement was not queued. Saved draft is retained.");return null;}
        finally
        {
            if(!released)
            {
                try{if(left&&!closed)await ReturnToLibraryAsync();else if(edit!=null)edit.IsEnabled=true;}
                finally{transition=false;}
            }
        }
    }

    private sealed class SemanticStack : StackPanel
    {
        /// <summary>Above zero: rows sit side by side in as many columns of at least this width as fit.</summary>
        internal double ColumnWidth { get; init; }
        private int Columns(double width) => ColumnWidth > 0 && double.IsFinite(width) && InternalChildren.Count > 1
            ? Math.Max(1, (int)(width / ColumnWidth)) : 1;
        protected override Size MeasureOverride(Size available)
        {
            int columns = Columns(available.Width);
            if (columns == 1) return base.MeasureOverride(available);
            double width = available.Width / columns, height = 0, row = 0;
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                InternalChildren[i].Measure(new Size(width - 8, double.PositiveInfinity));
                row = Math.Max(row, InternalChildren[i].DesiredSize.Height);
                if (i % columns == columns - 1 || i == InternalChildren.Count - 1) { height += row; row = 0; }
            }
            return new Size(available.Width, height);
        }
        protected override Size ArrangeOverride(Size size)
        {
            int columns = Columns(size.Width);
            if (columns == 1) return base.ArrangeOverride(size);
            double width = size.Width / columns, y = 0;
            for (int start = 0; start < InternalChildren.Count; start += columns)
            {
                int count = Math.Min(columns, InternalChildren.Count - start);
                double row = 0;
                for (int i = 0; i < count; i++) row = Math.Max(row, InternalChildren[start + i].DesiredSize.Height);
                for (int i = 0; i < count; i++) InternalChildren[start + i].Arrange(new Rect(i * width, y, width - 8, row));
                y += row;
            }
            return size;
        }
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer()=>new SemanticPeer(this);
        private sealed class SemanticPeer(SemanticStack owner):System.Windows.Automation.Peers.FrameworkElementAutomationPeer(owner)
        {
            protected override string GetClassNameCore()=>"WorkspaceGroup";
            protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore()=>System.Windows.Automation.Peers.AutomationControlType.Group;
            protected override bool IsControlElementCore()=>true;
            protected override bool IsContentElementCore()=>true;
        }
    }

    internal static IEnumerable<string> ShortcutKeyParts(string text)
    {
        bool first=true;
        foreach(var alternative in text.Split(" / ",StringSplitOptions.TrimEntries))
        {
            if(!first)yield return "/";
            first=false;
            if(alternative=="+"){yield return alternative;continue;}
            foreach(var part in alternative.Split('+',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))yield return part;
        }
    }

    private FrameworkElement BuildKeysWorkspace(NativeOverlaySession overlay)
    {
        var close=IconBtn("x",()=>overlay.RequestDismiss(false),UiText.Get("settings.shortcuts.close"),32,32);
        Auto(close,"CloseKeys",UiText.Get("settings.shortcuts.close"));
        return BuildShortcutGuide(overlay,close);
    }

    internal static FrameworkElement BuildShortcutGuide(NativeOverlaySession? overlay=null,Button? close=null)
    {
        var root=new DockPanel{LastChildFill=true};
        Auto(root,"KeysWorkspace",UiText.Get("settings.shortcuts.title"));
        var top=new StackPanel{Margin=new Thickness(0,0,0,14)};
        if(close!=null)
        {
            var heading=new DockPanel();
            DockPanel.SetDock(close,Dock.Right);heading.Children.Add(close);
            heading.Children.Add(T(UiText.Get("settings.shortcuts.title"),18,"Fg1",true));top.Children.Add(heading);
        }
        top.Children.Add(T(UiText.Get("settings.shortcuts.hint"),13,"Fg2"));
        var search=new TextBox{MaxWidth=320,MaxLength=128,HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0,12,0,0)};
        search.SetResourceReference(FrameworkElement.StyleProperty,"SearchTextBox");search.Tag=UiText.Get("settings.shortcuts.search");
        Auto(search,"KeysSearch",UiText.Get("settings.shortcuts.accessible"));
        if(overlay!=null){overlay.InitialFocus=search;overlay.AllowOutsideDismiss=()=>true;}
        top.Children.Add(search);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var stack=new SemanticStack();
        var grid=new NativeSettingsColumnsPanel{MinColumnWidth=260,MaxColumns=3,ColumnGap=20,RowGap=16};
        stack.Children.Add(grid);
        // Settings owns the page scroll, while the standalone overlay needs its own viewport.
        root.Children.Add(overlay==null?stack:new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var groups=new[]{("Library",new[]{("Ctrl+K","Focus search"),("Ctrl+O",UiText.Get("settings.shortcuts.open")),("Ctrl+A","Select loaded clips"),("Delete",UiText.Get("settings.shortcuts.trash")),("Ctrl+0",UiText.Get("settings.shortcuts.size")),("F2","Rename selected clip"),("Esc","Clear selection")}),("Watch and editor",new[]{("Space","Play / pause"),("Left / Right","Step one frame"),("Shift + Left / Right","Seek one second"),("Ctrl + Left / Right","Seek five seconds"),("Home / End","Go to start / end"),("I / O","Set in / out of the selected part"),("Shift + I / O","Go to in / out"),("L","Loop the selected part"),("M","Mute preview"),("+ / - / 0","Zoom timeline in / out / fit"),("R","Add a part"),("1 to 9","Select part"),("[ / ]","Previous / next clip"),("E",UiText.Get("settings.shortcuts.editor")),("Shift + C",UiText.Get("settings.shortcuts.fit")),("Ctrl+Z / Ctrl+Y","Undo / redo edit"),("Ctrl+E","Export as new clip"),("Ctrl+S","Replace original (asks first)"),("Ctrl+.","Toggle inspector"),("Ctrl+Tab","Switch Quick edit / Advanced"),("F2","Edit clip details"),("F","Toggle fullscreen"),("Ctrl+0","Reset video viewport"),("F11","Toggle fullscreen"),("Esc","Exit fullscreen / return to library")}),("Timeline",new[]{("Drag","Scrub with live video"),("Drag a range edge","Trim the part"),("Shift + drag","Move the selected part"),("Ctrl + drag / Shift + wheel","Pan the timeline"),("Ctrl + wheel","Zoom around pointer"),("Esc","Cancel the active gesture")})};
        // Keep the fixed set of keycaps for this guide. Remove nonmatches from the
        // automation tree and reinsert them in catalog order when the query widens.
        var columns = groups.Select(group =>
        {
            var column = new StackPanel();
            var label = T(group.Item1, 12, "Fg3", true);
            label.Margin = new Thickness(0, 0, 0, 8);
            column.Children.Add(label);
            var rows = group.Item2.Select(entry =>
                (Keys: entry.Item1, Description: entry.Item2, View: ShortcutRow(entry.Item1, entry.Item2))).ToArray();
            return (Title: group.Item1, View: column, Rows: rows);
        }).ToArray();
        TextBlock? empty = null;
        void Filter()
        {
            string query = search.Text.Trim();
            int count = 0, visibleColumns = 0;
            foreach (var column in columns)
            {
                bool showAll = query.Length == 0 || column.Title.Contains(query, StringComparison.OrdinalIgnoreCase);
                int visibleRows = 0;
                foreach (var row in column.Rows)
                {
                    bool match = showAll || row.Keys.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || row.Description.Contains(query, StringComparison.OrdinalIgnoreCase);
                    Include(column.View, row.View, visibleRows + 1, match);
                    if (match) visibleRows++;
                }
                Include(grid, column.View, visibleColumns, visibleRows > 0);
                if (visibleRows > 0) visibleColumns++;
                count += visibleRows;
            }
            if (count == 0) empty ??= T(UiText.Get("settings.shortcuts.none"), 14, "Fg2");
            if (empty != null) Include(grid, empty, 0, count == 0);
            Auto(stack, "KeysResults", UiText.Plural("settings.shortcuts.matches", count));
        }
        static void Include(Panel panel, FrameworkElement child, int index, bool match)
        {
            if (match == (child.Parent != null)) return;
            if (match) panel.Children.Insert(index, child);
            else panel.Children.Remove(child);
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        return root;
    }

    private static Border ShortcutRow(string shortcut, string description)
    {
        var row = new Grid { MinHeight = 30 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var desc = T(description, 12, "Fg2");
        desc.TextWrapping = TextWrapping.Wrap;
        desc.VerticalAlignment = VerticalAlignment.Center;
        desc.Margin = new Thickness(0, 3, 10, 3);
        row.Children.Add(desc);
        var keys = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 150 };
        foreach (var part in ShortcutKeyParts(shortcut))
        {
            var key = new Border { Margin = new Thickness(2, 2, 0, 2) };
            key.SetResourceReference(StyleProperty, "ShellKeycap");
            var keyText = new TextBlock { Text = part };
            keyText.SetResourceReference(StyleProperty, "ShellKeycapText");
            key.Child = keyText;
            keys.Children.Add(key);
        }
        Grid.SetColumn(keys, 1);
        row.Children.Add(keys);
        var separator = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = row };
        Res(separator, Border.BorderBrushProperty, "Line");
        return separator;
    }

    internal readonly record struct JobRowChrome(
        string Phase, string? Message, string Ink, double? Fraction, bool Working)
    {
        internal string Status => string.IsNullOrWhiteSpace(Message) ? Phase : $"{Phase} · {Message}";
        internal string ProgressText => Fraction is double value ? $"{value:P0}" : "";
    }

    internal static JobRowChrome PresentJobRow(
        MediaJobView? native, string editorState, double? editorProgress, string? editorMessage)
    {
        string state = native?.State.ToString().ToLowerInvariant() ?? editorState;
        string phase = state switch
        {
            "queued" => "Queued",
            "running" => "Processing",
            "retrying" => "Retrying",
            "validating" => "Validating",
            "completed" when !string.IsNullOrWhiteSpace(native?.Message) => "Needs attention",
            "completed" => "Completed",
            "failed" => "Failed",
            "cancelled" => "Cancelled",
            _ => editorState
        };
        bool working = state is "running" or "retrying" or "validating";
        double? progress = native == null ? editorProgress : native.Progress;
        double? fraction = (state is "running" or "retrying") &&
            progress is double value && double.IsFinite(value) && value >= 0 && value <= 1
            ? value : null;
        return new(phase, native?.Message ?? editorMessage,
            phase == "Needs attention" ? "Warn" : state == "failed" ? "Err" : phase == "Completed" ? "Ok" : working ? "AccentFg" : "Fg2",
            fraction, working);
    }

    internal static int JobDisplayPriority(MediaJobView job) => job.State switch
    {
        MediaJobState.Failed => 0,
        MediaJobState.Completed when !string.IsNullOrWhiteSpace(job.Message) => 0,
        MediaJobState.Running or MediaJobState.Retrying or MediaJobState.Validating => 1,
        MediaJobState.Queued => 2,
        _ => 3
    };

    internal static string JobStatus(MediaJobView job,JobRowChrome view)
    {
        string progress=view.Fraction.HasValue?$" · {view.ProgressText}":"";
        string remaining=job.Active && job.Remaining is { TotalSeconds: > 0 } time
            ? $" · {Fmt.CompactDuration(time.TotalSeconds)} remaining":"";
        return $"{job.Kind} · {view.Phase}{progress}{remaining}";
    }

    private static Border JobCard(string ink)
    {
        var card=Surface("Panel",12);
        card.Padding=new Thickness(14);
        card.Margin=new Thickness(0,0,0,8);
        bool attention=ink is "Err" or "Warn";
        card.BorderThickness=attention?new Thickness(3,1,1,1):new Thickness(1);
        Res(card,Border.BorderBrushProperty,attention?ink:"Line");
        return card;
    }

    private static (SemanticStack Row,NativeReflowRow Details) RecoveryRow(StackPanel host,string id,string name,
        string state,long bytes,bool attention)
    {
        var row=new SemanticStack();
        Auto(row,id,$"{name} — {state}");
        var details=new NativeReflowRow{MinLead=220,Gap=12,RowGap=8};
        var copy=new StackPanel();
        var title=T(name,13,"Fg1",true);
        title.TextWrapping=TextWrapping.Wrap;
        var status=T($"{state} · {Bytes(bytes)} retained",12,attention?"Warn":"Fg2");
        status.TextWrapping=TextWrapping.Wrap;
        copy.Children.Add(title);copy.Children.Add(status);
        details.Children.Add(copy);row.Children.Add(details);
        var card=JobCard(attention?"Warn":"Fg2");
        card.Child=row;host.Children.Add(card);
        return (row,details);
    }

    private static string JobFiles(MediaJobView job) => (job.SourceLabel, job.DestinationLabel) switch
    {
        ({ } source, { } destination) => $"{source} → {destination}",
        ({ } source, null) => source,
        (null, { } destination) => destination,
        _ => ""
    };

    internal static void ApplyJobBar(ProgressBar bar, JobRowChrome view)
    {
        bool indeterminate = view.Working && !view.Fraction.HasValue;
        bar.IsIndeterminate = indeterminate;
        bar.Value = view.Fraction.GetValueOrDefault();
        bar.Visibility = indeterminate || view.Fraction.HasValue
            ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static void StyleJobProgress(ProgressBar bar)
    {
        var track=new FrameworkElementFactory(typeof(Grid),"PART_Track");
        track.SetResourceReference(Panel.BackgroundProperty,"Sunken");
        var indicator=new FrameworkElementFactory(typeof(Border),"PART_Indicator");
        indicator.SetResourceReference(Border.BackgroundProperty,"AccentFg");
        indicator.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Left);
        track.AppendChild(indicator);
        var pulse=new FrameworkElementFactory(typeof(ProgressSweep),"UnknownProgress");
        pulse.SetResourceReference(Border.BackgroundProperty,"AccentFg");
        pulse.SetValue(Border.CornerRadiusProperty,new CornerRadius(2));
        pulse.SetValue(VisibilityProperty,Visibility.Collapsed);
        track.AppendChild(pulse);

        var template=new ControlTemplate(typeof(ProgressBar)){VisualTree=track};
        var unknown=new Trigger{Property=ProgressBar.IsIndeterminateProperty,Value=true};
        unknown.Setters.Add(new Setter(VisibilityProperty,Visibility.Collapsed,"PART_Indicator"));
        unknown.Setters.Add(new Setter(VisibilityProperty,Visibility.Visible,"UnknownProgress"));
        template.Triggers.Add(unknown);
        bar.Template=template;
    }

    /// <summary>
    /// Unknown progress: an accent band sweeps continuously across the track and never implies a fraction.
    /// It runs only while shown in a non-minimized window; reduced motion gets a static centred band.
    /// Re-applying the same state on status refreshes never restarts the sweep.
    /// </summary>
    internal sealed class ProgressSweep : Border
    {
        private readonly TranslateTransform shift = new();
        private Window? window;

        public ProgressSweep()
        {
            var band = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 0), RelativeTransform = shift };
            foreach (var (offset, alpha) in new[] { (.3, (byte)0), (.42, (byte)255), (.58, (byte)255), (.7, (byte)0) })
                band.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 0, 0, 0), offset));
            OpacityMask = band;
            IsVisibleChanged += (_, _) => Refresh();
            Loaded += (_, _) => { Watch(Window.GetWindow(this)); Refresh(); };
            Unloaded += (_, _) => { Watch(null); Refresh(); };
        }

        internal AnimationClock? Sweep { get; private set; }

        private void Watch(Window? next)
        {
            if (window != null) window.StateChanged -= StateChanged;
            window = next;
            if (window != null) window.StateChanged += StateChanged;
        }

        private void StateChanged(object? sender, EventArgs e) => Refresh();

        private void Refresh()
        {
            bool run = IsVisible && window?.WindowState != WindowState.Minimized && !LayoutMotion.ReducedMotion;
            if (run == (Sweep != null)) return;
            // A detached Forever clock would keep the render loop ticking; take it out of the timing tree.
            Sweep?.Controller?.Remove();
            Sweep = run ? new DoubleAnimation(-.7, .7, TimeSpan.FromSeconds(1.4)) { RepeatBehavior = RepeatBehavior.Forever }.CreateClock() : null;
            shift.ApplyAnimationClock(TranslateTransform.XProperty, Sweep);
        }
    }

    private static void StyleJobsTabs(TabControl tabs)
    {
        var panel=new FrameworkElementFactory(typeof(DockPanel));
        var headers=new FrameworkElementFactory(typeof(WrapPanel));
        headers.SetValue(Panel.IsItemsHostProperty,true);
        headers.SetValue(DockPanel.DockProperty,Dock.Top);
        headers.SetValue(MarginProperty,new Thickness(0,0,0,12));
        panel.AppendChild(headers);
        var content=new FrameworkElementFactory(typeof(ContentPresenter),"PART_SelectedContentHost");
        content.SetValue(ContentPresenter.ContentSourceProperty,"SelectedContent");
        panel.AppendChild(content);
        tabs.Template=new ControlTemplate(typeof(TabControl)){VisualTree=panel};

        tabs.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "JobsTab");
    }

    // One quiet empty state for both Jobs tabs: an icon and the sentence, centred where the rows would start.
    private static StackPanel JobsEmpty(string icon,TextBlock text)
    {
        var panel=new StackPanel{Margin=new Thickness(16,36,16,16)};
        var tile=Surface("Raised",12);tile.Width=tile.Height=44;tile.HorizontalAlignment=HorizontalAlignment.Center;
        var glyph=Glyph(icon,20,"Fg2");glyph.HorizontalAlignment=HorizontalAlignment.Center;glyph.VerticalAlignment=VerticalAlignment.Center;tile.Child=glyph;
        text.TextWrapping=TextWrapping.Wrap;text.TextAlignment=TextAlignment.Center;text.MaxWidth=420;text.Margin=new Thickness(0,12,0,0);
        panel.Children.Add(tile);panel.Children.Add(text);return panel;
    }

    // pageBack: when the workspace is hosted by the in-window Jobs page, the page owns the heading and its Back button
    // takes the place of the dialog's close button (same dismissal, same focus fallback); the dialog keeps its own header.
    private FrameworkElement BuildJobsWorkspace(NativeOverlaySession overlay,Button? pageBack=null,WrapPanel? pageCommands=null,NativeSideBar? side=null)
    {
        var root=new DockPanel{LastChildFill=true,MinHeight=280};
        Auto(root,"JobsWorkspace","Media jobs and recovery");
        var top=new DockPanel{LastChildFill=true,Margin=new Thickness(0,0,0,6)};DockPanel.SetDock(top,Dock.Top);
        var close=pageBack??IconBtn("x",()=>overlay.RequestDismiss(false),"Close media jobs",32,32);
        if(pageBack==null)
        {
            root.Children.Add(top);Auto(close,"CloseJobs","Close media jobs");DockPanel.SetDock(close,Dock.Right);top.Children.Add(close);
            var heading=new StackPanel();heading.Children.Add(T("Media jobs",18,"Fg1",true));var intro=T("Jobs continue when this panel closes.",13,"Fg2");intro.TextWrapping=TextWrapping.Wrap;heading.Children.Add(intro);top.Children.Add(heading);overlay.InitialFocus=close;
        }
        var feedback=T("",12,"Fg2");Auto(feedback,"JobsStatus","Job operation status");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(feedback,System.Windows.Automation.AutomationLiveSetting.Polite);
        feedback.TextWrapping=TextWrapping.Wrap;
        var feedbackStyle=new Style(typeof(TextBlock));
        var empty=new Trigger{Property=TextBlock.TextProperty,Value=""};
        empty.Setters.Add(new Setter(VisibilityProperty,Visibility.Collapsed));
        feedbackStyle.Triggers.Add(empty);feedback.Style=feedbackStyle;
        feedback.Margin=new Thickness(0,0,0,8);DockPanel.SetDock(feedback,Dock.Top);root.Children.Add(feedback);
        var footer=pageCommands??new WrapPanel{Margin=new Thickness(0,8,0,0),HorizontalAlignment=HorizontalAlignment.Right};
        if(pageCommands==null){DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);}
        var tabs=new TabControl{MinHeight=180,FontSize=13};
        Auto(tabs,"JobsTabs","Job and recovery tabs");root.Children.Add(tabs);
        var jobRows=new SemanticStack{ColumnWidth=side==null?0:620};Auto(jobRows,"JobsList","Media jobs");
        var jobScroll=NativeFocusRing.Scroller(jobRows);
        var jobTab=new TabItem{Header="Jobs",HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
        Auto(jobTab,"JobsActiveTab","Jobs");tabs.Items.Add(jobTab);
        var jobsFilter=JobsFilter.All;
        string? jobsKind=null;
        Action? refreshJobs=null;
        void Filter(JobsFilter choice)
        {
            if (overlay.Busy) return;
            jobTab.IsSelected=true;
            if(jobsFilter==choice)return;
            jobsFilter=choice;
            refreshJobs?.Invoke();
            jobScroll.ScrollToTop();
        }
        void Kind(string? choice)
        {
            if (overlay.Busy) return;
            jobTab.IsSelected=true;
            jobsKind=choice;
            refreshJobs?.Invoke();
            jobScroll.ScrollToTop();
            side?.Close();
        }
        var filters=new JobsNavigation(this,choice=>{Filter(choice);side?.Close();},side==null?null:Kind,side==null?null:OpenActivityHistory);
        StyleJobsTabs(tabs);
        var history=new DockPanel();
        if(side==null)history.Children.Add(filters.Links);
        else
        {
            side.Items.Children.Add(filters.Links);
            history.Children.Add(filters.Metrics);
            tabs.SizeChanged+=(_,_)=>filters.Metrics.Visibility=
                tabs.ActualWidth>=700&&tabs.ActualHeight>=380?Visibility.Visible:Visibility.Collapsed;
        }
        history.Children.Add(jobScroll);
        jobTab.Content=history;
        var retainedRows=new SemanticStack{ColumnWidth=side==null?0:620};Auto(retainedRows,"RetainedList","Retained originals");var retainedTab=new TabItem{Header="Retained originals",HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};Auto(retainedTab,"JobsRetainedTab","Retained originals");tabs.Items.Add(retainedTab);
        var viewLife=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);var viewToken=viewLife.Token;
        bool ended=false,inventoryBusy=false,inventoryDirty=true;
        string? confirming=null;Button? recheck=null,clear=null;
        overlay.AllowOutsideDismiss=()=>confirming==null;
        string? lastJobStates=null;
        JobsFilter? lastFilter=null;
        string? lastKind=null;
        var recoveryButtons=new List<Button>();
        var replacementButtons=new List<Button>();
        EditorReplacement.Retained[] replacementSnapshot=[];
        int replacementPage=0;
        var replacementRows=new SemanticStack{ColumnWidth=side==null?0:620};
        var pager=new WrapPanel{Visibility=Visibility.Collapsed};
        Action<int>? turnReplacementPage=null;
        var previousPage=Btn("Previous",()=>turnReplacementPage?.Invoke(-1),null,"GhostButton",28,"RecoveryPrevious");
        var nextPage=Btn("Next",()=>turnReplacementPage?.Invoke(1),null,"GhostButton",28,"RecoveryNext");
        var pageLabel=T("",12,"Fg2");
        Auto(pageLabel,"ReplacementRecoveryPageStatus","Replacement page");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(pageLabel,System.Windows.Automation.AutomationLiveSetting.Polite);
        Append(pager,previousPage);Append(pager,pageLabel,6);Append(pager,nextPage,6);
        bool canPageBack=false,canPageForward=false;
        var retrying=new HashSet<Guid>();
        var renderedJobs=new Dictionary<Guid,(Border Card,TextBlock Status,ProgressBar? Bar,Button? Retry,string Shape)>();
        var noJobs=T("No media jobs.",13,"Fg2");var emptyJobs=JobsEmpty("export",noJobs);
        var retainedStatus=T("",12,"Fg2");
        retainedStatus.TextWrapping=TextWrapping.Wrap;
        var retainedContent=new StackPanel();
        var recoveryIntro=T("Clearing completed jobs keeps retained files. Restore only verified originals.",13,"Fg2");
        recoveryIntro.TextWrapping=TextWrapping.Wrap;
        recoveryIntro.Margin=new Thickness(0,0,0,10);
        retainedContent.Children.Add(recoveryIntro);
        Auto(retainedStatus,"JobsRecoveryStatus","Recovery availability");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(retainedStatus,System.Windows.Automation.AutomationLiveSetting.Polite);
        retainedContent.Children.Add(retainedStatus);
        retainedContent.Children.Add(pager);
        retainedContent.Children.Add(retainedRows);
        retainedContent.Children.Add(replacementRows);
        var retainedScroll=NativeFocusRing.Scroller(retainedContent);
        retainedTab.Content=retainedScroll;
        bool MutationBlocksActions() => libraryMutation || session.MutationActive;
        bool CanRestore() => !ended&&!inventoryBusy&&!overlay.Busy&&activeClip==null&&!MutationBlocksActions()&&!MediaJobs.Current.Busy;
        void SetBusy(bool busy)
        {
            overlay.Busy=busy;close.IsEnabled=!busy;
            filters.Links.IsEnabled=!busy;
            UpdateRecoveryAvailability();
        }
        void UpdateRecoveryAvailability()
        {
            bool canRestore=CanRestore()&&confirming==null;
            foreach (var button in recoveryButtons.Concat(replacementButtons)) button.IsEnabled=canRestore;
            bool canPage=!ended&&!inventoryBusy&&!overlay.Busy&&confirming==null;
            previousPage.IsEnabled=canPage&&canPageBack;
            nextPage.IsEnabled=canPage&&canPageForward;
            if(recheck!=null)recheck.IsEnabled=canRestore;
            retainedStatus.Text=MutationBlocksActions()?"Recovery is available after the library operation finishes.":
                inventoryBusy?"Checking retained originals…":
                MediaJobs.Current.Busy?"Finish active media jobs before restoring originals.":
                activeClip!=null?InterfaceText.Get("retained.restore.help"):"";
            retainedStatus.Visibility=retainedStatus.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        }
        void UpdateJobs()
        {
            if(ended)return;
            var every=MediaJobs.Current.Snapshot();
            string states=string.Join("|",every.Select(j=>$"{j.Id}:{j.State}:{JobsFilterRules.NeedsAttention(j)}"));
            if(lastJobStates!=states||lastFilter!=jobsFilter||lastKind!=jobsKind)
            {
                if(lastJobStates!=states)inventoryDirty=true;
                lastJobStates=states;lastFilter=jobsFilter;lastKind=jobsKind;
                filters.Update(every,jobsFilter,jobsKind);
            }
            var jobsHeader=$"Jobs  {every.Length}";
            if(!Equals(jobTab.Header,jobsHeader))jobTab.Header=jobsHeader;
            if(clear!=null)clear.IsEnabled=!overlay.Busy&&every.Any(j=>j.State==MediaJobState.Completed&&string.IsNullOrWhiteSpace(j.Message));
            // The filter only chooses which rows are shown; cancel, retry and clear keep acting on the real jobs.
            var jobs=every.Where(j=>(jobsKind==null||j.Kind==jobsKind)&&JobsFilterRules.Matches(jobsFilter,j)).ToArray();
            noJobs.Text=jobsKind==null?JobsFilterRules.Empty(jobsFilter):RecordingText.Get("jobs.kind.empty");
            var ids=jobs.Select(j=>j.Id).ToHashSet();
            foreach(var id in renderedJobs.Keys.Where(id=>!ids.Contains(id)).ToArray()){jobRows.Children.Remove(renderedJobs[id].Card);renderedJobs.Remove(id);}
            if(jobs.Length==0){if(!jobRows.Children.Contains(emptyJobs))jobRows.Children.Add(emptyJobs);}else jobRows.Children.Remove(emptyJobs);
            int index=0;
            foreach(var job in jobs.Reverse().OrderBy(JobDisplayPriority))
            {
                string id=job.Id.ToString("N");
                var view=PresentJobRow(job,"",null,null);
                var shape=$"{job.State}:{job.CanRetry}:{job.CanReveal}:{job.Message}:{job.SourceLabel}:{job.DestinationLabel}";
                var status=JobStatus(job,view);
                if(renderedJobs.TryGetValue(job.Id,out var prior)&&prior.Shape==shape)
                {
                    if(prior.Status.Text!=status)prior.Status.Text=status;
                    if(prior.Bar!=null)ApplyJobBar(prior.Bar,view);
                    if(prior.Retry!=null)prior.Retry.IsEnabled=!overlay.Busy&&!MutationBlocksActions()&&!retrying.Contains(job.Id);
                    int at=jobRows.Children.IndexOf(prior.Card);if(at!=index){jobRows.Children.Remove(prior.Card);jobRows.Children.Insert(index,prior.Card);}index++;continue;
                }
                bool hadFocus=false;
                if(renderedJobs.Remove(job.Id,out var old)){hadFocus=old.Card.IsKeyboardFocusWithin;jobRows.Children.Remove(old.Card);}
                var row=new SemanticStack();Auto(row,"Job"+id,$"{job.Name} · {job.Kind} · {view.Phase}");
                var layout=new DockPanel();
                // Job labels do not grant read access to media. Use the icon fallback even when a path is shown.
                var tile=Surface("Raised2",8);
                tile.Width=104;tile.Height=58;tile.Margin=new Thickness(0,0,12,0);
                tile.VerticalAlignment=VerticalAlignment.Center;
                tile.Child=Glyph(view.Ink switch { "Err" or "Warn" => "warn", "Ok" => "check", _ => job.Kind=="Combine"?"layers":"export" },20,view.Ink);
                layout.Children.Add(tile);
                layout.SizeChanged+=(_,_)=>tile.Width=layout.ActualWidth<600?44:104;
                var line=new NativeReflowRow{MinLead=230,Gap=12,RowGap=8};
                var details=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                line.Children.Add(details);layout.Children.Add(line);row.Children.Add(layout);
                var headline=T(job.Name,13,"Fg1",true);
                headline.TextWrapping=TextWrapping.Wrap;
                details.Children.Add(headline);
                var statusText=T(status,12,view.Ink);
                statusText.TextWrapping=TextWrapping.Wrap;
                details.Children.Add(statusText);
                var files=JobFiles(job);
                if(files.Length>0)
                {
                    var path=T(files,12,"Fg3");path.TextTrimming=TextTrimming.CharacterEllipsis;path.ToolTip=files;
                    path.Margin=new Thickness(0,3,0,0);details.Children.Add(path);
                }
                if(!string.IsNullOrWhiteSpace(view.Message))
                {
                    var error=T(view.Message,12,view.Ink);error.TextWrapping=TextWrapping.Wrap;error.Margin=new Thickness(0,4,0,0);
                    details.Children.Add(error);
                }
                ProgressBar? bar=null;
                if(job.Active)
                {
                    bar=new ProgressBar{Height=4,Maximum=1,Margin=new Thickness(0,8,0,0),Focusable=false};
                    StyleJobProgress(bar);ApplyJobBar(bar,view);Auto(bar,"JobProgress"+id,job.Name);details.Children.Add(bar);
                }
                var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
                Button? retryButton=null;
                if(job.Active)
                    actions.Children.Add(Btn("Cancel",()=>
                    {
                        if(ended||overlay.Busy)return;
                        MediaJobs.Current.Cancel(job.Id);
                        feedback.Text="Cancellation requested.";
                        UpdateJobs();
                    },null,"GhostButton",28,"CancelJob"+id));
                if(job.Share&&job.CanReveal)
                    actions.Children.Add(Btn("Copy share",async()=>
                    {
                        if(ended||overlay.Busy)return;
                        try{await session.Editor.CopyShareAsync(id,viewToken);if(!ended)feedback.Text="Prepared share copied.";}
                        catch(OperationCanceledException)when(viewToken.IsCancellationRequested){}
                        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Native share copy failed",ex);if(!ended)feedback.Text="Share copy unavailable.";}
                    },"copy","GhostButton",28,"CopyShare"+id));
                if(job.Share&&job.CanReveal&&!NativePreviewGate.Protected)
                {
                    var grip=Btn("Drag video",()=>Notify("Drag this button into Explorer or another application."),null,"GhostButton",28,"DragPrepared"+id);
                    grip.ToolTip="Drag the verified playable video into another application (copy only)";
                    AttachPreparedDrag(grip,job.Id,()=>!ended&&!overlay.Busy&&!closed&&!closingPending&&!NativePreviewGate.Protected);
                    actions.Children.Add(grip);
                }
                if(job.CanRetry)
                {
                    retryButton=Btn("Retry",async()=>
                    {
                        if(ended||overlay.Busy||MutationBlocksActions()||retryButton?.IsEnabled!=true||!retrying.Add(job.Id))return;
                        retryButton.IsEnabled=false;
                        try
                        {
                            bool queued=await Task.Run(()=>MediaJobs.Current.Retry(job.Id)!=null,viewToken);
                            if(!ended)feedback.Text=queued?"Retry queued.":"This job can no longer be retried.";
                        }
                        catch(OperationCanceledException)when(viewToken.IsCancellationRequested){}
                        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Native job retry rejected",ex);if(!ended)feedback.Text="Retry unavailable. Check source and destination.";}
                        finally{retrying.Remove(job.Id);if(!ended)UpdateJobs();}
                    },"refresh","StandardButton",32,"RetryJob"+id);
                    retryButton.IsEnabled=!overlay.Busy&&!MutationBlocksActions()&&!retrying.Contains(job.Id);actions.Children.Add(retryButton);
                }
                if(job.CanReveal)
                    actions.Children.Add(Btn(job.Share?"Reveal share":"Reveal",()=>
                    {
                        if(ended||overlay.Busy)return;
                        try
                        {
                            if(!MediaJobs.Current.RevealOutput(job.Id))feedback.Text="The verified job output is no longer available.";
                        }
                        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Native job reveal failed",ex);feedback.Text="Could not reveal the job output.";}
                    },"folder","GhostButton",28,"RevealJob"+id));
                if(!job.Active)
                {
                    var dismiss=IconBtn("x",async ()=>
                    {
                        if(ended||overlay.Busy)return;
                        try
                        {
                            if(await MediaJobs.Current.DismissTerminalAsync(job.Id) && !ended){close.Focus();UpdateJobs();}
                        }
                        catch(Exception ex)
                        {
                            Log.Failure(DiagnosticCategory.Library,"Could not dismiss failed job",ex);
                            if(!ended)feedback.Text=RecordingText.Get("jobs.dismiss.failed");
                        }
                    },"Dismiss from list. Files are kept.",28,28);
                    Auto(dismiss,"DismissJob"+id,$"Dismiss {job.Name} from list");
                    actions.Children.Add(dismiss);
                }
                if(actions.Children.Count>0)
                {
                    actions.VerticalAlignment=VerticalAlignment.Center;
                    foreach (var action in actions.Children.OfType<Button>()) action.Margin=new Thickness(4,0,0,0);
                    line.Children.Add(actions);
                }
                var card=JobCard(view.Ink);
                card.Child=row;jobRows.Children.Insert(index++,card);
                renderedJobs[job.Id]=(card,statusText,bar,retryButton,shape);
                if(hadFocus&&(actions.Children.OfType<Button>().FirstOrDefault(b=>b.IsEnabled)?.Focus()!=true))close.Focus();
            }
            UpdateRecoveryAvailability();
        }
        void TurnReplacementPage(int delta)
        {
            if(ended||inventoryBusy||overlay.Busy||confirming!=null)return;
            bool fromPrevious=previousPage.IsKeyboardFocused,fromNext=nextPage.IsKeyboardFocused;
            replacementPage+=delta;
            RenderReplacementPage();
            retainedScroll.ScrollToTop();
            if(fromPrevious&&!previousPage.IsEnabled)nextPage.Focus();
            else if(fromNext&&!nextPage.IsEnabled)previousPage.Focus();
        }
        void RenderReplacementPage()
        {
            var page=ReplacementRecoveryPage.Slice(replacementSnapshot,replacementPage);
            replacementPage=page.Index;
            canPageBack=page.Index>0;
            canPageForward=page.Index+1<page.Pages;
            bool pagerHadFocus=pager.IsKeyboardFocusWithin;
            pager.Visibility=page.Pages>1?Visibility.Visible:Visibility.Collapsed;
            pageLabel.Text=$"Replacements: page {page.Index+1} of {page.Pages}";
            replacementRows.Children.Clear();replacementButtons.Clear();
            foreach(var item in page.Rows)AddReplacementRow(item);
            UpdateRecoveryAvailability();
            if(pagerHadFocus&&page.Pages==1)close.Focus();
        }
        void AddReplacementRow(EditorReplacement.Retained item)
        {
            var state=item.State switch
            {
                "undoAvailable"=>"Original available",
                "indexPending"=>"Waiting for the library index",
                "restored"=>"Original restored",
                "needsAttention"=>"Needs attention",
                _=>item.State
            };
            var (row,details)=RecoveryRow(replacementRows,"Retained"+item.Id,item.Name,state,item.RetainedBytes,item.State=="needsAttention");
            if(item.CanUndo)AddRecoveryAction(row,details,item.Id,remux:false);
        }
        void AddRecoveryAction(SemanticStack row,NativeReflowRow details,string id,bool remux)
        {
            string command=remux?"RestoreRemux":"UndoReplacement";
            string key=command+id;
            var confirmation=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,8,0,0)};
            var question=T(InterfaceText.Get(remux?"retained.remux.confirm":"retained.restore.confirm"),13,"Fg1");
            question.TextWrapping=TextWrapping.Wrap;
            confirmation.Children.Add(question);
            var actions=new WrapPanel{Margin=new Thickness(0,6,0,0)};
            confirmation.Children.Add(actions);
            Button? undo=null;
            void CancelConfirmation()
            {
                confirming=null;
                confirmation.Visibility=Visibility.Collapsed;
                UpdateRecoveryAvailability();
                if(undo?.Focus()!=true)close.Focus();
            }
            var cancel=Btn("Cancel",CancelConfirmation,null,"GhostButton",32,"Cancel"+key);
            actions.Children.Add(cancel);
            var accept=Btn(remux?"Restore MKV":"Restore original",async()=>
            {
                if(confirming!=key||!CanRestore()){feedback.Text="Wait for active media jobs.";return;}
                SetBusy(true);confirmation.IsEnabled=false;
                try
                {
                    if(remux)
                    {
                        bool restored=await session.RestoreRemuxAsync(Guid.ParseExact(id,"N"),viewToken);
                        feedback.Text=restored?"Original MKV restored. MP4 retained.":"Restore unavailable.";
                    }
                    else
                    {
                        await session.UndoReplacementAsync(id,viewToken);
                        feedback.Text="Undo queued.";UpdateJobs();
                    }
                }
                catch(OperationCanceledException){}
                catch(Exception ex)
                {
                    Log.Failure(remux?DiagnosticCategory.Library:DiagnosticCategory.Editor,
                        remux?"Native remux restore rejected":"Native Undo submission rejected",ex);
                    feedback.Text=remux?"Restore unavailable; no unverified file will be moved.":"Undo unavailable; no unverified file will be moved.";
                }
                finally
                {
                    SetBusy(false);confirmation.IsEnabled=true;CancelConfirmation();
                    await UpdateInventoryAsync();
                }
            },null,"PrimaryButton",32,"Confirm"+key);
            Append(actions,accept,6);
            undo=Btn(remux?"Restore original MKV":"Undo replacement",()=>
            {
                if(confirming!=null||!CanRestore()){feedback.Text="Close the active clip and finish jobs before restoring.";return;}
                confirming=key;
                confirmation.Visibility=Visibility.Visible;
                cancel.Focus();UpdateRecoveryAvailability();
            },"undo","StandardButton",32,key);
            (remux?recoveryButtons:replacementButtons).Add(undo);
            System.Windows.Automation.AutomationProperties.SetHelpText(undo,InterfaceText.Get("retained.restore.help"));
            details.Children.Add(undo);row.Children.Add(confirmation);
        }
        async Task UpdateInventoryAsync(bool recover=false)
        {
            if(ended||inventoryBusy||confirming!=null||overlay.Busy||MutationBlocksActions()||MediaJobs.Current.Busy)return;
            if(recover&&!CanRestore())return;
            inventoryDirty=false;
            inventoryBusy=true;UpdateRecoveryAvailability();
            try
            {
                if(recover)
                {
                    SetBusy(true);
                    recoveryReady=await session.RecoverAsync(viewToken);
                    feedback.Text=recoveryReady?InterfaceText.Get("retained.rechecked"):"Recovery deferred: media jobs are active.";
                }
                var items=await session.RetainedAsync(viewToken);
                var remuxItems=Muninn.Library.PersonalLibrary.Enabled?await session.RemuxInventoryAsync(viewToken):[];
                if(ended)return;
                if(MutationBlocksActions()||MediaJobs.Current.Busy){inventoryDirty=true;return;}
                bool hadRowFocus=retainedRows.IsKeyboardFocusWithin||replacementRows.IsKeyboardFocusWithin;
                retainedRows.Children.Clear();
                recoveryButtons.Clear();
                retainedTab.Header=$"Retained originals  {items.Length+remuxItems.Length}";
                if(items.Length==0&&remuxItems.Length==0)retainedRows.Children.Add(JobsEmpty("undo",T(InterfaceText.Get("retained.empty"),13,"Fg2")));
                foreach(var item in remuxItems)
                {
                    var (row,details)=RecoveryRow(retainedRows,"RemuxRetained"+item.Id,item.Name,item.State,item.RetainedBytes,
                        item.State.StartsWith("Needs attention",StringComparison.Ordinal));
                    if(item.CanUndo)AddRecoveryAction(row,details,item.Id,remux:true);
                }
                replacementSnapshot=items;
                RenderReplacementPage();
                if(hadRowFocus)close.Focus();
            }
            catch(OperationCanceledException){}
            catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Native recovery inventory unavailable",ex);feedback.Text="Recovery inventory unavailable; files retained.";}
            finally{inventoryBusy=false;if(recover)SetBusy(false);UpdateRecoveryAvailability();}
        }
        turnReplacementPage=TurnReplacementPage;refreshJobs=UpdateJobs;
        clear=Btn("Clear completed",()=>
        {
            if(ended||overlay.Busy)return;
            int cleared=MediaJobs.Current.ClearCompleted();
            feedback.Text=cleared==0?"No completed jobs to clear.":$"Cleared {cleared} completed jobs.";
            UpdateJobs();
        },null,"GhostButton",30,"ClearCompletedJobs");
        clear.ToolTip="Clear completed entries from the list. Files are kept.";
        footer.Children.Add(clear);
        recheck=Btn("Recheck recovery",async()=>await UpdateInventoryAsync(true),"refresh","GhostButton",30,"RecheckRecovery");recheck.Margin=new Thickness(8,0,0,0);footer.Children.Add(recheck);UpdateRecoveryAvailability();
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
        timer.Tick+=async(_,_)=>{if(ended)return;UpdateJobs();if(inventoryDirty)await UpdateInventoryAsync();};
        var requestedJob=bannerJobToOpen;bannerJobToOpen=null;
        root.Loaded+=async(_,_)=>{
            if(ended)return;UpdateJobs();
            if(requestedJob is Guid id&&renderedJobs.TryGetValue(id,out var selected))
                selected.Card.BringIntoView();
            else if(requestedJob.HasValue)feedback.Text="This job is no longer in the list.";
            timer.Start();await UpdateInventoryAsync();
        };
        root.Unloaded+=(_,_)=>{if(ended)return;ended=true;timer.Stop();viewLife.Cancel();viewLife.Dispose();};
        return root;
    }
}
