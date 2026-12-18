using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using QuickClip.Media;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeEditorGainControlTests
{
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T typed) yield return typed;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static T Find<T>(DependencyObject root, string id) where T : FrameworkElement =>
        Descendants<T>(root).Single(c => AutomationProperties.GetAutomationId(c) == id);
    private static Task OnSta(Action action)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); result.SetResult(); }
            catch (Exception e) { result.SetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public Task Wide_inspector_tabs_fit_after_dragging_to_minimum_and_back()=>OnSta(()=>
    {
        using var edit=new NativeEditView(new EditSourceInfo(12,640,360,[]),
            new EditSelection([new(0,12)],null,[],"mp4","high",null),null!,"synthetic",default);
        var inspector=edit.Inspector;
        foreach(var resource in new[]{"Design","EditorInspectorControls","EditorControls"})
            inspector.Resources.MergedDictionaries.Add(new ResourceDictionary
                {Source=new Uri($"/Muninn;component/NativeUi/{resource}.xaml",UriKind.Relative)});
        edit.SetTier(EditorTier.Wide);
        foreach(int width in new[]{316,260,420})
        {
            inspector.Measure(new Size(width,500));
            inspector.Arrange(new Rect(0,0,width,500));
            inspector.UpdateLayout();
            var export=Find<RadioButton>(inspector,"InspectorTabExport");
            var grid=(Grid)export.Parent;
            grid.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            inspector.Measure(new Size(width,500));
            inspector.Arrange(new Rect(0,0,width,500));
            inspector.UpdateLayout();
            foreach(var tab in grid.Children.OfType<RadioButton>())
            {
                Assert.True(tab.ActualWidth>0);
                Assert.InRange(tab.TranslatePoint(new Point(tab.ActualWidth,0),inspector).X,0,width);
                Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(tab)));
            }
            if(width==420)Assert.Equal(Visibility.Visible,Descendants<TextBlock>(export).Single(t=>t.Text=="Export").Visibility);
        }
    });

    [Fact]
    public Task Header_keeps_share_mounted_left_of_export_and_reverses_without_recreation()=>OnSta(()=>
    {
        var share=new Button{Width=90,Height=32};
        var export=new Button{Width=120,Height=32};
        var split=new StackPanel{Orientation=Orientation.Horizontal};
        split.Children.Add(export);split.Children.Add(new Button{Width=30,Height=32});
        var strip=new NativeMediaActionStrip(share,split){HorizontalAlignment=HorizontalAlignment.Right};
        var grid=new Grid();grid.Children.Add(strip);
        void Layout(){grid.Measure(new Size(400,48));grid.Arrange(new Rect(0,0,400,48));grid.UpdateLayout();}
        double X(FrameworkElement element)=>element.TransformToAncestor(grid).Transform(new Point(0,0)).X;
        Layout();double watchX=X(share);
        Assert.Equal(0,strip.RevealWidth);
        strip.SetEditor(true,false);Layout();
        Assert.Equal(158,strip.RevealWidth);Assert.Same(share,strip.Share);
        Assert.True(X(share)<watchX);Assert.True(X(export)>=X(share)+share.ActualWidth);
        double editorX=X(share);
        strip.SetEditor(true,true);Layout();Assert.Equal(editorX,X(share));
        export.Width=160;Layout();
        Assert.Equal(198,strip.RevealWidth);
        Assert.True(X(share)<editorX);
        export.Width=32;strip.SetEditor(true,true);Layout();
        Assert.Equal(70,strip.RevealWidth);Assert.True(X(share)>editorX);
        strip.SetEditor(false,false);Layout();Assert.Equal(watchX,X(share));
        Assert.Equal(0,strip.RevealWidth);Assert.Same(share,strip.Share);
        for(int i=0;i<12;i++)
        {
            strip.SetEditor(true,true);Layout();
            Assert.Equal(70,strip.RevealWidth);Assert.True(export.ActualWidth>=32);
            Assert.True(X(export)>=X(share)+share.ActualWidth);
            strip.SetEditor(false,true);
        }
        Layout();Assert.Equal(0,strip.RevealWidth);
    });

    [Fact]
    public Task Bookmarks_at_both_ends_and_overlaps_have_separate_hit_band()=>OnSta(()=>
    {
        var model=new TimelineModel();model.SetDuration(12);
        model.SetBookmarks([(0,"Start"),(6,"Middle"),(12,"End")]);
        var ruler=new NativeTimeline(model);
        Assert.Equal(0,ruler.BookmarkAt(new Point(0,38),120));
        Assert.Equal(1,ruler.BookmarkAt(new Point(60,38),120));
        Assert.Equal(2,ruler.BookmarkAt(new Point(120,38),120));
        Assert.Equal(-1,ruler.BookmarkAt(new Point(60,5),120));
        Assert.Equal(-1,ruler.BookmarkAt(new Point(60,25),120));
        Assert.Equal(-1,ruler.BookmarkAt(new Point(4,38),6));
        model.SetView(3,9);
        Assert.Equal(-1,ruler.BookmarkAt(new Point(0,38),120));
        Assert.Equal(1,ruler.BookmarkAt(new Point(60,38),120));
        Assert.Equal(-1,ruler.BookmarkAt(new Point(120,38),120));
    });

    [Theory]
    [InlineData(1,0)]
    [InlineData(2,1)]
    [InlineData(3,2)]
    [InlineData(6,5)]
    [InlineData(10,9)]
    [InlineData(64,63)]
    public Task EX_E01_Thicker_indicator_rows_keep_selected_identity_and_timestamp_band(int count,int selected)=>OnSta(()=>
    {
        var face=new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
        double height=NativeTimeline.HeightForRanges(count);
        Assert.Equal(44+Math.Max(0,count*NativeTimeline.IndicatorPitch(count)-15),height);
        foreach(double dpi in new[]{1d,1.25,1.5,2})
        {
            var label=new FormattedText("0:12",System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,face,10.5,Brushes.White,dpi);
            double labelTop=height-12-label.Height+2;
            Rect? previous=null;
            for(int row=0;row<count;row++)
            {
                var rect=NativeTimeline.IndicatorRect(row,-20,120,100,row==selected,count);
                Assert.Equal(0,rect.Left);Assert.Equal(100,rect.Right);
                Assert.True(rect.Bottom<=labelTop,$"Strip {rect.Bottom} overlaps label at {labelTop}");
                if(count<=5)Assert.Equal(row==selected?5:4,rect.Height);
                else Assert.InRange(rect.Height,1.499,4);
                Assert.Equal(3+NativeTimeline.IndicatorPitch(count)*row,rect.Top);
                if(previous is Rect p)Assert.True(p.Bottom<=rect.Top);
                previous=rect;
            }
        }
        var model=new TimelineModel();model.SetDuration(12);
        var parts=EditorParts.FromLegacy(Enumerable.Repeat(new MediaRange(1,10),count).ToArray(),null).Select(selected);model.SetParts(parts);
        var ruler=new NativeTimeline(model);
        for(int row=0;row<count;row++)
        {
            var rect=NativeTimeline.IndicatorRect(row,10,100,120,row==selected,count);
            Assert.Equal(row,ruler.IndicatorAt(new Point(60,rect.Top+rect.Height/2),120));
        }
        Assert.Equal(-1,ruler.IndicatorAt(new Point(60,height-19),120));
    });

    [Fact]
    public Task EX_E03_Shift_drag_whole_selected_overlap_clamps_and_commits_once()=>OnSta(()=>
    {
        var parts=EditorParts.FromLegacy([new(1,5),new(3,6),new(7,9)],null).Select(1);
        using var view=new NativeEditView(new EditSourceInfo(12,640,360,[]),
            parts.Project(new EditSelection(parts.Ranges,null,[],"mp4","high",null)),null!,"synthetic",default);
        view.QuickFooter.Measure(new Size(1200,280));view.QuickFooter.Arrange(new Rect(0,0,1200,280));view.QuickFooter.UpdateLayout();
        var ruler=Descendants<NativeTimeline>(view.QuickFooter).Single();
        view.Timeline.Snap=false;
        var edge=new Point(300,25);
        Assert.Equal(1,ruler.WholePartAt(edge,1200,System.Windows.Input.ModifierKeys.Shift));
        Assert.Equal(-1,ruler.WholePartAt(edge,1200,System.Windows.Input.ModifierKeys.None));
        Assert.True(ruler.BeginPointerGesture(edge,1200,System.Windows.Input.ModifierKeys.Shift));
        ruler.UpdatePointerGesture(new Point(200,25),1200);
        ruler.UpdatePointerGesture(new Point(100,25),1200);
        Assert.False(view.CanUndo);Assert.Equal(parts.Parts,view.Parts.Parts);
        ruler.FlushGesture();
        Assert.Equal(new MediaRange(1,4),view.SelectedRange);
        Assert.Equal(parts.Parts[0],view.Parts.Parts[0]);Assert.Equal(parts.Parts[2],view.Parts.Parts[2]);
        Assert.Equal(parts.SelectedId,view.Parts.SelectedId);Assert.Equal(parts.Selected.Color,view.Parts.Selected.Color);
        Assert.True(view.CanUndo);view.Undo();Assert.Equal(parts.Parts,view.Parts.Parts);Assert.False(view.CanUndo);
        view.Redo();Assert.Equal(new MediaRange(1,4),view.SelectedRange);view.Undo();
        Assert.True(ruler.BeginPointerGesture(edge,1200,System.Windows.Input.ModifierKeys.Shift));
        ruler.UpdatePointerGesture(new Point(1200,25),1200);ruler.FlushGesture();
        Assert.Equal(new MediaRange(9,12),view.SelectedRange);
        view.Undo();Assert.False(view.CanUndo);
        Assert.True(ruler.BeginPointerGesture(edge,1200,System.Windows.Input.ModifierKeys.Shift));
        ruler.UpdatePointerGesture(new Point(700,25),1200);ruler.UpdatePointerGesture(edge,1200);ruler.FlushGesture();
        Assert.False(view.CanUndo);Assert.Equal(parts.Parts,view.Parts.Parts);
        Assert.True(ruler.BeginPointerGesture(edge,1200,System.Windows.Input.ModifierKeys.Shift));
        ruler.UpdatePointerGesture(new Point(700,25),1200);ruler.CancelGesture();
        Assert.False(view.CanUndo);Assert.Equal(parts.Parts,view.Parts.Parts);
        Assert.True(ruler.BeginPointerGesture(edge,1200,System.Windows.Input.ModifierKeys.None));
        ruler.UpdatePointerGesture(new Point(400,25),1200);ruler.FlushGesture();
        Assert.Equal(new MediaRange(4,6),view.SelectedRange);view.Undo();Assert.Equal(parts.Parts,view.Parts.Parts);
    });

    [Fact]
    public Task EX_E04_E06_Crop_copy_checked_targets_one_undo_and_order_menu_only_when_useful()=>OnSta(()=>
    {
        var parts=EditorParts.FromLegacy([new(0,5),new(2,7),new(4,8),new(6,10)],null).Select(1).WithCrop(new(20,10,320,180));
        using var view=new NativeEditView(new EditSourceInfo(12,640,360,[]),
            parts.Project(new EditSelection(parts.Ranges,parts.Selected.Crop,[],"mp4","high",null)),null!,"synthetic",default);
        var menu=view.BuildCopyCropMenu();
        MenuItem Item(string id)=>menu.Items.OfType<MenuItem>().Single(i=>AutomationProperties.GetAutomationId(i)==id);
        var apply=Item("ApplyCopyPartCrop");
        Assert.False(apply.IsEnabled);
        Item("CopyCropPart0").IsChecked=true;Item("CopyCropPart2").IsChecked=true;
        Assert.True(apply.IsEnabled);Assert.False(Item("CopyCropPart3").IsChecked);
        Assert.False(view.CanUndo);
        apply.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(parts.Selected.Crop,view.Parts.Parts[0].Crop);Assert.Equal(parts.Selected.Crop,view.Parts.Parts[2].Crop);
        Assert.Null(view.Parts.Parts[3].Crop);Assert.Equal(parts.SelectedId,view.Parts.SelectedId);
        Assert.Equal(parts.Ranges,view.Parts.Ranges);Assert.Equal(parts.Parts.Select(p=>p.Id),view.Parts.Parts.Select(p=>p.Id));
        Assert.True(view.CanUndo);view.Undo();Assert.Equal(parts.Parts,view.Parts.Parts);Assert.False(view.CanUndo);
        Assert.False(view.CopyCropToParts(view.Selection,[]));Assert.False(view.CopyCropToParts(view.Selection,[Guid.NewGuid()]));
        Assert.False(view.CopyCropToParts(view.Selection,[view.Parts.SelectedId]));Assert.False(view.CanUndo);
        var old=view.Selection;view.SelectPart(0,false);Assert.False(view.CopyCropToParts(old,[parts.Parts[2].Id]));
        Assert.False(view.CanUndo);
        var ruler=new NativeTimeline(view.Timeline);
        Assert.Contains(view.BuildRulerMenu(ruler,3).Items.OfType<MenuItem>(),i=>AutomationProperties.GetAutomationId(i)=="RulerPartOrder");
        using var single=new NativeEditView(new EditSourceInfo(12,640,360,[]),
            new EditSelection([new(0,12)],null,[],"mp4","high",null),null!,"synthetic",default);
        var singleMenu=single.BuildRulerMenu(new NativeTimeline(single.Timeline),3);
        Assert.DoesNotContain(singleMenu.Items.OfType<MenuItem>(),i=>AutomationProperties.GetAutomationId(i)=="RulerPartOrder");
        Assert.Contains(singleMenu.Items.OfType<MenuItem>(),i=>AutomationProperties.GetAutomationId(i)=="RulerAddPart");
    });

    [Fact]
    public Task EX_E05_Speed_controls_share_readback_across_modes_and_reset_for_new_clip()=>OnSta(()=>
    {
        var watch=new WatchView();using var edit=new NativeEditView(new EditSourceInfo(12,640,360,[]),
            new EditSelection([new(0,12)],null,[],"mp4","high",null),null!,"synthetic",default);
        var requests=new List<double>();
        watch.Requested+=(action,value)=>{if(action=="speed"){requests.Add(value!.Value);watch.SetSpeed(value.Value);}};
        watch.Present("",12,0,true,100,false,true,"","100%",false,false,false);
        void Arrange(string mode,double width)
        {
            watch.SetMode(mode,edit,false);watch.Measure(new Size(width,720));watch.Arrange(new Rect(0,0,width,720));watch.UpdateLayout();
        }
        Arrange("Quick Edit",900);
        var half=Find<RadioButton>(watch,"QuickPlaybackSpeed:0.5");
        var normal=Find<RadioButton>(watch,"QuickPlaybackSpeed:1");
        var twice=Find<RadioButton>(watch,"QuickPlaybackSpeed:2");
        Assert.True(normal.IsChecked);Assert.True(half.IsEnabled);
        foreach(var b in new[]{half,normal,twice})
        {
            var bounds=b.TransformToAncestor(watch).TransformBounds(new Rect(b.RenderSize));
            Assert.InRange(bounds.Left,0,900);Assert.InRange(bounds.Right,0,900);
        }
        half.IsChecked=true;Assert.Equal(new[]{.5},requests);
        Arrange("Advanced",1200);Assert.True(Find<RadioButton>(watch,"PlaybackSpeed:0.5").IsChecked);
        Find<RadioButton>(watch,"PlaybackSpeed:2").IsChecked=true;Assert.Equal(new[]{.5,2d},requests);
        Arrange("Quick Edit",900);Assert.True(twice.IsChecked);Assert.False(normal.IsChecked);
        watch.SetSpeed(1);Assert.True(normal.IsChecked);Assert.Equal(2,requests.Count);
        watch.PrepareForClipSwitch();Assert.False(half.IsEnabled);Assert.True(normal.IsChecked);Assert.Equal(2,requests.Count);
    });

    [Theory]
    [InlineData(900,300,110,200,true)]
    [InlineData(900,110,300,200,true)]
    [InlineData(480,300,110,200,true)]
    [InlineData(480,110,260,200,false)]
    public Task EX_E08_Mode_selector_centers_in_header_and_avoids_actions(double width,double leftWidth,double rightWidth,double modeWidth,bool centered)=>OnSta(()=>
    {
        var header=new NativeMediaHeaderLayout{ClipToBounds=true};
        var left=new Border{Child=new Border{Width=leftWidth,Height=32},ClipToBounds=true};
        var modes=new Border{Width=modeWidth,Height=32};var actions=new Border{Width=rightWidth,Height=32};
        header.Children.Add(left);header.Children.Add(modes);header.Children.Add(actions);
        header.Measure(new Size(width,52));header.Arrange(new Rect(0,0,width,52));header.UpdateLayout();
        var a=System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(actions);
        var m=System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(modes);
        var l=System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(left);
        Assert.True(l.Right<=m.Left+.1);Assert.True(m.Right<=a.Left+.1);Assert.Equal(width,a.Right,3);
        if(centered)Assert.InRange(Math.Abs(m.Left+m.Width/2-width/2),0,1);
        else Assert.True(m.Left+m.Width/2<width/2);
    });

    [Fact]
    public Task Explicit_scope_buttons_select_one_scope_and_keep_loop_independent()=>OnSta(()=>
    {
        var watch=new WatchView();
        using var edit=new NativeEditView(new EditSourceInfo(12,640,360,[]),
            new EditSelection([new(0,12)],null,[],"mp4","high",null),null!,"synthetic",default);
        var requests=new List<(string,double?)>();watch.Requested+=(action,value)=>requests.Add((action,value));
        void Arrange(string mode)
        {
            watch.SetMode(mode,edit,animate:false);
            watch.Measure(new Size(920,650));watch.Arrange(new Rect(0,0,920,650));watch.UpdateLayout();
        }
        Arrange("Advanced");
        var source=Find<ToggleButton>(watch,"PlaybackScope");
        var part=Find<ToggleButton>(watch,"PlaybackScopeSelected");
        Assert.Equal("Full source",source.Content);Assert.Equal("Selected part",part.Content);
        Assert.True(part.IsChecked);Assert.False(source.IsChecked);
        source.IsChecked=true;
        Assert.True(watch.EntireSource);Assert.False(part.IsChecked);
        Assert.Equal(("scope",(double?)1),requests.Single());
        source.IsChecked=false;Assert.True(source.IsChecked);Assert.True(watch.EntireSource);
        watch.ToggleLoop();Assert.True(watch.Loop);
        Arrange("Quick Edit");
        var quickSource=Find<ToggleButton>(watch,"QuickPlaybackScope");
        var quickPart=Find<ToggleButton>(watch,"QuickPlaybackScopeSelected");
        Assert.True(quickSource.IsChecked);Assert.False(quickPart.IsChecked);
        quickPart.IsChecked=true;Assert.False(watch.EntireSource);Assert.True(watch.Loop);
        Assert.False(quickSource.IsChecked);Assert.True(quickPart.IsChecked);
        Assert.Equal(("scope",(double?)0),requests.Last());
        quickPart.IsChecked=false;Assert.True(quickPart.IsChecked);
        Assert.Equal(3,requests.Count);
    });

    [Fact]
    public Task Real_watch_controls_keep_scope_independent_and_video_zoom_contextual()=>OnSta(()=>
    {
        var view=new WatchView();
        var zoom=(Button)view.FindName("ResolutionBadge");
        Assert.False(view.Loop);Assert.False(view.EntireSource);
        Assert.Equal(Visibility.Collapsed,zoom.Visibility);
        var requests=new List<string>();view.Requested+=(action,_)=>requests.Add(action);
        view.SetPlaybackOptions(true,false);Assert.True(view.EntireSource);Assert.False(view.Loop);
        view.ToggleLoop();Assert.True(view.Loop);Assert.True(view.EntireSource);Assert.Equal(new[]{"loop"},requests);
        view.SetPlaybackOptions(false,true);Assert.False(view.EntireSource);Assert.True(view.Loop);
        view.Present("1920x1080",10,3,true,100,false,true,"","125%",true,false,false);
        Assert.Equal(Visibility.Visible,zoom.Visibility);
        view.Measure(new Size(650,480));view.Arrange(new Rect(0,0,650,480));view.UpdateLayout();
        var z=zoom.TransformToAncestor(view).TransformBounds(new Rect(0,0,zoom.ActualWidth,zoom.ActualHeight));
        var v=view.VideoSlot.TransformToAncestor(view).TransformBounds(new Rect(0,0,view.VideoSlot.ActualWidth,view.VideoSlot.ActualHeight));
        Assert.False(z.IntersectsWith(v));
        zoom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Equal("resetViewport",requests.Last());
        view.Present("1920x1080",10,3,true,100,false,true,"","100%",false,false,false);
        Assert.Equal(Visibility.Collapsed,zoom.Visibility);
    });

    [Fact]
    public Task Identical_parts_remain_selectable_and_reorder_undo_redo_preserve_identity()=>OnSta(()=>
    {
        using var view=new NativeEditView(new EditSourceInfo(12,640,360,[]),
            new EditSelection([new(0,12)],null,[],"mp4","high",null),null!,"synthetic",default);
        view.AddRange();Assert.True(view.SetCrop(new(0,0,320,180)));var a=view.Parts.Selected;
        view.AddRange();Assert.True(view.SetCrop(new(20,10,200,100)));var b=view.Parts.Selected;
        Assert.Equal(a.Range,b.Range);Assert.NotEqual(a.Id,b.Id);Assert.NotEqual(a.Color,b.Color);
        view.SelectPart(1,false);Assert.Equal(a.Id,view.Parts.SelectedId);Assert.Equal(1,view.Timeline.RangeAt(6));
        view.SelectPart(2,false);Assert.Equal(b.Id,view.Parts.SelectedId);Assert.Equal(2,view.Timeline.RangeAt(6));
        var original=view.Parts.Parts.ToArray();
        Assert.True(view.MovePart(b.Id,0));Assert.Equal(b,view.Parts.Parts[0]);Assert.Equal(b.Id,view.Parts.SelectedId);
        Assert.Equal(0,view.Timeline.RangeAt(6));
        view.Undo();Assert.Equal(original,view.Parts.Parts);
        view.Redo();Assert.Equal(b,view.Parts.Parts[0]);Assert.Equal(a,view.Parts.Parts[2]);
        Assert.True(view.MovePart(b.Id,2));Assert.Equal(original,view.Parts.Parts);
    });
    [Fact]
    public Task Real_editor_part_identity_selection_crop_history_and_limit()=>OnSta(()=>
    {
        var info=new EditSourceInfo(12,640,360,[]);
        var initial=new EditSelection([new(0,12)],null,[],"mp4","high",null);
        using var view=new NativeEditView(info,initial,null!,"synthetic",default);
        var original=view.Parts.Selected;
        view.AddRange();
        Assert.Equal(new MediaRange(5,7),view.SelectedRange);
        Assert.Equal(original,view.Parts.Parts[0]);
        var added=view.Parts.Selected;
        Assert.Equal(1,view.Timeline.RangeAt(6));
        Assert.True(view.SetCrop(new(0,0,320,180)));
        Assert.True(view.SetRange(1,4,8));
        Assert.Equal(added.Id,view.Parts.Selected.Id);
        Assert.Equal(added.Color,view.Parts.Selected.Color);
        view.SelectPart(0,false);
        Assert.Null(view.Selection.Crop);
        Assert.Equal(0,view.Timeline.RangeAt(6));
        view.SelectPart(1,false);
        Assert.Equal(new EditCrop(0,0,320,180),view.Selection.Crop);
        view.Undo();
        Assert.Equal(new MediaRange(5,7),view.SelectedRange);
        view.Redo();
        Assert.Equal(new MediaRange(4,8),view.SelectedRange);
        Assert.Equal(added.Id,view.Parts.Selected.Id);
        view.AddRangeAt(11.8);
        Assert.Equal(new MediaRange(10,12),view.SelectedRange);
        Assert.Equal(original,view.Parts.Parts[0]);
        for(int i=view.Parts.Parts.Length;i<10;i++)view.AddRangeAt(1);
        var before=view.Parts.Parts.ToArray();
        string? feedback=null;view.Report+=s=>feedback=s;
        view.AddRange();
        Assert.Equal(10,before.Length);
        Assert.Equal(EditorParts.AddLimitMessage,feedback);
        Assert.Equal(before,view.Parts.Parts);
        view.Undo();Assert.Equal(9,view.Parts.Parts.Length);
        view.Redo();Assert.Equal(before,view.Parts.Parts);
    });

    [Fact]
    public Task Real_editor_fields_mixer_mute_and_history_share_one_gain_state() => OnSta(() =>
    {
        // No window, no physical input, no source opening or waveform requests.
        // The actual native editor controls are constructed and exercised.
        var info = new EditSourceInfo(10, 640, 360,
            Enumerable.Range(1, 6).Select(i => new EditTrackInfo(i, "Mic " + i, 2)).ToArray());
        var initial = new EditSelection([new(0, 10)], null, info.Tracks.Select(t => new EditTrack(t.Index, 1)).ToArray(), "mp4", "high", null);
        using var view = new NativeEditView(info, initial, null!, "synthetic", default);
        var footer = view.QuickFooter;
        var lane = view.AdvancedTimeline;
        view.QuickLead.Content = new Border { Width = 180, Height = 30 };
        void Arrange(FrameworkElement element, double w, double h)
        {
            element.Measure(new Size(w, h)); element.Arrange(new Rect(0, 0, w, h)); element.UpdateLayout();
        }
        view.SetTier(EditorTier.Compact);
        Arrange(footer, 650, 240);
        Arrange(lane, 650, 350);
        var percent = Find<TextBox>(footer, "QuickGainPercent1");
        var db = Find<TextBox>(footer, "QuickGainDb1");
        var lanePercent = Find<TextBox>(lane, "LaneGainPercent1");
        var laneDb = Find<TextBox>(lane, "LaneGainDb1");
        var slider = Find<Slider>(footer, "QuickGain1");
        var mute = Find<CheckBox>(footer, "QuickTrack1");
        var quickPreview = Find<ToggleButton>(footer, "QuickPreviewEdits");
        var advancedPreview = Find<ToggleButton>(lane, "PreviewEdits");
        int previews = 0;
        view.Preview += on => { if (on) previews++; };
        percent.Text = "25%"; // automation-style unfocused value change commits
        Assert.Equal(.25, view.Selection.Tracks.Single(t => t.Index == 1).Gain);
        Assert.Equal(.25, slider.Value);
        Assert.Equal("25%", lanePercent.Text);
        Assert.Equal("-12 dB", db.Text);
        Assert.Equal(db.Text, laneDb.Text);
        Assert.True(view.PreviewingEdits && quickPreview.IsChecked == true && advancedPreview.IsChecked == true);
        Assert.Equal(1, previews);
        laneDb.Text = "-20";
        Assert.Equal(.1, view.Selection.Tracks.Single(t => t.Index == 1).Gain);
        Assert.Equal("10%", percent.Text);
        view.Undo();
        Assert.Equal("25%", percent.Text);
        view.Redo();
        Assert.Equal("10%", percent.Text);
        percent.Text = "900";
        Assert.Equal("10%", percent.Text);
        mute.IsChecked = false;
        Assert.DoesNotContain(view.Selection.Tracks, t => t.Index == 1);
        Assert.Equal(.1, view.Selection.DisabledTrackGains[1]);
        Assert.False(percent.IsEnabled);Assert.Equal("Muted",db.Text);Assert.Equal("0%",percent.Text);
        view.Undo();
        Assert.Equal(.1, view.Selection.Tracks.Single(t => t.Index == 1).Gain);
        view.Redo();
        mute.IsChecked = true;
        Assert.Equal(.1, view.Selection.Tracks.Single(t => t.Index == 1).Gain);
        Assert.True(percent.IsEnabled);
        Assert.Equal(5, view.Selection.Tracks.Count(t => t.Gain == 1));
        percent.Text="12.3456%";
        Assert.Equal(.123456,view.Selection.Tracks.Single(t=>t.Index==1).Gain,6);
        Assert.Equal("12%",percent.Text);
        view.SetTier(EditorTier.Medium);view.SetTier(EditorTier.Wide);
        Assert.Equal(.123456,view.Selection.Tracks.Single(t=>t.Index==1).Gain,6);
        Assert.True(view.QuickMixer.Overflowing);
        for (int page = 0; page < view.QuickMixer.Count && view.QuickMixer.First + view.QuickMixer.Shown < view.QuickMixer.Count; page++) view.QuickMixer.Page(1);
        Assert.Equal(6, view.QuickMixer.First + view.QuickMixer.Shown);
    });

    [Fact]
    public Task AC_Q01_Reset_restores_all_edits_once_but_preserves_view_and_scope()=>OnSta(()=>
    {
        var info=new EditSourceInfo(12,640,360,[new(1,"Mic",1),new(2,"Desktop",2)]);
        var parts=EditorParts.FromLegacy([new(1,4),new(6,9)],null).Select(1).WithCrop(new(20,10,320,180));
        var initial=parts.Project(new EditSelection(parts.Ranges,parts.Selected.Crop,[new(1,.35)],"mp4","size",8)
            {DisabledTrackGains=new Dictionary<int,double>{{2,.6}}});
        using var edit=new NativeEditView(info,initial,null!,"fixture",default);
        var watch=new WatchView();watch.SetMode("Quick Edit",edit,false);
        watch.SetPlaybackOptions(true,true);edit.SetPreview(true);
        edit.Timeline.SetView(2,10);edit.SetPosition(7);
        void Layout(){watch.Measure(new Size(1200,720));watch.Arrange(new Rect(0,0,1200,720));watch.UpdateLayout();}
        Layout();
        var reset=Find<Button>(edit.QuickFooter,"ResetRanges");
        Assert.Equal("Reset to Original",AutomationProperties.GetName(reset));
        Assert.Contains("Confirmation required",(string)reset.ToolTip);Assert.True(reset.IsEnabled);
        int requests=0,changes=0;bool confirm=false;
        edit.ResetRequested+=()=>{requests++;if(confirm)edit.ResetEdits();};
        edit.Changed+=()=>changes++;
        var prior=edit.Selection;
        reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1,requests);Assert.Same(prior,edit.Selection);Assert.False(edit.CanUndo);Assert.Equal(0,changes);
        confirm=true;reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(2,requests);Assert.Equal(1,changes);Assert.True(edit.CanUndo);
        var restored=edit.Selection;
        Assert.Equal(new[]{new MediaRange(0,12)},restored.Ranges);Assert.Null(restored.Crop);
        Assert.Equal(new[]{new EditTrack(1,1),new EditTrack(2,1)},restored.Tracks);
        Assert.Empty(restored.DisabledTrackGains);Assert.Equal(parts.Parts[0].Id,edit.Parts.SelectedId);
        Assert.Equal(("mp4","size",(double?)8),(restored.Format,restored.Quality,restored.SizeMB));
        Assert.Equal((2d,10d,7d),(edit.Timeline.ViewStart,edit.Timeline.ViewEnd,edit.Timeline.Position));
        Assert.True(watch.EntireSource&&watch.Loop&&edit.PreviewingEdits);
        Assert.False(edit.CanResetEdits);Assert.False(reset.IsEnabled);
        edit.ResetEdits();Assert.Same(restored,edit.Selection);Assert.Equal(1,changes);
        edit.Undo();
        Assert.Equal(parts.Parts,edit.Parts.Parts);Assert.Equal(parts.SelectedId,edit.Parts.SelectedId);
        Assert.Equal(prior.Crop,edit.Selection.Crop);Assert.Equal(prior.Tracks,edit.Selection.Tracks);
        Assert.Equal(.6,edit.Selection.DisabledTrackGains[2]);Assert.True(reset.IsEnabled);
        Assert.True(edit.CanRedo);Assert.False(edit.CanUndo);
        edit.Redo();Assert.Equal(restored.NativeParts!.Parts,edit.Parts.Parts);
        Assert.Equal((2d,10d,7d),(edit.Timeline.ViewStart,edit.Timeline.ViewEnd,edit.Timeline.Position));
        Assert.False(edit.CanResetEdits);Assert.True(watch.EntireSource&&watch.Loop);
        var clean=edit.Selection;edit.ResetEdits();Assert.Same(clean,edit.Selection);
        watch.SetMode("Advanced",edit,false);Layout();
        var solo=Find<ToggleButton>(edit.AdvancedTimeline,"LaneSolo1");
        solo.IsChecked=true;Assert.Single(edit.PreviewSelection.Tracks);
        edit.ResetEdits();Assert.False(solo.IsChecked);Assert.Equal(2,edit.PreviewSelection.Tracks.Length);
        Assert.Same(clean,edit.Selection);edit.Undo();Assert.Equal(parts.Parts,edit.Parts.Parts);
    });

    [Fact]
    public Task AC_Q02_A07_Actual_zoom_controls_anchor_fit_and_separate_video_zoom()=>OnSta(()=>
    {
        using var edit=new NativeEditView(new EditSourceInfo(12,640,360,[]),
            new EditSelection([new(1,8)],null,[],"mp4","high",null),null!,"fixture",default);
        var watch=new WatchView();watch.SetMode("Quick Edit",edit,false);
        var commands=new List<string>();
        watch.Requested+=(command,_)=>{commands.Add(command);switch(command){case "zoomIn":edit.ZoomIn();break;case "zoomOut":edit.ZoomOut();break;case "fit":edit.Fit();break;}};
        void Layout(double width){watch.Measure(new Size(width,720));watch.Arrange(new Rect(0,0,width,720));watch.UpdateLayout();}
        Layout(1200);edit.SetPosition(3);
        var selection=edit.Selection;var footer=edit.QuickFooter;
        var reset=Find<Button>(footer,"ResetRanges");var plus=Find<Button>(footer,"QuickTimelineZoomIn");
        var minus=Find<Button>(footer,"QuickTimelineZoomOut");var fit=Find<Button>(footer,"QuickTimelineFit");
        Assert.Contains("timeline",AutomationProperties.GetName(plus),StringComparison.OrdinalIgnoreCase);
        Assert.Contains("timeline",AutomationProperties.GetName(minus),StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Show full timeline",AutomationProperties.GetName(fit));
        Assert.StartsWith("Timeline ",((TextBlock)fit.Content).Text);
        Assert.True(plus.IsEnabled);Assert.False(minus.IsEnabled);Assert.False(fit.IsEnabled);
        var resetBounds=reset.TransformToAncestor(footer).TransformBounds(new Rect(0,0,reset.ActualWidth,reset.ActualHeight));
        var plusBounds=plus.TransformToAncestor(footer).TransformBounds(new Rect(0,0,plus.ActualWidth,plus.ActualHeight));
        Assert.False(resetBounds.IntersectsWith(plusBounds));Assert.True(resetBounds.Top>plusBounds.Top);
        plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal((1.5d,7.5d),(edit.Timeline.ViewStart,edit.Timeline.ViewEnd));
        Assert.True(minus.IsEnabled&&fit.IsEnabled);
        double pointer=edit.Timeline.XToTime(200,400);
        Assert.True(edit.Timeline.Wheel(System.Windows.Input.ModifierKeys.Control,120,200,400));
        Assert.Equal(pointer,edit.Timeline.XToTime(200,400),8);
        Assert.False(edit.Timeline.Wheel(System.Windows.Input.ModifierKeys.None,120,200,400));
        minus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.True(edit.Timeline.ViewSpan>4.8);
        fit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Equal((0d,12d),(edit.Timeline.ViewStart,edit.Timeline.ViewEnd));
        Assert.Same(selection,edit.Selection);Assert.False(edit.CanUndo);
        watch.SetMode("Advanced",edit,false);Layout(920);
        var advancedPlus=Find<Button>(watch,"PlaybackzoomIn");var advancedMinus=Find<Button>(watch,"PlaybackzoomOut");
        var advancedFit=Find<Button>(watch,"Playbackfit");
        Assert.Equal("Timeline",Find<TextBlock>(watch,"AdvancedTimelineZoomLabel").Text);
        Assert.Contains("timeline",AutomationProperties.GetName(advancedPlus),StringComparison.OrdinalIgnoreCase);
        Assert.Contains("timeline",AutomationProperties.GetName(advancedMinus),StringComparison.OrdinalIgnoreCase);
        Assert.Contains("timeline",AutomationProperties.GetName(advancedFit),StringComparison.OrdinalIgnoreCase);
        var videoZoom=(Button)watch.FindName("ResolutionBadge");
        watch.Present("640x360",12,3,true,100,false,true,"","125%",true,false,false);
        Assert.Equal("Reset video zoom",AutomationProperties.GetName(videoZoom));
        advancedPlus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.True(edit.Timeline.Zoomed);
        Assert.Equal(Visibility.Visible,videoZoom.Visibility);
        videoZoom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Equal("resetViewport",commands.Last());
        Assert.True(edit.Timeline.Zoomed);
        advancedMinus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        advancedPlus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        advancedFit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.False(edit.Timeline.Zoomed);
        Assert.Same(selection,edit.Selection);Assert.False(edit.CanUndo);
        Assert.Equal(new[]{"zoomIn","resetViewport","zoomOut","zoomIn","fit"},commands);
    });

    [Fact]
    public Task AC_Q03_Actual_mode_selector_is_the_single_editor_switch_control()=>OnSta(()=>
    {
        var selector=new ModeSelector();var watch=new WatchView();
        using var edit=new NativeEditView(new EditSourceInfo(12,640,360,[]),
            new EditSelection([new(0,12)],null,[],"mp4","high",null),null!,"fixture",default);
        var host=new Grid();host.Children.Add(watch);host.Children.Add(selector);
        var chosen=new List<string>();
        selector.Requested+=m=>{chosen.Add(m);selector.Select(m,false);watch.SetMode(m,m=="Watch"?null:edit,false);};
        selector.Select("Quick Edit",false);watch.SetMode("Quick Edit",edit,false);
        host.Measure(new Size(1200,800));host.Arrange(new Rect(0,0,1200,800));host.UpdateLayout();
        var advanced=Find<Button>(selector,"ModeAdvanced");var quick=Find<Button>(selector,"ModeQuickEdit");
        Assert.Equal("Advanced",AutomationProperties.GetName(advanced));
        Assert.Equal("Current workspace",AutomationProperties.GetItemStatus(quick));
        Assert.DoesNotContain(Descendants<Button>(edit.QuickFooter),b=>AutomationProperties.GetName(b).Contains("Advanced",StringComparison.OrdinalIgnoreCase));
        advanced.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Current workspace",AutomationProperties.GetItemStatus(advanced));
        quick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Find<Button>(selector,"ModeWatch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(new[]{"Advanced","Quick Edit","Watch"},chosen);
        Assert.Equal("Current workspace",AutomationProperties.GetItemStatus(Find<Button>(selector,"ModeWatch")));
    });

    [Fact]
    public Task FINISH_memory_Real_editor_mode_cycles_release_waveform_geometry_and_visual_roots()=>OnSta(()=>
    {
        var info=new EditSourceInfo(12,640,360,[new(1,"Mic",1),new(2,"Desktop",2)]);
        var original=new EditSelection([new(0,12)],null,[new(1,1),new(2,1)],"mp4","high",null);
        var samples=new List<object>();
        void Sample(string stage,int retained)=>samples.Add(new{stage,retainedWaveformValues=retained,
            managedBytes=GC.GetTotalMemory(false),process=ProcessMemorySample.Capture()});
        Sample("before",0);
        for(int i=0;i<8;i++)
        {
            using var edit=new NativeEditView(info,original,null!,"memory-fixture",default);
            var watch=new WatchView();
            void Layout(){watch.Measure(new Size(1200,720));watch.Arrange(new Rect(0,0,1200,720));watch.UpdateLayout();}
            watch.SetMode("Watch",null,false);Layout();
            watch.SetMode("Quick Edit",edit,false);Layout();
            watch.SetMode("Advanced",edit,false);Layout();
            var lane=Find<NativeWaveformLane>(edit.AdvancedTimeline,"StemLane0");
            lane.SetPeaks(Enumerable.Range(0,768).Select(n=>(float)(n%40)/40).ToArray());
            var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(1200,720,96,96,PixelFormats.Pbgra32);
            lane.Measure(new Size(900,48));lane.Arrange(new Rect(0,0,900,48));lane.UpdateLayout();bitmap.Render(lane);
            Assert.True(lane.RetainedPeakAndBufferCount>768);
            if(i==0)Sample("first-render",lane.RetainedPeakAndBufferCount);
            watch.SetMode("Quick Edit",edit,false);Layout();
            watch.ReleaseMediaSession();edit.Dispose();
            Assert.Equal(0,lane.RetainedPeakAndBufferCount);
            Assert.Null(edit.QuickLead.Content);
            Assert.Null(watch.EditSlot.Content);Assert.Null(watch.TransportHost.Content);Assert.Null(watch.SideHost.Content);
            if(i==7)Sample("last-release",lane.RetainedPeakAndBufferCount);
        }
        Sample("after",0);
        File.WriteAllText(Path.Combine(Path.GetTempPath(),"muninn-finish-editor-memory.json"),
            System.Text.Json.JsonSerializer.Serialize(samples,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
    });
}
