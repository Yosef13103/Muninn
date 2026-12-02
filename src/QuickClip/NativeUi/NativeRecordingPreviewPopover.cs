using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickClip.Recording;
using Image = System.Windows.Controls.Image;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace QuickClip.NativeUi;

/// <summary>Bounded renderer for frames supplied by the active capture graph only.
/// Never opens a camera, display or replay decoder. Clear on every non-live result.</summary>
internal sealed class NativeRecordingPreviewPanel : StackPanel
{
    private readonly Image image = new() { Stretch = Stretch.Fill, Visibility = Visibility.Collapsed };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 316 };
    private WriteableBitmap? bitmap;
    private double aspect;

    internal NativeRecordingPreviewPanel()
    {
        AutomationProperties.SetAutomationId(this, "RecordingPreviewPanel");
        AutomationProperties.SetAutomationId(image, "RecordingPreviewFrame");
        AutomationProperties.SetName(image, "Current recording frame");
        AutomationProperties.SetAutomationId(status, "RecordingPreviewStatus");
        status.SetResourceReference(TextBlock.ForegroundProperty, "Fg2");
        Children.Add(status);
        Children.Add(image);
        SizeChanged += (_, e) => { if (e.WidthChanged && aspect > 0) FitFrame(); };
    }

    private void FitFrame()
    {
        // The body may gain a vertical scrollbar in a short window. Fit the
        // complete source into the remaining width without changing its aspect.
        double available = Math.Min(316, ActualWidth > 0 ? ActualWidth : 316);
        double height = Math.Min(316, available / aspect);
        image.Width = height * aspect;
        image.Height = height;
        image.Clip = new RectangleGeometry(new Rect(0, 0, image.Width, image.Height), 8, 8);
    }

    internal void Display(RecordingPreviewFrame frame, byte[] pixels, bool admission = false)
    {
        if (frame.Status != RecordingPreviewStatus.Live || frame.Width is < 1 or > 320 ||
            frame.Height is < 1 or > 320 || !double.IsFinite(frame.Aspect) || frame.Aspect <= 0 ||
            pixels.Length < frame.Width * frame.Height * 4)
        {
            Clear();
            status.Visibility=Visibility.Visible;
            status.Text = frame.Status switch
            {
                RecordingPreviewStatus.Busy => admission ? "Recording is busy. Close and reopen to try again." : "Recording is busy. Waiting for a frame…",
                RecordingPreviewStatus.Waiting => "Waiting for a current frame…",
                RecordingPreviewStatus.Unsupported => "Live preview is unavailable for this capture configuration.",
                RecordingPreviewStatus.Ended => "The recording source ended or changed. Reopen to preview the current source.",
                _ => "No valid preview frame."
            };
            return;
        }
        if (bitmap == null || bitmap.PixelWidth != frame.Width || bitmap.PixelHeight != frame.Height)
        {
            Clear();
            bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null);
        }
        bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), pixels, frame.Width * 4, 0);
        aspect = frame.Aspect;
        FitFrame();
        image.Source = bitmap;
        image.Visibility = Visibility.Visible;
        status.Text = "Live recording preview";
        status.Visibility=Visibility.Collapsed;
    }

    internal void ShowPaused()
    {
        Clear();status.Text="Preview paused while Muninn is inactive.";status.Visibility=Visibility.Visible;
    }

    internal void ShowNoReadySource()
    {
        Clear();
        status.Text = "Recording source is not ready. Close and reopen to preview it.";
        status.Visibility = Visibility.Visible;
    }

    internal void Clear()
    {
        aspect = 0;
        image.Source = null;
        image.Visibility = Visibility.Collapsed;
        if (bitmap != null)
        {
            // Erase the previous managed display buffer before dropping it.
            var zero = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.WritePixels(new Int32Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight), zero, bitmap.PixelWidth * 4, 0);
            bitmap = null;
        }
    }
}

/// <summary>Owns the popup, visible-only sampling timer and one recorder lease.
/// Unpinned outside clicks close; pinned in-app clicks preserve the lease. Privacy loss releases it.</summary>
internal sealed class NativeRecordingPreviewPopover : IDisposable
{
    private readonly Window owner;
    private readonly NativeCaptureStatus anchor;
    private readonly RecordingPreviewController controller;
    private readonly Func<bool> stillCurrent;
    private readonly Func<bool> surfaceOpen;
    private readonly Func<long?>? readEpoch;
    private long? admittedEpoch;
    private bool epochBound;
    private readonly Popup popup;
    private readonly Border content, bridge;
    private readonly NativeRecordingPreviewPanel panel = new();
    private readonly ToggleButton pin = new() { Width=26,Height=26,MinWidth=0,MinHeight=0,Padding=new Thickness(4) };
    private readonly Func<ReplayPopoverSnapshot>? readStatus;
    private readonly ReplayPopoverBody chrome;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer contextTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer leaveTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
    private byte[]? pixels;
    private bool disposed;
    private readonly bool showFrames;
    private readonly Func<Task<ManualDesktopStatus>>? readManual;
    private readonly Func<bool,Task<bool>>? requestManual;
    private readonly Button manualAction = new() { Content = "Start desktop recording", IsEnabled = false, MinHeight = 32, Margin = new Thickness(0,0,0,3) };
    private readonly TextBlock manualReason = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 316 };
    private bool readingManual, changingManual;
    private long lastManualRead;
    private int manualGeneration;
    private ManualDesktopStatus? manualStatus;

    internal NativeRecordingPreviewPopover(Window owner, NativeCaptureStatus anchor,
        RecordingPreviewController controller, Func<bool> stillCurrent, Func<bool>? surfaceOpen = null,
        bool showFrames = true, Func<Task<ManualDesktopStatus>>? readManual = null, Func<bool,Task<bool>>? requestManual = null,
        Func<ReplayPopoverSnapshot>? readStatus=null,Func<ReplayPopoverAction,Task<bool>>? command=null,Action<string>? openSettings=null,
        Func<long?>? readEpoch=null)
    {
        this.owner = owner;
        this.anchor = anchor;
        this.controller = controller;
        this.stillCurrent = stillCurrent;
        this.showFrames = showFrames;
        this.readManual = readManual;
        this.requestManual = requestManual;
        this.readStatus=readStatus;
        this.readEpoch=readEpoch;
        var body = new StackPanel();
        var header = new DockPanel { MinHeight=26 };
        AutomationProperties.SetAutomationId(pin, "PinRecordingPreview");
        AutomationProperties.SetName(pin, "Pin recording preview");
        pin.ToolTip = "Keep the preview open when clicking outside Muninn. Click Pin again to unpin; Escape closes.";
        if(owner.TryFindResource("GhostButton") is Style pinStyle)pin.Style=pinStyle;
        var pinGlyph=new VIcon("pin",16);pinGlyph.SetResourceReference(VIcon.InkProperty,"Fg2");pin.Content=pinGlyph;
        pin.Checked += (_, _) => {controller.Pin(true);pinGlyph.SetResourceReference(VIcon.InkProperty,"AccentFg");};
        pin.Unchecked += (_, _) => { controller.Pin(false);pinGlyph.SetResourceReference(VIcon.InkProperty,"Fg2"); if (popup?.IsOpen == true) { leaveTimer.Stop(); leaveTimer.Start(); } };
        var close = new Button { Content=new VIcon("x",16),Width=26,Height=26,MinWidth=0,MinHeight=0,Padding=new Thickness(4),ToolTip="Close recording popover" };
        ((VIcon)close.Content).SetResourceReference(VIcon.InkProperty,"Fg2");
        if(owner.TryFindResource("GhostButton") is Style closeStyle)close.Style=closeStyle;
        AutomationProperties.SetAutomationId(close, "CloseRecordingPreview");
        AutomationProperties.SetName(close, "Close recording popover");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        DockPanel.SetDock(pin, Dock.Right);
        header.Children.Add(pin);
        chrome=new ReplayPopoverBody(owner,body,header,panel,command,openSettings,Close);
        panel.Visibility = showFrames ? Visibility.Visible : Visibility.Collapsed;
        if (readManual != null && requestManual != null)
        {
            manualReason.Margin = new Thickness(0,8,0,6);
            manualReason.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
            AutomationProperties.SetAutomationId(manualReason,"DesktopCaptureReason");
            AutomationProperties.SetAutomationId(manualAction,"PopoverManualDesktop");
            manualAction.Click += async (_,_) => await ChangeManualAsync();
            if(owner.TryFindResource("StandardButton") is Style manualStyle)manualAction.Style=manualStyle;
            body.Children.Add(manualReason);
            body.Children.Add(manualAction);
        }
        // Keep Pin and Close reachable while the long body scrolls. The source
        // preview is still aspect-correct and the action row can wrap.
        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, CanContentScroll = false };
        AutomationProperties.SetAutomationId(scroll, "RecordingPreviewBodyScroll");
        layout.Children.Add(scroll);
        content = new Border { Child = layout, Padding = new Thickness(11), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Width=340 };
        content.SetResourceReference(Border.BackgroundProperty, "Raised");
        content.SetResourceReference(Border.BorderBrushProperty, "Line");
        AutomationProperties.SetAutomationId(content, "RecordingPreviewPopover");
        bridge = new Border { Background = Brushes.Transparent, Padding = new Thickness(0, 12, 0, 0), Child = content };
        popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, Child = bridge,
            AllowsTransparency = true, StaysOpen = true, PopupAnimation = PopupAnimation.None };
        this.surfaceOpen = surfaceOpen ?? (() => popup.IsOpen);
        popup.Closed += (_, _) => EndVisible();
        timer.Tick += (_, _) => Poll();
        contextTimer.Tick += (_, _) => CheckContext();
        leaveTimer.Tick += (_, _) =>
        {
            leaveTimer.Stop();
            if (!IsPinned && !anchor.IsMouseOver && !bridge.IsMouseOver &&
                !content.IsKeyboardFocusWithin) Close();
        };
        anchor.MouseLeave += PointerLeft;
        bridge.MouseLeave += PointerLeft;
        anchor.MouseEnter += PointerEntered;
        bridge.MouseEnter += PointerEntered;
        owner.Deactivated += OwnerDeactivated;
        owner.Activated += OwnerActivated;
        owner.LocationChanged += OwnerLocationChanged;
        owner.SizeChanged += OwnerSizeChanged;
        anchor.LayoutUpdated += AnchorLayoutUpdated;
        owner.StateChanged += OwnerStateChanged;
        owner.PreviewKeyDown += KeyDown;
        owner.PreviewMouseDown += OwnerPointerDown;
        content.PreviewKeyDown += KeyDown;
    }

    internal void Toggle()
    {
        if (disposed) return;
        if (popup.IsOpen) { Close(); return; }
        Open();
    }

    internal bool IsDisposed => disposed;
    internal bool IsPinned => controller.Pinned||pin.IsChecked==true;
    internal FrameworkElement PresentationRoot => content;
    private bool EpochMatches() => !showFrames || readEpoch == null || !epochBound || readEpoch() == admittedEpoch;
    internal void RefreshPresentation()
    {
        if(disposed)return;
        // Refreshes also arrive when the preview is pinned but deactivated, or
        // closed with a grace lease. Retire that identity, never rebind silently.
        if(!EpochMatches()){Dispose();return;}
        if(readStatus!=null)chrome.Apply(readStatus());
    }
    internal void Open()
    {
        if (disposed || popup.IsOpen || !stillCurrent() || !owner.IsActive) return;
        PrepareAdmission();
        if(disposed)return;
        UpdateAvailableHeight();
        popup.IsOpen = true;
        StartVisiblePolling();
    }

    // Same admission and DispatcherTimer paths used by a never-shown test surface.
    internal void PrepareAdmission()
    {
        if(disposed)return;
        pin.IsChecked = false;
        if(showFrames&&readEpoch!=null)
        {
            long? next=readEpoch();
            if(epochBound&&next!=admittedEpoch)controller.Invalidate();
            admittedEpoch=next;epochBound=true;
        }
        RefreshPresentation();
        if(disposed)return;
        manualGeneration++;
        manualStatus = null;
        manualRequestFeedback = null;
        manualAction.IsEnabled = false;
        manualAction.Content = "Start desktop recording";
        manualReason.Text = "Checking desktop capture availability...";
        lastManualRead = 0;
        if (!showFrames)
        {
            panel.Clear();
            pin.IsEnabled = readStatus!=null;
            return;
        }
        if(showFrames&&readEpoch!=null&&!admittedEpoch.HasValue)
        {
            panel.ShowNoReadySource();pin.IsEnabled=false;return;
        }
        var result = controller.Open();
        if(!EpochMatches()||!stillCurrent()){Dispose();return;}
        pixels = controller.Visible ? new byte[CaptureEngine.RecordingPreviewCapacity] : null;
        panel.Display(new(result), [], admission: true);
        pin.IsEnabled = controller.Visible;
    }

    internal void StartVisiblePolling()
    {
        if (!CheckContext()) return;
        if (controller.Visible)
        {
            contextTimer.Stop();
            timer.Start();
            // Open/Read are try-lock based; never acquire a new source here.
            Poll();
        }
        else
        {
            timer.Stop();
            contextTimer.Start();
        }
    }

    internal bool FramePolling => timer.IsEnabled;
    internal bool ContextPolling => contextTimer.IsEnabled;
    internal bool HasPixels => pixels != null;

    private bool CheckContext()
    {
        if (disposed) return false;
        if (!stillCurrent() || !EpochMatches()) { Dispose(); return false; }
        if (!surfaceOpen()) { Close(); return false; }
        RefreshPresentation();
        if(disposed)return false;
        if (readManual != null && !readingManual && !changingManual &&
            (lastManualRead == 0 || Environment.TickCount64-lastManualRead >= 1000)) _ = RefreshManualAsync();
        return true;
    }

    private string? manualRequestFeedback;

    private async Task RefreshManualAsync()
    {
        if (readManual == null || disposed || readingManual || changingManual) return;
        readingManual = true;
        int generation = manualGeneration;
        lastManualRead = Environment.TickCount64;
        try
        {
            var state = await readManual();
            if (disposed || generation != manualGeneration || !surfaceOpen() || !stillCurrent()) return;
            manualStatus = state;
            manualAction.Content = state.CanStop ? "Stop desktop recording" : "Start desktop recording";
            manualAction.IsEnabled = state.CanStart || state.CanStop;
            string eligibility = state.Reason ?? (state.Running ? state.ReplayReady ? "Desktop replay ready." : "Desktop replay filling." :
                "Manual capture target: " + (state.DefaultDisplayLabel ?? "authorized display"));
            manualReason.Text = manualRequestFeedback == null ? eligibility : manualRequestFeedback + " " + eligibility;
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Capture,"Could not read desktop capture status",ex);
            if (!disposed && generation == manualGeneration) { manualStatus = null; manualAction.IsEnabled = false; manualReason.Text = (manualRequestFeedback == null ? "" : manualRequestFeedback + " ") + "Desktop capture status unavailable."; }
        }
        finally { readingManual = false; }
    }

    private async Task ChangeManualAsync()
    {
        if (disposed || changingManual || requestManual == null || manualStatus is not {} state ||
            !(state.CanStart || state.CanStop) || !surfaceOpen() || !stillCurrent()) return;
        changingManual = true;
        manualRequestFeedback = null;
        manualAction.IsEnabled = false;
        int generation = manualGeneration;
        try
        {
            bool accepted = await requestManual(state.CanStart);
            if (!accepted && !disposed && generation == manualGeneration)
                manualReason.Text = manualRequestFeedback = "Request rejected. Rechecking recording permission.";
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Capture,"Desktop capture request rejected",ex);
            if (!disposed && generation == manualGeneration)
                manualReason.Text = manualRequestFeedback = "Desktop recording request failed.";
        }
        finally
        {
            changingManual = false;
            lastManualRead = 0;
            if (!disposed && generation == manualGeneration && surfaceOpen() && stillCurrent()) await RefreshManualAsync();
        }
    }

    private void Poll()
    {
        if (!CheckContext()) return;
        if (pixels == null) return;
        var frame = controller.Read(pixels);
        if(!EpochMatches()||!stillCurrent()){Dispose();return;}
        panel.Display(frame, pixels);
        chrome.Frame(frame);
        if (!controller.Visible)
        {
            timer.Stop();
            Array.Clear(pixels);
            pixels = null;
            pin.IsChecked = false;
            pin.IsEnabled = false;
            // A terminal status can stay open, but only context needs checking.
            contextTimer.Start();
        }
    }

    private void PointerLeft(object sender, MouseEventArgs e)
    {
        if (popup.IsOpen && !IsPinned) { leaveTimer.Stop(); leaveTimer.Start(); }
    }
    private void PointerEntered(object sender, MouseEventArgs e) => leaveTimer.Stop();
    internal void DismissForInAppInteraction()
    {
        if (!disposed && surfaceOpen() && !IsPinned) Close();
    }
    private void OwnerPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (!anchor.IsMouseOver && !bridge.IsMouseOver) DismissForInAppInteraction();
    }
    private void OwnerDeactivated(object? sender, EventArgs e)
    {
        if(disposed)return;
        if(!IsPinned||!stillCurrent()||!EpochMatches()){Dispose();return;}
        // Keep pinned chrome, but retain no live pixels/lease while inactive.
        pin.IsChecked=true;controller.Invalidate();timer.Stop();
        if(pixels!=null)Array.Clear(pixels);pixels=null;
        panel.ShowPaused();chrome.Frame(new(RecordingPreviewStatus.Ended));contextTimer.Start();
    }
    private void OwnerActivated(object? sender,EventArgs e)
    {
        if(disposed||!IsPinned||!showFrames||!surfaceOpen())return;
        if(!stillCurrent()||!EpochMatches()){Dispose();return;}
        if(controller.Visible||readEpoch!=null&&!admittedEpoch.HasValue)return;
        var result=controller.Open();
        if(!stillCurrent()||!EpochMatches()){Dispose();return;}
        pixels=controller.Visible?new byte[CaptureEngine.RecordingPreviewCapacity]:null;
        panel.Display(new(result),[],admission:true);
        controller.Pin(true);StartVisiblePolling();
    }
    private Point? lastAnchorPoint;
    private Size lastAnchorSize;
    private void OwnerLocationChanged(object? sender,EventArgs e)=>Reposition();
    private void OwnerSizeChanged(object sender,SizeChangedEventArgs e)=>Reposition();
    private void AnchorLayoutUpdated(object? sender,EventArgs e)=>Reposition();
    internal void ConstrainHeight(double available)
    {
        if(!double.IsFinite(available))return;
        double height=Math.Max(80,available);
        if(content.MaxHeight!=height)content.MaxHeight=height;
    }
    private void UpdateAvailableHeight()
    {
        if(!anchor.IsLoaded||!anchor.IsVisible||PresentationSource.FromVisual(anchor)==null)return;
        var anchorBottom=anchor.TranslatePoint(new Point(0,anchor.ActualHeight),owner).Y;
        double bottom=owner.Content is FrameworkElement {ActualHeight:>0} root?
            root.TranslatePoint(new Point(0,root.ActualHeight),owner).Y:owner.ActualHeight;
        ConstrainHeight(bottom-anchorBottom-bridge.Padding.Top-8);
    }
    private void Reposition()
    {
        if(disposed||!popup.IsOpen||!anchor.IsLoaded||!anchor.IsVisible||PresentationSource.FromVisual(anchor)==null)return;
        UpdateAvailableHeight(); // Even a height-only resize changes the scroll viewport.
        var point=anchor.PointToScreen(new Point(0,0));var size=anchor.RenderSize;
        if(lastAnchorPoint==point&&lastAnchorSize==size)return;
        lastAnchorPoint=point;lastAnchorSize=size;
        // WPF Popup does not automatically follow a moving PlacementTarget.
        // Invalidate its position without retiring the popup or its preview lease.
        double offset=popup.HorizontalOffset;popup.HorizontalOffset=offset+1;popup.HorizontalOffset=offset;
    }
    private void OwnerStateChanged(object? sender, EventArgs e)
    {
        if (owner.WindowState == WindowState.Minimized) Dispose();
    }
    private void KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (popup.IsOpen && e.Key == Key.Escape) { Close(); e.Handled = true; }
    }
    private void EndVisible()
    {
        manualGeneration++;
        manualStatus = null;
        manualAction.IsEnabled = false;
        timer.Stop();
        contextTimer.Stop();
        leaveTimer.Stop();
        if (!disposed) controller.Dismiss();
        panel.Clear();
        chrome.Frame(new(RecordingPreviewStatus.Ended));
        if (pixels != null) Array.Clear(pixels);
        pixels = null;
        pin.IsChecked = false;
    }
    internal void Close()
    {
        // Clear before the popup's native surface is retired.
        EndVisible();
        if (popup.IsOpen) popup.IsOpen = false;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Close();
        controller.Dispose();
        anchor.MouseLeave -= PointerLeft;
        bridge.MouseLeave -= PointerLeft;
        anchor.MouseEnter -= PointerEntered;
        bridge.MouseEnter -= PointerEntered;
        owner.Deactivated -= OwnerDeactivated;
        owner.Activated -= OwnerActivated;
        owner.LocationChanged -= OwnerLocationChanged;
        owner.SizeChanged -= OwnerSizeChanged;
        anchor.LayoutUpdated -= AnchorLayoutUpdated;
        owner.StateChanged -= OwnerStateChanged;
        owner.PreviewKeyDown -= KeyDown;
        owner.PreviewMouseDown -= OwnerPointerDown;
        content.PreviewKeyDown -= KeyDown;
        popup.Child = null;
    }
}
