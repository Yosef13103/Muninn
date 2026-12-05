using System.Windows;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    // Informational feedback stays in the activity feed. Never show or open
    // an overlay implicitly, including over the native video surface.
    private void Notify(string text)
    {
        if(closed)return;
        ShellActivityHistory.Current.RecordNotice(text);
        HideToast();
        if(activityPopup?.IsOpen==true)activityPanel?.Refresh();
    }

    private void HideToast()
    {
        toastTimer.Stop();Toast.Visibility=Visibility.Collapsed;
    }
}