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

    private void ShowNavigationToast(string text)
    {
        Notify(text);
        ToastText.Text=text;
        Toast.Visibility=Visibility.Visible;
        toastTimer.Start();
    }

    private void HideToast()
    {
        toastTimer.Stop();Toast.Visibility=Visibility.Collapsed;
    }
}