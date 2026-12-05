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
internal sealed class NativeRecordingPreviewPanel : Grid
{
    private const double MinPreviewHeight = 180;
    private const double MaxPreviewSize = 316;
    private readonly Image image = new() { Stretch = Stretch.Fill, Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = MaxPreviewSize,
        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private WriteableBitmap? bitmap;
    private double aspect;

    internal NativeRecordingPreviewPanel()
    {
        MinHeight = Height = MinPreviewHeight;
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
        // Refit only on viewport width or source aspect changes. Keep the
        // reserved slot height when a sample temporarily has no valid pixels.
        double available = Math.Min(MaxPreviewSize, ActualWidth > 0 ? ActualWidth : MaxPreviewSize);
        double height = Math.Min(MaxPreviewSize, available / aspect);
        double width = height * aspect;
        if (image.Width != width || image.Height != height)
        {
            image.Width = width;
            image.Height = height;
            image.Clip = new RectangleGeometry(new Rect(0, 0, width, height), 8, 8);
        }
        double slotHeight = Math.Max(MinPreviewHeight, height);
        if (Height != slotHeight) Height = slotHeight;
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
        bool replace = bitmap == null || bitmap.PixelWidth != frame.Width || bitmap.PixelHeight != frame.Height;
        if (replace)
        {
            EraseBitmap();
            bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null);
        }
        bitmap!.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), pixels, frame.Width * 4, 0);
        if (aspect != frame.Aspect)
        {
            aspect = frame.Aspect;
            FitFrame();
        }
        if (replace) image.Source = bitmap;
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
        // Erase pixels immediately; keep the geometry, not the old frame.
        image.Source = null;
        image.Visibility = Visibility.Collapsed;
        EraseBitmap();
    }

    private void EraseBitmap()
    {
        if (bitmap != null)
        {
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
    private readonly bool ownsPopupSurface;
    private bool suspendedPinned,restoreQueued;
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

    private byte[]? pixels;
    private bool disposed;
    private readonly bool showFrames;
    private readonly Func<Task<ManualDesktopStatus>>? readManual;
    private readonly Func<bool,Task<bool>>? requestManual;
    private readonly ToggleButton manualAction = new() { IsEnabled = false, Width = 44, Height = 24 };
    private readonly Button manualSettings = new() { Content = "Choose recording display", Visibility = Visibility.Collapsed };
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
        pin.ToolTip = "Keep the preview open inside Muninn. It hides while Muninn is inactive and restores safely on return.";
        if(owner.TryFindResource("GhostButton") is Style pinStyle)pin.Style=pinStyle;
        var pinGlyph=new VIcon("pin",16);pinGlyph.SetResourceReference(VIcon.InkProperty,"Fg2");pin.Content=pinGlyph;
        pin.Checked += (_, _) => {controller.Pin(true);pinGlyph.SetResourceReference(VIcon.InkProperty,"AccentFg");};
        pin.Unchecked += (_, _) => { controller.Pin(false);pinGlyph.SetResourceReference(VIcon.InkProperty,"Fg2"); };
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
            manualAction.SetResourceReference(FrameworkElement.StyleProperty, "MuninnSettingsSwitch");
            AutomationProperties.SetName(manualAction, "Desktop recording");
            var desktopRow = new DockPanel { Margin = new Thickness(0, 9, 0, 0) };
            DockPanel.SetDock(manualAction, Dock.Right);
            desktopRow.Children.Add(manualAction);
            var desktopLabel = new TextBlock { Text = "Desktop recording", VerticalAlignment = VerticalAlignment.Center };
            desktopLabel.SetResourceReference(TextBlock.ForegroundProperty, "Fg1");
            desktopRow.Children.Add(desktopLabel);
            manualSettings.SetResourceReference(FrameworkElement.StyleProperty, "StandardButton");
            AutomationProperties.SetAutomationId(manualSettings, "PopoverDesktopSettings");
            manualSettings.Click += (_, _) => { Close(); openSettings?.Invoke("desktop"); };
            body.Children.Add(desktopRow);
            body.Children.Add(manualReason);
            body.Children.Add(manualSettings);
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
        ownsPopupSurface=surfaceOpen==null;
        this.surfaceOpen = surfaceOpen ?? (() => popup.IsOpen);
        popup.Closed += (_, _) => {if(!suspendedPinned&&!popup.IsOpen)EndVisible();};
        timer.Tick += (_, _) => Poll();
        contextTimer.Tick += (_, _) => CheckContext();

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
        if (popup.IsOpen||suspendedPinned) { Close(); return; }
        Open();
    }

    internal bool IsDisposed => disposed;
    internal bool IsOpen => popup.IsOpen;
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
        if (disposed || popup.IsOpen || !stillCurrent() || !owner.IsActive ||
            !NativePopupPlacement.TryGetAnchor(owner,anchor,out _)) return;
        suspendedPinned=false;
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
        manualAction.IsChecked = false;
        manualSettings.Visibility = Visibility.Collapsed;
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
        if(suspendedPinned)return false;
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
            manualAction.IsChecked = state.Requested;
            manualAction.IsEnabled = state.CanStart || state.CanStop;
            manualSettings.Visibility = state.Availability is ManualDesktopAvailability.TargetUnavailable or ManualDesktopAvailability.DisplayPermissionRequired
                or ManualDesktopAvailability.DisplayEnumerationFailed ? Visibility.Visible : Visibility.Collapsed;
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
            bool accepted = await requestManual(!state.Requested);
            if (!accepted && !disposed && generation == manualGeneration)
                manualReason.Text = manualRequestFeedback = "Desktop recording request could not be applied.";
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
        if(disposed||suspendedPinned)return;
        if(!IsPinned||!stillCurrent()||!EpochMatches()){Dispose();return;}
        // Keep pin intent, never an independent HWND or a live preview lease
        // while another application owns focus (including screen snipping).
        pin.IsChecked=true;controller.Invalidate();timer.Stop();
        if(pixels!=null)Array.Clear(pixels);pixels=null;
        panel.ShowPaused();chrome.Frame(new(RecordingPreviewStatus.Ended));
        if(ownsPopupSurface)
        {
            suspendedPinned=true;contextTimer.Stop();lastAnchorPoint=null;
            popup.IsOpen=false;
        }
        else contextTimer.Start();
    }
    private void OwnerActivated(object? sender,EventArgs e)
    {
        if(disposed||!IsPinned)return;
        if(!stillCurrent()||!EpochMatches()){Dispose();return;}
        if(ownsPopupSurface)
        {
            QueuePinnedRestore();
            return;
        }
        ResumePinnedPreview();
    }
    private void QueuePinnedRestore()
    {
        if(!suspendedPinned||restoreQueued||!owner.IsActive||disposed)return;
        restoreQueued=true;
        owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
            restoreQueued=false;
            if(disposed||!suspendedPinned)return;
            if(!stillCurrent()||!EpochMatches()){Dispose();return;}
            if(!NativePopupPlacement.TryGetAnchor(owner,anchor,out var point))return;
            suspendedPinned=false;lastAnchorPoint=point;lastAnchorSize=anchor.RenderSize;
            UpdateAvailableHeight();popup.IsOpen=true;ResumePinnedPreview();
        }));
    }
    private void ResumePinnedPreview()
    {
        if(disposed||!IsPinned||!surfaceOpen())return;
        if(!stillCurrent()||!EpochMatches()){Dispose();return;}
        if(!showFrames){StartVisiblePolling();return;}
        if(controller.Visible||readEpoch!=null&&!admittedEpoch.HasValue){StartVisiblePolling();return;}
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
        if(disposed)return;
        if(suspendedPinned){QueuePinnedRestore();return;}
        if(!popup.IsOpen)return;
        if(!NativePopupPlacement.TryGetAnchor(owner,anchor,out var point)){OwnerDeactivated(owner,EventArgs.Empty);return;}
        UpdateAvailableHeight(); // Even a height-only resize changes the scroll viewport.
        var size=anchor.RenderSize;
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

        if (!disposed) controller.Dismiss();
        panel.Clear();
        chrome.Frame(new(RecordingPreviewStatus.Ended));
        if (pixels != null) Array.Clear(pixels);
        pixels = null;
        pin.IsChecked = false;
    }
    internal void Close()
    {
        suspendedPinned=false;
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
