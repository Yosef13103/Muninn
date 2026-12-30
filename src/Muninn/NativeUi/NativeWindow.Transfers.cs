using System.Windows;
using System.Windows.Controls;
using Muninn.Library;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    internal PendingReplays PendingSource { get; init; } = PendingReplays.Current;
    private int transferRefreshQueued;
    private bool observingTransfers, galleryActive;

    internal void ConnectPendingTransfers()
    {
        if (closed || observingTransfers) return;
        PendingSource.Changed += QueueTransferRefresh;
        observingTransfers = true;
        UpdateTransferVisibility();
    }

    // Publication can run on the recorder thread. Never wait for WPF there.
    private void QueueTransferRefresh()
    {
        if (Interlocked.Exchange(ref transferRefreshQueued, 1) != 0) return;
        Dispatcher.InvokeAsync(() =>
        {
            Interlocked.Exchange(ref transferRefreshQueued, 0);
            if (!closed && IsGallery) RefreshTransfers();
        });
    }

    private void UpdateTransferVisibility()
    {
        if (!observingTransfers || galleryActive == IsGallery) return;
        galleryActive = IsGallery;
        if (galleryActive) QueueTransferRefresh();
        else
        {
            PendingScroll.Visibility = Visibility.Collapsed;
            PendingCards.Children.Clear();
        }
    }

    private void RefreshTransfers()
    {
        var clips = PendingSource.Snapshot();
        if (clips.Length == 0)
        {
            PendingScroll.Visibility = Visibility.Collapsed;
            PendingCards.Children.Clear();
            return;
        }
        var existing = PendingCards.Children.Cast<FrameworkElement>().ToDictionary(row => (Guid)row.Tag);
        foreach (var clip in clips.Reverse())
        {
            if (existing.Remove(clip.Id)) continue;
            PendingCards.Children.Insert(0, TransferCard(clip));
        }
        foreach (var removed in existing.Values) PendingCards.Children.Remove(removed);
        PendingScroll.Visibility = Visibility.Visible;
    }

    private FrameworkElement TransferCard(PendingReplay clip)
    {
        var row = new DockPanel { Tag = clip.Id, Margin = new Thickness(0, 2, 0, 2) };
        var actions = H();
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(actions);
        void Add(string key, string mode, string style)
        {
            var button = Btn(UiText.Get(key), () => _ = OpenPendingReplayAsync(clip.Id, mode), style: style);
            Auto(button, key + clip.Id, UiText.Format(key + ".name", clip.Stem));
            Append(actions, button, 6);
        }
        Add("transfer.watch", "Watch", "PrimaryButton");
        Add("transfer.edit", "Quick Edit", "StandardButton");
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        details.Children.Add(T(clip.Stem, semi: true));
        details.Children.Add(T(UiText.Get("transfer.pending"), 12, "Fg2"));
        row.Children.Add(details);
        return row;
    }
}
