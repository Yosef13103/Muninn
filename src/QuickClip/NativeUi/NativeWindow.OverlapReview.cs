using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    // Set by a contextual notice so its group opens selected; consumed by the next search.
    private string? preferredOverlapKey;
    private bool overlapReviewActive,overlapContextDeferred;

    private async Task FindOverlapsAsync(string[]? ids)
    {
        var preferred=preferredOverlapKey;preferredOverlapKey=null;
        if(!RecoveryAvailable)return;
        overlapReviewActive=true;overlapContextDeferred=true;
        try{await RunGalleryRecoveryAsync("Verifying replay overlap",async ct=>{
            var review=await session.ReviewOverlapsAsync(ids,ct);
            if(review.Groups.Length==0){Notify("No verified overlapping replay footage found. Sequential montage is a separate action.");return false;}
            OverlapReviewDialog? dialog=null;bool? accepted;
            // Thumbnails are presentation reads. They end with the dialog so the
            // exclusive combine never waits for artwork.
            using var artwork=CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                accepted=await ShowInWindowOverlayAsync("Combine overlapping clips",review.Groups.Length>1?1120:900,overlay=>{
                    dialog=new OverlapReviewDialog(this,overlay,review,preferred,artwork.Token);
                    return dialog.Root;
                },contentOwnsScroll:true);
            }
            finally{dialog?.Dispose();artwork.Cancel();}
            if(accepted!=true||dialog?.Selected is not {} selected)return false;
            if(Recorder.Instance.IsRecordingSession(selected.Clips[0].Manifest.Session))
            {
                Notify("This session is still recording. Review these clips after it ends.");
                return false;
            }
            int limit=dialog.Limit;
            SetRecoveryBusy(true);Notify("Combining verified replay. Follow the job in Jobs.");
            var (job, result)=await session.CombineOverlapAsync(selected,limit,ct);
            if(job.State==MediaJobState.Completed&&result is Guid id)
            {
                selection.Clear();
                NoteCombined(id,NativeOverlapModel.Key(selected));
                // Commit the preference only after a successful publication, as in the legacy flow.
                var settings=AppSettings.Current;
                string warning="";
                if(settings.ReplayCombinationLimitSeconds!=limit)
                {
                    int previous=settings.ReplayCombinationLimitSeconds;
                    settings.ReplayCombinationLimitSeconds=limit;
                    if(!settings.TrySave())
                    {
                        settings.ReplayCombinationLimitSeconds=previous;
                        warning=" The duration preference could not be saved.";
                    }
                }
                Notify((job.Message??$"Packet check passed. Combined {selected.Clips.Length} clips into {NativeOverlapModel.Clock(selected.LastUs-selected.FirstUs)}; originals are kept and Undo is available.")+warning);
                return true;
            }
            Notify(job.State==MediaJobState.Cancelled?"Combination cancelled.":job.Message??"Combination could not be completed.");
            return false;
        });}
        finally
        {
            overlapReviewActive=false;
            if(overlapContextDeferred){overlapContextDeferred=false;QueueOverlapContext();}
        }
    }

    private Brush ThemeColor(string key,byte alpha)
    {
        var color=TryFindResource(key) is SolidColorBrush brush?brush.Color:Colors.Gray;
        var result=new SolidColorBrush(Color.FromArgb(alpha,color.R,color.G,color.B));result.Freeze();return result;
    }
    /// <summary>Canonical lane fills: diagonal amber hatch for a shared range, vertical bars for
    /// a clip that is never combined.</summary>
    private Brush OverlapHatch(bool diagonal)
    {
        var ink=diagonal?ThemeColor("Warn",0x66):ThemeColor("Fg3",0x66);
        var geometry=Geometry.Parse(diagonal?"M0,8 L8,0 M-2,2 L2,-2 M6,10 L10,6":"M1.5,0 L1.5,6");
        var brush=new DrawingBrush(new GeometryDrawing(null,new Pen(ink,diagonal?2.6:3),geometry))
        {
            TileMode=TileMode.Tile,Viewport=new Rect(0,0,diagonal?8:6,diagonal?8:6),ViewportUnits=BrushMappingMode.Absolute,
            Viewbox=new Rect(0,0,diagonal?8:6,diagonal?8:6),ViewboxUnits=BrushMappingMode.Absolute
        };
        brush.Freeze();return brush;
    }

    private enum OverlapFill{Unique,Shared,Different,Result,Excluded}
    private Border OverlapSwatch(OverlapFill fill)
    {
        var bar=new Border{CornerRadius=new CornerRadius(4),SnapsToDevicePixels=true};
        switch(fill)
        {
            case OverlapFill.Unique:Res(bar,Border.BackgroundProperty,"AccentTint");Res(bar,Border.BorderBrushProperty,"AccentLine");bar.BorderThickness=new Thickness(1);break;
            case OverlapFill.Shared:bar.Background=OverlapHatch(true);Res(bar,Border.BorderBrushProperty,"Warn");bar.BorderThickness=new Thickness(1);break;
            case OverlapFill.Different:bar.Background=OverlapHatch(false);break;
            case OverlapFill.Result:Res(bar,Border.BackgroundProperty,"Accent");bar.Opacity=.85;break;
            default:Res(bar,Border.BorderBrushProperty,"Line2");bar.BorderThickness=new Thickness(1);break;
        }
        bar.Tag=fill.ToString();return bar;
    }
    // Star columns keep every segment on the same axis at any width, without measuring.
    private void FillOverlapTrack(Grid track,IEnumerable<(NativeOverlapModel.Segment Segment,OverlapFill Fill)> segments)
    {
        var next=segments.ToArray();
        if(track.Tag is (NativeOverlapModel.Segment,OverlapFill)[] previous&&previous.SequenceEqual(next))return;
        track.Tag=next;
        track.Children.Clear();
        var back=Surface("Panel",6);track.Children.Add(back);
        foreach(var (segment,fill) in next)
        {
            double left=Math.Clamp(segment.Left,0,1),span=Math.Clamp(segment.Width,0,1-left);
            var line=new Grid{Margin=new Thickness(0,3,0,3),IsHitTestVisible=false};
            foreach(var share in new[]{left,span,Math.Max(0,1-left-span)})
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(share,GridUnitType.Star)});
            var bar=OverlapSwatch(fill);bar.MinWidth=span>0?2:0;Grid.SetColumn(bar,1);line.Children.Add(bar);track.Children.Add(line);
        }
    }

    private Border OverlapThumbnail(ClipDto? card,CancellationToken token,double width=64,double height=36)
    {
        var host=Surface("Skel",6);host.Width=width;host.Height=height;host.VerticalAlignment=VerticalAlignment.Center;
        if(card==null)return host;
        async void Load()
        {
            try
            {
                var bitmap=await session.ThumbnailAsync(card.Id,160,token);
                if(bitmap!=null&&!token.IsCancellationRequested&&!closed)
                    host.Background=new ImageBrush(bitmap){Stretch=Stretch.UniformToFill};
            }
            catch(OperationCanceledException){}
            catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Overlap thumbnail unavailable",ex);}
        }
        Load();return host;
    }

    private static void SetButtonText(Button button,string text)
    {
        if(button.Content is Panel panel&&panel.Children.OfType<TextBlock>().LastOrDefault() is {} label)label.Text=text;
        AutomationProperties.SetName(button,text);
    }

    /// <summary>The canonical centered review: group list, one shared time axis, selectable rows,
    /// the resulting clip and the single supported retention outcome.</summary>
    private sealed class OverlapReviewDialog:IDisposable
    {
        // Stable viewport: group-specific content scrolls without moving the modal
        // or its group targets beneath the pointer.
        private sealed class ReviewViewport:Grid
        {
            protected override Size MeasureOverride(Size available)
            {
                double height=double.IsPositiveInfinity(available.Height)?520:Math.Min(520,available.Height);
                var measured=base.MeasureOverride(new Size(available.Width,height));
                return new Size(measured.Width,height);
            }
        }
        private sealed record LaneView(ReplayOverlap.Candidate Clip,Grid Row,CheckBox Include,TextBlock Sub,TextBlock Note,Grid Track);
        private sealed record GroupVisual(LaneView[] Lanes,(Grid Row,TextBlock Note)[] Rows,
            UIElement[] Children,OverlapReviewArtwork.Target[] Artwork);
        private sealed class GroupView
        {
            internal string? CustomName { get; set; }
            internal GroupVisual? Visual{get;set;}
            internal required ReplayOverlap.Group Group{get;init;}
            internal required HashSet<ReplayOverlap.Candidate> Included{get;init;}
        }

        private readonly NativeWindow window;
        private readonly NativeOverlaySession overlay;
        private readonly NativeReplayOverlapWorkflow.Review review;
        private readonly OverlapReviewArtwork artwork;
        private readonly List<OverlapReviewArtwork.Target> groupArtwork=[];
        private readonly List<OverlapReviewArtwork.Target> laneArtwork=[];
        private readonly GroupView[] groups;
        private readonly List<LaneView> lanes=[];
        private readonly List<(Grid Row,TextBlock Note)> rows=[];
        private readonly ListBox list=new();
        private readonly Grid body=new ReviewViewport();
        private readonly Border sideHost=new();
        private readonly StackPanel main=new();
        private readonly ScrollViewer mainScroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};
        private readonly StackPanel laneRows=new();
        private readonly Grid axis=new();
        private readonly Grid resultTrack=new(){Height=22};
        private readonly TextBlock resultSub=T("",12,"Fg3");
        private readonly TextBlock resultNote=T("",12,"Fg1");
        private readonly TextBlock summary=T("",12,"Fg3");
        private readonly TextBlock proof=T("",12,"Fg3");
        private readonly TextBox outputName = new() { MaxLength = 200 };
        private bool fillingName;
        private readonly TextBox cap=new(){MaxLength=12,Width=90};
        private readonly ComboBox units=NativeReplayDuration.Units("OverlapDurationUnit");
        private readonly TextBlock range=T("",11,"Fg3");
        private readonly Button apply;
        private GroupView current=null!;
        private GroupView? cachedPrevious;
        private bool minutes,changingUnit,narrowLanes;
        public void Dispose()=>artwork.Dispose();

        internal FrameworkElement Root=>body;
        internal ReplayOverlap.Group? Selected{get;private set;}
        internal int Limit{get;private set;}

        internal OverlapReviewDialog(NativeWindow window,NativeOverlaySession overlay,NativeReplayOverlapWorkflow.Review review,
            string? preferred,CancellationToken artwork)
        {
            this.window=window;this.overlay=overlay;this.review=review;
            this.artwork=new OverlapReviewArtwork(artwork,
                async (id,token)=>await window.session.ThumbnailAsync(id,160,token).ConfigureAwait(false),
                ()=>window.closed||overlay.Completion.IsCompleted);
            overlay.AllowOutsideDismiss=()=>true;
            groups=review.Groups.Select(g=>new GroupView{Group=g,Included=new(
                g.Clips.Length<=ReplayOverlap.MaxClips?g.Clips:[],ReferenceEqualityComparer.Instance)}).ToArray();

            // dlg-h
            var header=new DockPanel{Margin=new Thickness(0,0,0,12)};
            var close=window.IconBtn("x",()=>overlay.RequestDismiss(false),"Close",30,30);
            Auto(close,"CloseOverlap","Close");close.VerticalAlignment=VerticalAlignment.Top;
            DockPanel.SetDock(close,Dock.Right);header.Children.Add(close);
            var titles=new StackPanel();header.Children.Add(titles);
            titles.Children.Add(T("Combine overlapping clips",18,"Fg1",true));
            var help=Wrapped("These saves came from the same recording buffer. Their recorded packet proofs place them on one capture clock. Combining checks every shared packet byte for byte first; if any differ, nothing changes.",13,"Fg2");
            help.Margin=new Thickness(0,4,12,0);Auto(help,"OverlapExplanation",help.Text);titles.Children.Add(help);
            overlay.FixedHeader=header;

            // Side group list
            Auto(list,"OverlapGroups","Overlap groups");
            list.Background=Brushes.Transparent;list.BorderThickness=new Thickness(0);list.Padding=new Thickness(0);
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            list.VerticalAlignment=VerticalAlignment.Top;list.VerticalContentAlignment=VerticalAlignment.Top;sideHost.VerticalAlignment=VerticalAlignment.Top;
            list.ItemContainerStyle=GroupItemStyle();
            foreach(var view in groups)list.Items.Add(GroupItem(view.Group));
            var side=new DockPanel();
            var sideTitle=T($"{groups.Length} groups found",12,"Fg3",true);sideTitle.Margin=new Thickness(2,0,0,6);
            DockPanel.SetDock(sideTitle,Dock.Top);side.Children.Add(sideTitle);side.Children.Add(list);
            sideHost.Child=side;sideHost.Visibility=groups.Length>1?Visibility.Visible:Visibility.Collapsed;
            Auto(sideHost,"OverlapSide","Overlap group list");

            // Lanes
            var lanePanel=Surface("Sunken",12);lanePanel.Padding=new Thickness(12,10,12,12);
            var laneStack=new StackPanel();lanePanel.Child=laneStack;
            Auto(axis,"OverlapAxis","Shared time axis");laneStack.Children.Add(axis);
            Auto(laneRows,"OverlapClips","Clips on the shared time axis");laneStack.Children.Add(laneRows);
            var dash=new Line{X1=0,X2=1,Stretch=Stretch.Fill,StrokeThickness=1,StrokeDashArray=[4,3],Margin=new Thickness(0,6,0,0)};
            Res(dash,Shape.StrokeProperty,"Line2");laneStack.Children.Add(dash);
            var resultRow=LaneGrid();Auto(resultRow,"OverlapResult","Combined result");
            var layers=Glyph("layers",16,"AccentFg");layers.HorizontalAlignment=HorizontalAlignment.Center;resultRow.Children.Add(layers);
            var resultName=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
            resultName.Children.Add(T("Combined result",12,"Fg1",true));
            Auto(resultSub,"OverlapResultDuration","Combined result");resultName.Children.Add(resultSub);
            Grid.SetColumn(resultName,1);resultRow.Children.Add(resultName);
            Grid.SetColumn(resultTrack,2);resultTrack.Margin=new Thickness(10,0,0,0);resultTrack.VerticalAlignment=VerticalAlignment.Center;resultRow.Children.Add(resultTrack);
            resultNote.TextWrapping=TextWrapping.Wrap;resultNote.Margin=new Thickness(10,0,0,0);Auto(resultNote,"OverlapEstimate","Combined size");
            Grid.SetColumn(resultNote,3);resultRow.Children.Add(resultNote);
            rows.Add((resultRow,resultNote));laneStack.Children.Add(resultRow);
            main.Children.Add(lanePanel);

            var legend=new WrapPanel{Margin=new Thickness(0,10,0,14)};Auto(legend,"OverlapLegend","Timeline legend");
            void Legend(OverlapFill fill,string text)
            {
                var item=H();item.Margin=new Thickness(0,0,14,4);
                var swatch=window.OverlapSwatch(fill);swatch.Width=14;swatch.Height=10;swatch.CornerRadius=new CornerRadius(3);item.Children.Add(swatch);
                Append(item,T(text,11,"Fg3"),6);legend.Children.Add(item);
            }
            Legend(OverlapFill.Unique,"Unique footage");
            Legend(OverlapFill.Shared,"Shared capture range (kept once)");
            Legend(OverlapFill.Different,"Same time, separate recording — not combined");
            main.Children.Add(legend);

            main.Children.Add(Retention());

            var callout=Surface("Raised",10);callout.Padding=new Thickness(12,9,12,9);callout.Margin=new Thickness(0,12,0,0);
            var calloutRow=new DockPanel();var info=Glyph("info",16,"AccentFg");info.VerticalAlignment=VerticalAlignment.Top;
            DockPanel.SetDock(info,Dock.Left);calloutRow.Children.Add(info);
            var carried=Wrapped("Favorites, tags and bookmarks carry over, and the new clip is titled after the earliest one. Saved edits stay with their originals, which are never altered.",12,"Fg2");
            carried.Margin=new Thickness(8,0,0,0);calloutRow.Children.Add(carried);callout.Child=calloutRow;main.Children.Add(callout);

            var limitRow=new WrapPanel{Margin=new Thickness(0,12,0,0)};
            var limitLabel=T("Maximum combined duration",12,"Fg2");limitLabel.VerticalAlignment=VerticalAlignment.Center;limitRow.Children.Add(limitLabel);
            cap.Text=OverlapDuration.Format(Math.Clamp(AppSettings.Current.ReplayCombinationLimitSeconds,30,3600),false);
            cap.Margin=new Thickness(8,0,0,0);
            Auto(cap,"OverlapDurationCap","Maximum combined duration");limitRow.Children.Add(cap);
            units.Margin=new Thickness(6,0,0,0);Auto(units,"OverlapDurationUnit","Maximum combined duration unit");limitRow.Children.Add(units);
            range.Text=OverlapDuration.Range(false);range.Margin=new Thickness(8,0,0,0);range.VerticalAlignment=VerticalAlignment.Center;
            limitRow.Children.Add(range);main.Children.Add(limitRow);
            var naming = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var label = T("Clip name", 13, "Fg1");
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, 12, 0);
            naming.Children.Add(label);
            Auto(outputName, "OverlapOutputName", "Combined clip name");
            outputName.ToolTip = "Uses the latest selected save. Type a custom name without the file extension, or clear to reset.";
            outputName.TextChanged += (_, _) =>
            {
                if (fillingName || current == null) return;
                current.CustomName = outputName.Text;
                Validate();
            };
            outputName.LostKeyboardFocus += (_, _) =>
            {
                if (current != null && string.IsNullOrWhiteSpace(current.CustomName)) { current.CustomName = null; Validate(); }
            };
            naming.Children.Add(outputName);
            main.Children.Add(naming);
            summary.TextWrapping=TextWrapping.Wrap;summary.Margin=new Thickness(0,8,0,0);Auto(summary,"OverlapSummary","Selection details");main.Children.Add(summary);

            body.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
            body.RowDefinitions.Add(new RowDefinition{Height=new GridLength(0)});
            body.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            mainScroll.Content=main;
            body.Children.Add(sideHost);body.Children.Add(mainScroll);
            Auto(body,"OverlapReview","Overlap review");

            // dlg-f
            var footer=new Border{BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(0,12,0,0),Margin=new Thickness(0,12,0,0)};
            Res(footer,Border.BorderBrushProperty,"Line");Auto(footer,"OverlapFooter","Dialog actions");
            var dock=new DockPanel();footer.Child=dock;
            var actions=H();DockPanel.SetDock(actions,Dock.Right);dock.Children.Add(actions);
            var cancel=window.Btn("Cancel",()=>overlay.RequestDismiss(false),null,"StandardButton",32,"CancelOverlap");actions.Children.Add(cancel);
            apply=window.Btn("Choose 2 clips",()=>{Validate();if(Selected!=null)overlay.Complete();},"layers","PrimaryButton",32,"ConfirmOverlap");
            Append(actions,apply,8);
            proof.TextWrapping=TextWrapping.Wrap;proof.Height=44;proof.Margin=new Thickness(0,0,12,0);Auto(proof,"OverlapProof","Verification status");
            proof.TextTrimming=TextTrimming.CharacterEllipsis;
            AutomationProperties.SetLiveSetting(proof,AutomationLiveSetting.Polite);dock.Children.Add(proof);
            overlay.FixedActions=footer;

            cap.TextChanged+=(_,_)=>{if(!changingUnit)Validate();};
            units.SelectionChanged+=(_,_)=>ChangeUnit();
            list.SelectionChanged+=(_,e)=>{
                if(ReferenceEquals(e.Source,list)&&list.SelectedItem is ListBoxItem{Tag:ReplayOverlap.Group group})
                    Show(groups.First(g=>ReferenceEquals(g.Group,group)));
            };
            body.SizeChanged+=(_,e)=>{if(e.WidthChanged)Reflow(e.NewSize.Width);};
            int initial=Math.Max(0,Array.FindIndex(groups,g=>NativeOverlapModel.Key(g.Group)==preferred));
            Reflow(900);list.SelectedIndex=initial;
            overlay.InitialFocus=groups.Length>1?list:cancel;
        }

        private static TextBlock Wrapped(string text,double size,string ink)
        {var block=T(text,size,ink);block.TextWrapping=TextWrapping.Wrap;block.TextTrimming=TextTrimming.None;return block;}

        private static Style GroupItemStyle()
        {
            var border=new FrameworkElementFactory(typeof(Border),"Bd");
            border.SetValue(Border.CornerRadiusProperty,new CornerRadius(10));
            border.SetValue(Border.PaddingProperty,new Thickness(8));
            border.SetValue(Border.BorderThicknessProperty,new Thickness(1.5));
            border.SetValue(Border.BorderBrushProperty,Brushes.Transparent);
            border.SetValue(Border.BackgroundProperty,Brushes.Transparent);
            border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            var template=new ControlTemplate(typeof(ListBoxItem)){VisualTree=border};
            var hover=new Trigger{Property=IsMouseOverProperty,Value=true};
            hover.Setters.Add(new Setter(Border.BackgroundProperty,new DynamicResourceExtension("Raised"),"Bd"));template.Triggers.Add(hover);
            var chosen=new Trigger{Property=ListBoxItem.IsSelectedProperty,Value=true};
            chosen.Setters.Add(new Setter(Border.BackgroundProperty,new DynamicResourceExtension("AccentTint"),"Bd"));
            chosen.Setters.Add(new Setter(Border.BorderBrushProperty,new DynamicResourceExtension("AccentFg"),"Bd"));template.Triggers.Add(chosen);
            var focus=new Trigger{Property=IsKeyboardFocusedProperty,Value=true};
            focus.Setters.Add(new Setter(Border.BorderBrushProperty,new DynamicResourceExtension("Fg1"),"Bd"));template.Triggers.Add(focus);
            var style=new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(TemplateProperty,template));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(0,0,0,4)));
            style.Setters.Add(new Setter(HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
            return style;
        }

        private ClipDto? Card(ReplayOverlap.Candidate clip)=>review.Cards.GetValueOrDefault(clip.Media.Path);

        private static string When(ReplayOverlap.Candidate clip,string format)=>
            clip.Row.Details.CapturedAt==default?"time unknown":clip.Row.Details.CapturedAt.ToLocalTime().ToString(format);

        private ListBoxItem GroupItem(ReplayOverlap.Group group)
        {
            var first=group.Clips[0];long shared=NativeOverlapModel.RepeatedUs(group.Clips);
            var line=new DockPanel();
            var art=Thumbnail(Card(first),groupArtwork,56,32);DockPanel.SetDock(art,Dock.Left);line.Children.Add(art);
            var text=new StackPanel{Margin=new Thickness(8,0,0,0)};line.Children.Add(text);
            text.Children.Add(T(first.Row.Details.Game,12,"Fg1",true));
            string facts=$"{group.Clips.Length} clips · {NativeOverlapModel.Clock(group.LastUs-group.FirstUs)} · "+
                (shared>0?NativeOverlapModel.Seconds(shared)+" repeated":"continuous");
            string when=$"{When(first,"d MMM")}, {When(first,"t")}";
            text.Children.Add(T(facts,11,"Fg2"));text.Children.Add(T(when,11,"Fg3"));
            var item=new ListBoxItem{Content=line,Tag=group};
            Auto(item,"OverlapGroup",$"{first.Row.Details.Game}, {facts}, {when}");
            return item;
        }

        private Border Retention()
        {
            // Retention is not a choice: keeping the originals is the only outcome the
            // library supports for a combined clip, so no selectable alternative is shown.
            var card=Surface("AccentTint",10);card.BorderThickness=new Thickness(1.5);card.Padding=new Thickness(11,9,11,9);
            Res(card,Border.BorderBrushProperty,"AccentFg");
            var stack=new StackPanel();card.Child=stack;
            stack.Children.Add(T("Originals are kept for Undo",13,"Fg1",true));
            var detail=Wrapped("They stay on disk, hidden behind the combined clip, so combining frees no space. Undo brings them back. Moving originals to Recently deleted is not available because Undo depends on them.",12,"Fg2");
            detail.Margin=new Thickness(0,2,0,0);stack.Children.Add(detail);
            Auto(card,"OverlapRetention","Originals are kept for Undo. "+detail.Text);
            return card;
        }

        private static Grid LaneGrid()
        {
            var grid=new Grid{MinHeight=48};
            foreach(var width in new[]{new GridLength(24),new GridLength(200),new GridLength(1,GridUnitType.Star),new GridLength(128)})
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=width});
            return grid;
        }

        private void BuildAxis(ReplayOverlap.Group group)
        {
            axis.Children.Clear();axis.ColumnDefinitions.Clear();
            foreach(var column in LaneGrid().ColumnDefinitions.Select(c=>c.Width).ToArray())axis.ColumnDefinitions.Add(new ColumnDefinition{Width=column});
            var start=group.Clips[0].Row.Details.CapturedAt;long span=group.LastUs-group.FirstUs;
            string Label(double at)=>start==default?NativeOverlapModel.Clock((long)(span*at)):
                start.AddTicks((long)(span*at)*10).ToLocalTime().ToString("T");
            var labels=new Grid{Margin=new Thickness(10,0,0,2)};Grid.SetColumn(labels,2);axis.Children.Add(labels);
            foreach(var (at,align) in new[]{(0d,HorizontalAlignment.Left),(.5,HorizontalAlignment.Center),(1d,HorizontalAlignment.Right)})
            {
                var text=T(Label(at),11,"Fg3");text.HorizontalAlignment=align;text.Tag=align;labels.Children.Add(text);
            }
        }

        private void Show(GroupView view)
        {
            if(ReferenceEquals(current,view)||overlay.Completion.IsCompleted)return;
            // Keep only current and previous group visuals, with stable selection identity.
            var previous=current;
            if(previous!=null)
                previous.Visual=new(lanes.ToArray(),rows.Skip(1).ToArray(),laneRows.Children.Cast<UIElement>().ToArray(),laneArtwork.ToArray());
            if(cachedPrevious!=null&&!ReferenceEquals(cachedPrevious,view))cachedPrevious.Visual=null;
            cachedPrevious=previous;
            current=view;lanes.Clear();laneRows.Children.Clear();rows.RemoveRange(1,rows.Count-1);laneArtwork.Clear();
            BuildAxis(view.Group);
            if(view.Visual is {} cached)
            {
                lanes.AddRange(cached.Lanes);rows.AddRange(cached.Rows);laneArtwork.AddRange(cached.Artwork);
                foreach(var child in cached.Children)laneRows.Children.Add(child);
                view.Visual=null;
            }
            else
            {
                for(int i=0;i<view.Group.Clips.Length;i++)AddLane(view,view.Group.Clips[i],i);
                foreach(var separate in NativeOverlapModel.SeparateRows(view.Group,review.Candidates))AddSeparate(view.Group,separate);
            }
            mainScroll.ScrollToTop();
            Reflow(body.ActualWidth>0?body.ActualWidth:900);Validate();
            _=artwork.Begin(laneArtwork.Concat(groupArtwork).ToArray());
        }

        private Border Thumbnail(ClipDto? card,List<OverlapReviewArtwork.Target> targets,double width=64,double height=36)
        {
            var host=Surface("Skel",6);host.Width=width;host.Height=height;host.VerticalAlignment=VerticalAlignment.Center;
            if(card!=null)targets.Add(new(card.Id,host));
            return host;
        }

        private (Grid Row,TextBlock Sub,TextBlock Note,Grid Track) Row(ReplayOverlap.Candidate clip,string note)
        {
            var row=LaneGrid();
            var name=new DockPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
            var art=Thumbnail(Card(clip),laneArtwork);DockPanel.SetDock(art,Dock.Left);name.Children.Add(art);
            var text=new StackPanel{Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};name.Children.Add(text);
            var title=T(clip.Title,12,"Fg1",true);title.ToolTip=clip.Title;text.Children.Add(title);
            var sub=T("",11,"Fg3");text.Children.Add(sub);
            Grid.SetColumn(name,1);row.Children.Add(name);
            var track=new Grid{Height=22,Margin=new Thickness(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(track,2);row.Children.Add(track);
            var detail=T(note,11,"Fg3");detail.TextWrapping=TextWrapping.Wrap;detail.Margin=new Thickness(10,0,0,0);Grid.SetColumn(detail,3);row.Children.Add(detail);
            laneRows.Children.Add(row);rows.Add((row,detail));return (row,sub,detail,track);
        }

        private void AddLane(GroupView view,ReplayOverlap.Candidate clip,int index)
        {
            var (row,sub,note,track)=Row(clip,"");
            var include=new CheckBox{IsChecked=view.Included.Contains(clip),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
            if(window.TryFindResource("EdCheck") is Style style)include.Style=style;
            Auto(include,"OverlapInclude"+index,"Include "+clip.Title);row.Children.Add(include);
            Auto(track,"OverlapTrack"+index,"Footage of "+clip.Title);
            void Changed()
            {
                bool changed=include.IsChecked==true?view.Included.Add(clip):view.Included.Remove(clip);
                if(changed&&ReferenceEquals(current,view)&&!overlay.Completion.IsCompleted)Validate();
            }
            include.Checked+=(_,_)=>Changed();include.Unchecked+=(_,_)=>Changed();
            row.Background=Brushes.Transparent;
            // Checkbox and row own distinct gestures, including checkbox template children.
            row.MouseLeftButtonDown+=(_,e)=>{
                if(include.IsMouseOver||e.OriginalSource is DependencyObject source&&include.IsAncestorOf(source))return;
                if(row.CaptureMouse())e.Handled=true;
            };
            row.MouseLeftButtonUp+=(_,e)=>{
                if(!row.IsMouseCaptured)return;
                bool inside=new Rect(row.RenderSize).Contains(e.GetPosition(row));
                row.ReleaseMouseCapture();e.Handled=true;
                if(inside&&ReferenceEquals(current,view)&&!overlay.Completion.IsCompleted)include.IsChecked=include.IsChecked!=true;
            };
            lanes.Add(new(clip,row,include,sub,note,track));
        }

        private void AddSeparate(ReplayOverlap.Group group,NativeOverlapModel.Separate separate)
        {
            var clip=separate.Clip;
            var (row,sub,_,track)=Row(clip,"Same time, "+separate.Reason.ToLowerInvariant());
            var alert=Glyph("alert",16,"Fg3");alert.HorizontalAlignment=HorizontalAlignment.Center;row.Children.Add(alert);
            sub.Text=$"{NativeOverlapModel.Clock(clip.Manifest.LastUs-clip.Manifest.FirstUs)} · {When(clip,"T")}";
            window.FillOverlapTrack(track,[(separate.Segment,OverlapFill.Different)]);
            row.Opacity=.6;row.ToolTip=$"{separate.Reason}. Footage from another recording is never combined.";
            Auto(row,"OverlapSeparate",$"{clip.Title}: same time, {separate.Reason.ToLowerInvariant()}, not combined");
        }

        private void ChangeUnit()
        {
            bool next=units.SelectedIndex==1;
            if(changingUnit||next==minutes)return;
            changingUnit=true;
            try
            {
                if(!OverlapDuration.TrySeconds(cap.Text,minutes,out var seconds))
                {
                    units.SelectedIndex=minutes?1:0;
                    return;
                }
                minutes=next;cap.Text=OverlapDuration.Format(seconds,minutes);range.Text=OverlapDuration.Range(minutes);
            }
            finally{changingUnit=false;}
            Validate();
        }

        private void Validate()
        {
            if(current==null||overlay.Completion.IsCompleted)return;
            Selected=null;string? problem=null;
            var chosen=current.Group.Clips.Where(current.Included.Contains).ToArray();
            if(!OverlapDuration.TrySeconds(cap.Text,minutes,out var limit))problem="Enter a duration from "+OverlapDuration.Range(minutes)+".";
            else
            {
                Limit=limit;
                try{Selected=ReplayOverlap.Select(chosen,limit);}
                catch(InvalidDataException ex){problem=ex.Message;}
            }
            string? custom = current.CustomName?.Trim();
            if (Selected != null && !string.IsNullOrEmpty(custom))
            {
                if (custom.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) custom = custom[..^4];
                if (custom != Gallery.ClipNaming.SafeComponent(custom))
                {
                    problem = "Choose a valid filename without a folder path.";
                    Selected = null;
                }
                else Selected = Selected with { CustomName = custom };
            }
            string name = current.CustomName ?? Selected?.OutputStem ?? "";
            if (outputName.Text != name)
            {
                fillingName = true;
                try { outputName.Text = name; }
                finally { fillingName = false; }
            }
            var plan=NativeOverlapModel.Build(current.Group,chosen,Selected!=null);
            var coveredClips=Selected==null?null:new HashSet<ReplayOverlap.Candidate>(Selected.Covered,ReferenceEqualityComparer.Instance);
            for(int i=0;i<lanes.Count;i++)
            {
                var view=lanes[i];var lane=plan.Lanes[i];
                window.FillOverlapTrack(view.Track,lane.Segments.Select(s=>(s,!lane.Included?OverlapFill.Excluded:s.Shared?OverlapFill.Shared:OverlapFill.Unique)));
                view.Sub.Text=$"{NativeOverlapModel.Clock(view.Clip.Manifest.LastUs-view.Clip.Manifest.FirstUs)} · {When(view.Clip,"T")}";
                bool covered=lane.Included&&coveredClips?.Contains(view.Clip)==true;
                view.Note.Text=!lane.Included?"Not included":lane.SharedUs<=0?"No shared range":
                    NativeOverlapModel.Seconds(lane.SharedUs)+" shared"+(covered?" · covered by others":"");
                view.Row.ToolTip=view.Clip.Title+" — "+view.Note.Text;
                AutomationProperties.SetItemStatus(view.Include,view.Note.Text);
                view.Row.Opacity=lane.Included?1:.7;
            }
            window.FillOverlapTrack(resultTrack,plan.Result is {} result?[(result,OverlapFill.Result)]:[]);
            if(Selected is {} group)
            {
                resultSub.Text=NativeOverlapModel.Clock(group.LastUs-group.FirstUs)+(plan.RepeatedUs>0?" · shared footage kept once":" · continuous footage");
                resultNote.Text=plan.EstimatedBytes is {} bytes?"About "+Bytes(bytes)+" new file":"";
                summary.Text=QuickClip.Views.ReplayOverlapWindow.Summary(group);
                proof.Text="Recorded packet proofs · "+(plan.RepeatedUs>0?NativeOverlapModel.Seconds(plan.RepeatedUs)+" of repeated footage":"no repeated footage")+" · packets checked when you combine";
            }
            else
            {
                resultSub.Text=chosen.Length<2?"Pick at least two clips":"Selection cannot be combined";
                resultNote.Text="";summary.Text="";proof.Text=problem??"";
            }
            proof.ToolTip=proof.Text;
            Res(proof,TextBlock.ForegroundProperty,Selected==null?"Warn":"Fg3");
            apply.IsEnabled=Selected!=null;
            SetButtonText(apply,Selected!=null?$"Combine {Selected.Clips.Length} clips":chosen.Length<2?"Choose 2 clips":"Combine clips");
            AutomationProperties.SetName(resultTrack,resultSub.Text);
        }

        // Wide: side list beside the lanes. Narrow: the list sits above them, and the note
        // column folds into each row's tooltip and status so the axis keeps usable width.
        private void Reflow(double width)
        {
            bool side=groups.Length>1,stacked=side&&width<780;
            Grid.SetColumn(sideHost,0);Grid.SetRow(sideHost,0);Grid.SetColumnSpan(sideHost,stacked?2:1);
            sideHost.Width=!side||stacked?double.NaN:224;
            sideHost.Margin=!side?new Thickness(0):stacked?new Thickness(0,0,0,12):new Thickness(0,0,12,0);
            list.MaxHeight=stacked?132:420;
            body.RowDefinitions[0].Height=stacked?GridLength.Auto:new GridLength(1,GridUnitType.Star);
            body.RowDefinitions[1].Height=stacked?new GridLength(1,GridUnitType.Star):new GridLength(0);
            Grid.SetColumn(mainScroll,stacked?0:1);Grid.SetRow(mainScroll,stacked?1:0);Grid.SetColumnSpan(mainScroll,stacked?2:1);
            double lanesWidth=width-(side&&!stacked?236:0);
            narrowLanes=lanesWidth<520;
            bool compact=lanesWidth<700;
            double name=narrowLanes?Math.Clamp(lanesWidth*.34,120,180):compact?188:200,note=narrowLanes?0:compact?96:128;
            foreach(var grid in rows.Select(r=>r.Row).Append(axis))
            {
                if(grid.ColumnDefinitions.Count!=4)continue;
                grid.ColumnDefinitions[1].Width=new GridLength(name);grid.ColumnDefinitions[3].Width=new GridLength(note);
            }
            foreach(var (_,text) in rows)text.Visibility=narrowLanes?Visibility.Collapsed:Visibility.Visible;
            // The middle clock label only fits on a wide axis.
            if(axis.Children.Count>0&&axis.Children[0] is Grid labels&&labels.Children.Count==3)
                labels.Children[1].Visibility=lanesWidth-name-note<300?Visibility.Collapsed:Visibility.Visible;
        }
    }
}


// Persisted whole seconds; four decimal minute places round-trip every supported second.
internal static class OverlapDuration
{
    internal static string Range(bool minutes)=>minutes?"0.5 to 60 minutes":"30 to 3600 seconds";
    internal static string Format(int seconds,bool minutes)=>minutes
        ?(seconds/60m).ToString("0.####",CultureInfo.CurrentCulture):seconds.ToString(CultureInfo.CurrentCulture);
    internal static bool TrySeconds(string text,bool minutes,out int seconds)
    {
        seconds=0;
        if(!minutes)
            return int.TryParse(text.Trim(),NumberStyles.None,CultureInfo.CurrentCulture,out seconds)&&seconds is >=30 and <=3600;
        if(!decimal.TryParse(text.Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.CurrentCulture,out var amount)||amount is <.5m or >60m)
            return false;
        seconds=(int)Math.Round(amount*60m,MidpointRounding.AwayFromZero);
        return true;
    }
}

// Dispatcher-owned coordinator: stale requests cannot publish even if they ignore cancellation.
internal sealed class OverlapReviewArtwork(CancellationToken lifetime,
    Func<string,CancellationToken,Task<BitmapSource?>> load,Func<bool> ended):IDisposable
{
    internal sealed record Target(string Id,Border Host);
    private readonly Dictionary<string,BitmapSource> cache=new(StringComparer.Ordinal);
    private readonly Queue<string> cachedIds=new();
    private CancellationTokenSource? active;
    private bool disposed;

    internal Task Begin(Target[] targets)
    {
        if(disposed||ended()||lifetime.IsCancellationRequested)return Task.CompletedTask;
        active?.Cancel();
        var request=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        active=request;
        return PublishAsync(request,targets);
    }

    private async Task PublishAsync(CancellationTokenSource request,Target[] targets)
    {
        var token=request.Token;
        bool Current()=>!disposed&&!ended()&&!token.IsCancellationRequested&&ReferenceEquals(active,request);
        try
        {
            // Selected lanes first, then group-list art. Duplicate IDs share results.
            foreach(var group in targets.GroupBy(t=>t.Id,StringComparer.Ordinal))
            {
                if(!Current())return;
                if(!cache.TryGetValue(group.Key,out var bitmap))
                {
                    bitmap=await Task.Run(()=>load(group.Key,token),token);
                    if(!Current())return;
                    if(bitmap==null)
                    {
                        // Bounded retry: the backend can decline admission while busy.
                        await Task.Delay(100,token);
                        bitmap=await Task.Run(()=>load(group.Key,token),token);
                        if(!Current())return;
                        if(bitmap==null)continue;
                    }
                    if(cache.Count>=128)cache.Remove(cachedIds.Dequeue());
                    cache.Add(group.Key,bitmap);cachedIds.Enqueue(group.Key);
                }
                foreach(var target in group)
                    if(target.Host.Background is not ImageBrush existing||!ReferenceEquals(existing.ImageSource,bitmap))
                        target.Host.Background=new ImageBrush(bitmap){Stretch=Stretch.UniformToFill};
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Overlap thumbnail unavailable",ex);}
        finally
        {
            if(ReferenceEquals(active,request))active=null;
            request.Dispose();
        }
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;active?.Cancel();cache.Clear();cachedIds.Clear();
    }
}
