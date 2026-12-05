using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.Media;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

/// <summary>Detached timeline gestures without a mounted window or physical input.</summary>
public sealed class V22TimelineContractTests
{
    [Theory]
    [InlineData("Quick", 1, 240, false)]
    [InlineData("Quick", 10, 600, true)]
    [InlineData("Advanced", 4, 1200, true)]
    [InlineData("Advanced", 5, 600, true)]
    [InlineData("Advanced", 64, 600, false)]
    public Task Wpf_draws_original_selected_brackets_and_inactive_paired_outlines(
        string mode, int count, double width, bool light) => OnSta(() =>
    {
        var parts = EditorParts.FromLegacy(Enumerable.Repeat(new MediaRange(2, 6), count).ToArray(), null)
            .Select(count - 1);
        var info = new EditSourceInfo(12, 640, 360, [new(1, "Game", 1)]);
        using var edit = new NativeEditView(info,
            parts.Project(new EditSelection(parts.Ranges, null, [], "mp4", "high", null)), null!, "fixture", default);
        var surface = mode == "Quick" ? edit.QuickFooter : edit.AdvancedTimeline;
        var foreground = light ? Brushes.Black : Brushes.White;
        var raised = light ? Brushes.WhiteSmoke : Brushes.Black;
        surface.Resources["Fg1"] = foreground;
        surface.Resources["Raised"] = raised;
        surface.Measure(new Size(width, 380));
        surface.Arrange(new Rect(0, 0, width, 380));
        surface.UpdateLayout();
        var ruler = Descendants<NativeTimeline>(surface).Single();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), 380, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);

        double left = edit.Timeline.TimeToX(2, ruler.ActualWidth), right = edit.Timeline.TimeToX(6, ruler.ActualWidth);
        var drawing = VisualTreeHelper.GetDrawing(ruler);
        Assert.NotNull(drawing);
        var rectangles = drawing.Children.OfType<GeometryDrawing>()
            .Where(item => item.Geometry is RectangleGeometry).ToArray();
        for (int i = 0; i < count; i++)
        {
            bool active = i == count - 1;
            var strip = NativeTimeline.IndicatorRect(i, left, right, ruler.ActualWidth, active, count);
            var color = EditorPalette.Range(parts.Parts[i].Color, ruler);
            Assert.Equal(left+1,strip.Left);
            Assert.Equal(right-1,strip.Right,8);
            Assert.Equal(3+i*NativeTimeline.IndicatorPitch(count),strip.Top);
            if(count<=5)Assert.Equal(active?5:4,strip.Height);
            else Assert.InRange(strip.Height,1.499,4);
            CheckRectangle(strip, color);
            foreach (double x in new[] { left, right - 5 })
            {
                var handle = new Rect(x, strip.Y, 5, strip.Height);
                CheckRectangle(handle, raised);
                if(active)
                {
                    double stroke=Math.Min(1,handle.Height/3);
                    double spine=x==left?handle.Left:handle.Right-stroke;
                    CheckRectangle(new Rect(spine,handle.Top,stroke,handle.Height),foreground);
                    CheckRectangle(new Rect(handle.Left,handle.Top,handle.Width,stroke),foreground);
                    CheckRectangle(new Rect(handle.Left,handle.Bottom-stroke,handle.Width,stroke),foreground);
                }
                bool HasOutline(GeometryDrawing item) => item.Pen?.Brush is SolidColorBrush pen &&
                    color is SolidColorBrush ink && pen.Color == ink.Color &&
                    Math.Abs(item.Bounds.Left - handle.Left) < .001 &&
                    Math.Abs(item.Bounds.Right - handle.Right) < .001 &&
                    Math.Abs(item.Bounds.Top - handle.Top) < .001 &&
                    Math.Abs(item.Bounds.Bottom - handle.Bottom) < .001;
                if (active) Assert.DoesNotContain(rectangles, HasOutline);
                else Assert.Single(rectangles, HasOutline);
            }
        }
        // Fractional legacy row pitches can differ by a few ULPs when a
        // bracket derives its height from bottom-top rather than Height.
        void CheckRectangle(Rect rect, Brush color) => Assert.Contains(rectangles, item =>
            ((RectangleGeometry)item.Geometry).Rect is var actual &&
            Math.Abs(actual.X-rect.X)<.0001 && Math.Abs(actual.Y-rect.Y)<.0001 &&
            Math.Abs(actual.Width-rect.Width)<.0001 && Math.Abs(actual.Height-rect.Height)<.0001 &&
            item.Pen == null && item.Brush is SolidColorBrush fill && color is SolidColorBrush ink && fill.Color == ink.Color);

        // Original full-height 3-DIP spine and 9-DIP inward tabs; inactive
        // parts have a visible thin paired outline with shorter tabs.
        var selectedInk=EditorPalette.Range(parts.Selected.Color,ruler);
        CheckRectangle(new Rect(left,0,3,ruler.ActualHeight),selectedInk);
        CheckRectangle(new Rect(right-3,0,3,ruler.ActualHeight),selectedInk);
        foreach(double x in new[]{left,right-9})
        {
            CheckRectangle(new Rect(x,0,9,3),selectedInk);
            CheckRectangle(new Rect(x,ruler.ActualHeight-3,9,3),selectedInk);
        }
        if(count>1)
        {
            var muted=EditorPalette.RangeEdge(parts.Parts[0].Color,false,ruler);
            CheckRectangle(new Rect(left,0,1,ruler.ActualHeight),muted);
            CheckRectangle(new Rect(right-1,0,1,ruler.ActualHeight),muted);
            CheckRectangle(new Rect(left,0,5,1),muted);
            CheckRectangle(new Rect(right-5,ruler.ActualHeight-1,5,1),muted);
        }
        Assert.Equal(NativeTimeline.HeightForRanges(count), ruler.ActualHeight);
        if (mode == "Advanced")
        {
            var lane = Descendants<NativeWaveformLane>(surface).Single();
            Assert.Equal(ruler.ActualWidth, lane.ActualWidth, 5);
            Assert.Equal(ruler.TransformToAncestor(surface).Transform(new Point()).X,
                lane.TransformToAncestor(surface).Transform(new Point()).X, 5);
            Assert.True(lane.TransformToAncestor(surface).Transform(new Point()).Y >=
                ruler.TransformToAncestor(surface).Transform(new Point(0, ruler.ActualHeight)).Y);
        }
    });

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(64)]
    public Task New_part_cap_controls_preserve_existing_drafts_and_undo(int count) => OnSta(() =>
    {
        var parts = EditorParts.FromLegacy(Enumerable.Repeat(new MediaRange(2, 6), count).ToArray(), null);
        var info = new EditSourceInfo(12, 640, 360, [new(1, "Game", 1)]);
        using var edit = new NativeEditView(info,
            parts.Project(new EditSelection(parts.Ranges, null, [], "mp4", "high", null)), null!, "fixture", default);
        var quick = Descendants<Button>(edit.QuickFooter).Single(b => AutomationProperties.GetAutomationId(b) == "AddRange");
        var advanced = Descendants<Button>(edit.AdvancedTimeline).Single(b => AutomationProperties.GetAutomationId(b) == "AddRange");
        var ruler = new NativeTimeline(edit.Timeline);
        void Check(bool enabled)
        {
            Assert.Equal(enabled, quick.IsEnabled);
            Assert.Equal(enabled, advanced.IsEnabled);
            var add = edit.BuildRulerMenu(ruler, 3).Items.OfType<MenuItem>()
                .Single(i => AutomationProperties.GetAutomationId(i) == "RulerAddPart");
            Assert.Equal(enabled, add.IsEnabled);
            if (!enabled) Assert.Equal(EditorParts.AddLimitMessage, quick.ToolTip);
        }
        Check(count < 10);
        var before = edit.Parts.Parts.ToArray();
        if (count == 9)
        {
            quick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(10, edit.Parts.Parts.Length);
            Assert.Equal(before, edit.Parts.Parts.Take(9));
            Check(false);
            edit.Undo();
            Assert.Equal(before, edit.Parts.Parts);
            Check(true);
        }
        else
        {
            edit.AddRangeAt(3);
            Assert.Equal(before, edit.Parts.Parts);
            Assert.False(edit.CanUndo);
            var remove = Descendants<Button>(edit.AdvancedTimeline).Single(b => AutomationProperties.GetAutomationId(b) == "RemoveSelectedPart");
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(count - 1, edit.Parts.Parts.Length);
            Check(count == 10);
            edit.Undo();
            Assert.Equal(before, edit.Parts.Parts);
            Check(false);
        }
    });

    [Fact]
    public Task Disjoint_strips_share_a_lane_and_trim_the_correct_part()=>OnSta(() =>
    {
        var parts=EditorParts.FromLegacy([new(1,4),new(2,5),new(1,4),new(7,9),new(9,11)],null);
        Assert.Equal(new[]{0,1,2,0,0},NativeTimeline.IndicatorRows(parts.Ranges));
        var model=new TimelineModel();model.SetDuration(12);model.SetParts(parts);model.Snap=false;
        var ruler=new NativeTimeline(model);const double width=600;
        var original=parts.Parts.ToArray();
        ruler.Selected+=i=>{parts=parts.Select(i);model.SetParts(parts);};
        ruler.Commit+=ranges=>{parts=parts.WithRanges(ranges);model.SetParts(parts);};
        double y=NativeTimeline.IndicatorRect(0,350,450,width,false,3).Top+1;
        Assert.Equal(0,ruler.IndicatorAt(new Point(125,y),width));
        Assert.Equal(3,ruler.IndicatorAt(new Point(400,y),width));
        Assert.Equal(4,ruler.IndicatorAt(new Point(500,y),width));
        Assert.Equal(-1,ruler.IndicatorAt(new Point(300,y),width));
        Assert.True(ruler.BeginPointerGesture(new Point(400,y),width,ModifierKeys.None));
        Assert.False(ruler.Gesturing);
        Assert.Equal(original[3].Id,parts.SelectedId);
        Assert.True(ruler.BeginPointerGesture(new Point(352,y),width,ModifierKeys.None));
        ruler.UpdatePointerGesture(new Point(377,y),width);ruler.FlushGesture();
        Assert.Equal(original[3] with {Range=new(7.5,9)},parts.Parts[3]);
        Assert.Equal(original.Take(3),parts.Parts.Take(3));
        Assert.Equal(original[4],parts.Parts[4]);
        Assert.Equal(44,ruler.Height);
        var legacy=Enumerable.Range(0,64).Select(i=>new MediaRange(i*2,i*2+1)).ToArray();
        Assert.All(NativeTimeline.IndicatorRows(legacy),row=>Assert.Equal(0,row));
        Assert.Equal(44,NativeTimeline.HeightForParts(legacy));
    });

    [Theory]
    [InlineData(0,"Quick")]
    [InlineData(1,"Advanced")]
    [InlineData(2,"Advanced")]
    public Task B09_B11_120_step_live_brackets_and_lane_connections_commit_once_and_cancel(int edge,string mode)=>OnSta(()=>
    {
        var parts=EditorParts.FromLegacy([new(1,5),new(3,8),new(9,11)],null).Select(1);
        var info=new EditSourceInfo(12,640,360,[new(1,"Game",2),new(2,"Mic",1)]);
        using var edit=new NativeEditView(info,parts.Project(new EditSelection(parts.Ranges,null,[new(1,1),new(2,1)],"mp4","high",null)),null!,"fixture",default);
        var model=edit.Timeline;model.Snap=false;
        model.SetView(1,11.5);
        var quick=edit.QuickFooter;var advanced=edit.AdvancedTimeline;
        const int width=1000,height=420;
        void Layout(FrameworkElement surface){surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();}
        Layout(quick);Layout(advanced);
        var q=Descendants<NativeTimeline>(quick).Single();
        var a=Descendants<NativeTimeline>(advanced).Single();
        var ruler=mode=="Quick"?q:a;
        var lanes=Descendants<NativeWaveformLane>(advanced).ToArray();
        Assert.Equal(2,lanes.Length);
        foreach(var lane in lanes)lane.SetPeaks(Enumerable.Repeat(.5f,128).ToArray());
        // No file is opened: this detached lane is purely an added-sound
        // geometry fixture sharing the production timeline model.
        using var added=new NativeExternalSoundLane(model,2);
        added.SetSound(new EditorSound(new MediaSource(System.IO.Path.Combine(System.IO.Path.GetTempPath(),"detached.wav"),default),0,12,1,0,10,1));
        added.Measure(new Size(a.ActualWidth,54));added.Arrange(new Rect(0,0,a.ActualWidth,54));added.UpdateLayout();
        var qb=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        var ab=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        var sb=new RenderTargetBitmap(width,54,96,96,PixelFormats.Pbgra32);
        void Render(){quick.UpdateLayout();advanced.UpdateLayout();added.UpdateLayout();qb.Render(quick);ab.Render(advanced);sb.Render(added);}
        static GeometryDrawing[] Drawings(FrameworkElement el)=>VisualTreeHelper.GetDrawing(el).Children.OfType<GeometryDrawing>().ToArray();
        static bool Filled(GeometryDrawing item,Rect rect,Brush brush)=>item.Geometry is RectangleGeometry geometry&&
            Math.Abs(geometry.Rect.X-rect.X)<.0001&&Math.Abs(geometry.Rect.Y-rect.Y)<.0001&&
            Math.Abs(geometry.Rect.Width-rect.Width)<.0001&&Math.Abs(geometry.Rect.Height-rect.Height)<.0001&&
            item.Pen==null&&item.Brush is SolidColorBrush b&&brush is SolidColorBrush expected&&b.Color==expected.Color;
        void CheckRange(MediaRange expected)
        {
            foreach(var item in new[]{q,a})
            {
                double x=model.TimeToX(expected.Start,item.ActualWidth),y=model.TimeToX(expected.End,item.ActualWidth),h=item.ActualHeight;
                var ink=EditorPalette.Range(parts.Selected.Color,item);var drawing=Drawings(item);
                Assert.Contains(drawing,d=>Filled(d,new Rect(x,0,3,h),ink));
                Assert.Contains(drawing,d=>Filled(d,new Rect(y-3,0,3,h),ink));
                // Exactly the moving pair, not stale connectors left behind.
                Assert.Equal(2,drawing.Count(d=>d.Geometry is RectangleGeometry g&&
                    Math.Abs(g.Rect.Width-3)<.0001&&Math.Abs(g.Rect.Height-h)<.0001&&
                    Filled(d,g.Rect,ink)));
                Assert.Contains(drawing,d=>Filled(d,new Rect(x,h-3,9,3),ink));
                Assert.Contains(drawing,d=>Filled(d,new Rect(y-9,0,9,3),ink));
                // Repack the actual working overlaps during the held drag.
                var rows=NativeTimeline.IndicatorRows(model.VisualRanges);
                int count=rows.Max()+1;
                var strip=NativeTimeline.IndicatorRect(rows[1],x,y,item.ActualWidth,true,count);
                Assert.Contains(drawing,d=>Filled(d,strip,ink));
                Assert.Equal(NativeTimeline.HeightForParts(model.VisualRanges),item.ActualHeight);
            }
            foreach(var lane in lanes.Cast<FrameworkElement>().Append(added))
            {
                double x=model.TimeToX(expected.Start,lane.ActualWidth),y=model.TimeToX(expected.End,lane.ActualWidth);
                var ink=EditorPalette.Range(parts.Selected.Color,lane);
                var drawings=Drawings(lane);
                Assert.Contains(drawings,d=>Filled(d,new Rect(x,0,2,lane.ActualHeight),ink));
                Assert.Contains(drawings,d=>Filled(d,new Rect(y-2,0,2,lane.ActualHeight),ink));
                Assert.Equal(2,drawings.Count(d=>d.Geometry is RectangleGeometry g&&
                    Math.Abs(g.Rect.Width-2)<.0001&&Math.Abs(g.Rect.Height-lane.ActualHeight)<.0001&&
                    Filled(d,g.Rect,ink)));
            }
        }
        var original=edit.Selection;
        int changes=0,history=0,scope=0,finalSeeks=0,intermediateSeeks=0;
        edit.Changed+=()=>changes++;edit.HistoryChanged+=()=>history++;edit.RangeSelectionChanged+=()=>scope++;
        edit.Scrub+=(t,final)=>{if(final)finalSeeks++;else intermediateSeeks++;};
        Render();CheckRange(parts.Selected.Range);
        var wave=Drawings(lanes[0]).Single(d=>d.Geometry is StreamGeometry).Geometry;
        var range=parts.Selected.Range;
        double t=edge==0?range.Start:edge==1?range.End:(range.Start+range.End)/2;
        double w=ruler.ActualWidth;
        var start=new Point(model.TimeToX(t,w),25);
        Assert.True(ruler.BeginPointerGesture(start,w,edge==2?ModifierKeys.Shift:ModifierKeys.None));
        for(int i=1;i<=120;i++)
        {
            double delta=i*.01;
            var target=new Point(start.X+delta/model.ViewSpan*w,start.Y);
            ruler.UpdatePointerGesture(target,w);
            Render();
            var expected=edge==0?range with{Start=range.Start+delta}:edge==1?range with{End=range.End+delta}:new MediaRange(range.Start+delta,range.End+delta);
            CheckRange(expected);
            Assert.Same(wave,Drawings(lanes[0]).Single(d=>d.Geometry is StreamGeometry).Geometry);
            Assert.Same(original,edit.Selection);Assert.Equal(parts.Ranges,model.Ranges);
            Assert.False(edit.CanUndo);Assert.Equal(0,changes);Assert.Equal(0,history);Assert.Equal(0,scope);Assert.Equal(0,finalSeeks);
        }
        Assert.Equal(edge==2?120:121,intermediateSeeks);
        var working=model.VisualRanges.ToArray();
        ruler.FlushGesture();
        Assert.Equal(1,changes);Assert.Equal(1,history);Assert.Equal(1,scope);Assert.Equal(1,finalSeeks);
        Assert.Equal(working,edit.Selection.Ranges);Assert.Same(model.Ranges,model.VisualRanges);
        Assert.Equal(parts.Parts[0],edit.Parts.Parts[0]);Assert.Equal(parts.Parts[2],edit.Parts.Parts[2]);
        Assert.Equal(parts.Selected.Id,edit.Parts.Selected.Id);Assert.True(edit.CanUndo);
        ruler.FlushGesture();Assert.Equal(1,changes);Assert.Equal(1,finalSeeks);
        edit.Undo();Assert.Equal(parts.Parts,edit.Parts.Parts);Assert.False(edit.CanUndo);
        edit.Redo();Assert.Equal(working,edit.Selection.Ranges);
        edit.Undo();Render();CheckRange(range);
        changes=history=scope=finalSeeks=0;
        model.SetPosition(6);
        Assert.True(ruler.BeginPointerGesture(start,w,edge==2?ModifierKeys.Shift:ModifierKeys.None));
        ruler.UpdatePointerGesture(new Point(start.X+.6/model.ViewSpan*w,start.Y),w);
        Render();Assert.NotEqual(range,model.VisualRanges[1]);
        ruler.CancelGesture();Render();CheckRange(range);
        Assert.Same(model.Ranges,model.VisualRanges);Assert.Equal(parts.Parts,edit.Parts.Parts);
        Assert.Equal(0,changes);Assert.Equal(0,history);Assert.Equal(0,scope);Assert.False(edit.CanUndo);
        Assert.Equal(6,model.Position);Assert.Equal(1,finalSeeks);
    });

    [Theory]
    [InlineData("Quick", false)]
    [InlineData("Advanced", false)]
    [InlineData("Quick", true)]
    [InlineData("Advanced", true)]
    public Task Held_trim_reflows_both_rendered_part_strips_when_overlap_starts_and_ends(string mode,bool initiallyOverlapping)=>OnSta(()=>
    {
        // Reproduce the actual reported case: two differently coloured parts,
        // crossing from separated to overlapping and back without mouse-up.
        var parts=EditorParts.FromLegacy([new(1,4),new(initiallyOverlapping?3:5,8)],null).Select(1);
        var info=new EditSourceInfo(12,640,360,[new(1,"Game",1)]);
        using var edit=new NativeEditView(info,parts.Project(new EditSelection(parts.Ranges,null,[],"mp4","high",null)),null!,"fixture",default);
        var model=edit.Timeline;model.Snap=false;
        var quick=edit.QuickFooter;var advanced=edit.AdvancedTimeline;
        var q=Descendants<NativeTimeline>(quick).Single();var a=Descendants<NativeTimeline>(advanced).Single();
        var ruler=mode=="Quick"?q:a;
        void RenderAndCheck(bool stacked)
        {
            foreach(var surface in new[]{quick,advanced})
            {
                surface.Measure(new Size(1000,420));surface.Arrange(new Rect(0,0,1000,420));surface.UpdateLayout();
                new RenderTargetBitmap(1000,420,96,96,PixelFormats.Pbgra32).Render(surface);
            }
            foreach(var item in new[]{q,a})
            {
                var drawings=VisualTreeHelper.GetDrawing(item).Children.OfType<GeometryDrawing>().ToArray();
                for(int i=0;i<2;i++)
                {
                    var range=model.VisualRanges[i];var ink=Assert.IsType<SolidColorBrush>(EditorPalette.Range(parts.Parts[i].Color,item));
                    double x=model.TimeToX(range.Start,item.ActualWidth)+1,y=model.TimeToX(range.End,item.ActualWidth)-1;
                    double expectedY= i==1&&stacked?8:3;double wrongY=expectedY==3?8:3;
                    bool At(GeometryDrawing d,double row)=>d.Pen==null&&d.Brush is SolidColorBrush b&&b.Color==ink.Color&&d.Geometry is RectangleGeometry g&&Math.Abs(g.Rect.X-x)<.001&&Math.Abs(g.Rect.Y-row)<.001&&Math.Abs(g.Rect.Width-(y-x))<.001&&Math.Abs(g.Rect.Height-(i==1?5:4))<.001;
                    Assert.Contains(drawings,d=>At(d,expectedY));
                    Assert.DoesNotContain(drawings,d=>At(d,wrongY));
                }
                Assert.Equal(44,item.ActualHeight);
            }
        }
        int commits=0;edit.Changed+=()=>commits++;
        RenderAndCheck(initiallyOverlapping);
        double width=ruler.ActualWidth;var start=new Point(model.TimeToX(parts.Selected.Range.Start,width),25);
        Assert.True(ruler.BeginPointerGesture(start,width,ModifierKeys.None));
        foreach(double seconds in new[]{3d,4d,5d,3.5d,4.5d,2.5d,5.5d})
        {
            ruler.UpdatePointerGesture(new Point(model.TimeToX(seconds,width),start.Y),width);
            Assert.True(ruler.Gesturing);Assert.Equal(seconds,model.VisualRanges[1].Start,7);
            Assert.Equal(parts.Ranges,edit.Selection.Ranges);Assert.Equal(0,commits);Assert.False(edit.CanUndo);
            RenderAndCheck(seconds<4);
        }
        ruler.CancelGesture();RenderAndCheck(initiallyOverlapping);
        Assert.False(ruler.Gesturing);Assert.Equal(parts.Ranges,model.Ranges);Assert.Equal(0,commits);
        Assert.True(ruler.BeginPointerGesture(start,width,ModifierKeys.None));
        double final=initiallyOverlapping?5:3;
        ruler.UpdatePointerGesture(new Point(model.TimeToX(final,width),start.Y),width);
        RenderAndCheck(final<4);
        ruler.FlushGesture();RenderAndCheck(final<4);
        Assert.Equal(1,commits);Assert.Equal(final,edit.Selection.Ranges[1].Start,7);Assert.True(edit.CanUndo);
        edit.Undo();RenderAndCheck(initiallyOverlapping);
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    [Fact]
    public Task Advanced_splitter_preserves_requested_height_and_makes_room_for_restored_legacy_rows() => OnSta(() =>
    {
        var parts = EditorParts.FromLegacy(Enumerable.Repeat(new MediaRange(2, 6), 64).ToArray(), null);
        var info = new EditSourceInfo(12, 640, 360, [new(1, "Game", 1)]);
        using var edit = new NativeEditView(info,
            parts.Project(new EditSelection(parts.Ranges, null, [], "mp4", "high", null)), null!, "fixture", default);
        var watch = new WatchView();
        watch.SetMode("Advanced", edit);
        edit.Changed += () => watch.SetMarkers(edit.Selection.Ranges, edit.Parts);
        void Layout()
        {
            watch.Measure(new Size(900, 720));
            watch.Arrange(new Rect(0, 0, 900, 720));
            watch.UpdateLayout();
        }
        Layout();
        watch.BeginTimelineDrag();
        watch.MoveTimelineDrag(500);
        watch.FinishTimelineDrag();
        Layout();
        var ruler = Descendants<NativeTimeline>(edit.AdvancedTimeline).Single();
        var lane = Descendants<NativeWaveformLane>(edit.AdvancedTimeline).Single();
        Assert.InRange(Math.Abs(NativeTimeline.HeightForRanges(64) - ruler.ActualHeight), 0, 1);
        Assert.True(edit.AdvancedTimeline.ActualHeight > ruler.ActualHeight);
        Assert.True(lane.TransformToAncestor(edit.AdvancedTimeline).Transform(new Point()).Y + lane.ActualHeight
            <= edit.AdvancedTimeline.ActualHeight);
        double before = edit.AdvancedTimeline.ActualHeight;
        var remove=Descendants<Button>(edit.AdvancedTimeline)
            .Single(button=>AutomationProperties.GetAutomationId(button)=="RemoveSelectedPart");
        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout();
        Assert.InRange(Math.Abs(NativeTimeline.HeightForRanges(63) - ruler.ActualHeight), 0, 1);
        Assert.InRange(Math.Abs(edit.AdvancedTimeline.ActualHeight - before), 0, 1);
        watch.BeginTimelineDrag();
        watch.MoveTimelineDrag(500);
        watch.FinishTimelineDrag();
        Layout();
        Assert.True(edit.AdvancedTimeline.ActualHeight < before);
        edit.Undo();
        Layout();
        Assert.InRange(Math.Abs(NativeTimeline.HeightForRanges(64) - ruler.ActualHeight), 0, 1);
        Assert.InRange(Math.Abs(edit.AdvancedTimeline.ActualHeight - before), 0, 1);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public Task Both_handles_remain_targetable_for_a_subpixel_range(int edge) => OnSta(() =>
    {
        const double width = 200;
        var model = new TimelineModel();
        model.SetDuration(100);
        model.SetParts(EditorParts.FromLegacy([new(49, 49.1), new(49, 49.1)], null));
        model.Snap = false;
        var ruler = new NativeTimeline(model);
        MediaRange[]? result = null;
        ruler.Commit += ranges => result = ranges;
        var strip = NativeTimeline.IndicatorRect(1, 98, 98.2, width, false, 2);
        var point = new Point(edge == 0 ? 95 : 101, strip.Top + strip.Height / 2);
        Assert.True(ruler.BeginPointerGesture(point, width, ModifierKeys.None));
        Assert.Equal(1, model.Selected);
        ruler.UpdatePointerGesture(new Point(point.X + (edge == 0 ? -4 : 4), point.Y), width);
        ruler.FlushGesture();
        Assert.NotNull(result);
        Assert.Equal(new MediaRange(49, 49.1), result[0]);
        Assert.Equal(edge == 0 ? new MediaRange(47, 49.1) : new MediaRange(49, 51.1), result[1]);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public Task Inactive_overlap_handle_trims_its_own_boundary(int edge) => OnSta(() =>
    {
        var parts = EditorParts.FromLegacy([new(1, 8), new(1, 8)], null);
        var model = new TimelineModel();
        const double width = 600;
        model.SetDuration(12);
        model.SetParts(parts);
        model.Snap = false;
        var ruler = new NativeTimeline(model);
        ruler.Selected += index => { parts = parts.Select(index); model.SetParts(parts); };
        int commits = 0;
        ruler.Commit += ranges => { commits++; parts = parts.WithRanges(ranges); model.SetParts(parts); };
        var before = parts.Parts.ToArray();
        var rect = NativeTimeline.IndicatorRect(1, 50, 400, width, false, 2);
        var point = new Point(edge == 0 ? rect.Left + 2 : rect.Right - 2, rect.Top + rect.Height / 2);
        Assert.True(ruler.BeginPointerGesture(point, width, ModifierKeys.None));
        Assert.True(ruler.Gesturing);
        Assert.Equal(before[1].Id, parts.SelectedId);
        ruler.UpdatePointerGesture(point, width);
        ruler.FlushGesture();
        Assert.Equal(0, commits);
        Assert.Equal(before, parts.Parts.ToArray());

        Assert.True(ruler.BeginPointerGesture(point, width, ModifierKeys.None));
        ruler.UpdatePointerGesture(new Point(point.X + 50, point.Y), width);
        ruler.FlushGesture();
        Assert.Equal(1, commits);
        Assert.Equal(before[0], parts.Parts[0]);
        Assert.Equal(before[1] with { Range = edge == 0 ? new(2, 8) : new(1, 9) }, parts.Parts[1]);
    });

    [Theory]
    [InlineData(240)]
    [InlineData(600)]
    [InlineData(1200)]
    public Task Overlapping_identical_strips_select_by_lane_and_zoomed_trim_keeps_part_identity(double width) => OnSta(() =>
    {
        var parts = EditorParts.FromLegacy([new(1, 8), new(3, 7), new(3, 7)], null);
        var model = new TimelineModel();
        model.SetDuration(12);
        model.SetParts(parts);
        model.SetView(2, 10);
        model.Snap = false;
        var ruler = new NativeTimeline(model);
        int commits = 0;
        ruler.Selected += index => { parts = parts.Select(index); model.SetParts(parts); };
        ruler.Commit += ranges => { commits++; parts = parts.WithRanges(ranges); model.SetParts(parts); };
        var original = parts.Parts.ToArray();
        var rect = NativeTimeline.IndicatorRect(2, model.TimeToX(3, width), model.TimeToX(7, width),
            width, false, parts.Parts.Length);
        var middle = new Point(model.TimeToX(5, width), rect.Top + rect.Height / 2);
        Assert.Equal(2, ruler.IndicatorAt(middle, width));
        Assert.True(ruler.BeginPointerGesture(middle, width, ModifierKeys.None));
        Assert.False(ruler.Gesturing);
        Assert.Equal(original[2].Id, parts.SelectedId);
        Assert.Equal(2, model.RangeAt(5));
        Assert.Equal(0, commits);
        // The original ruler body remains a selected-edge hit target.
        var edge = new Point(model.TimeToX(7, width), 25);
        Assert.True(ruler.BeginPointerGesture(edge, width, ModifierKeys.None));
        ruler.UpdatePointerGesture(new Point(model.TimeToX(8, width), 25), width);
        ruler.FlushGesture();
        Assert.Equal(1, commits);
        Assert.Equal(new MediaRange(3, 8), parts.Selected.Range);
        Assert.Equal(original[0], parts.Parts[0]);
        Assert.Equal(original[1], parts.Parts[1]);
        Assert.Equal(original[2].Id, parts.Selected.Id);
        Assert.Equal(original[2].Color, parts.Selected.Color);
        var beforeCancel = parts;
        var start = new Point(model.TimeToX(3, width), 25);
        Assert.True(ruler.BeginPointerGesture(start, width, ModifierKeys.None));
        ruler.UpdatePointerGesture(new Point(model.TimeToX(4, width), 25), width);
        ruler.CancelGesture();
        Assert.Equal(beforeCancel, parts);
        Assert.Equal(1, commits);
    });

    private static Task OnSta(Action action)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); result.SetResult(); }
            catch (Exception ex) { result.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
}
