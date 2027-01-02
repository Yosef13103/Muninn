using System.Windows;

namespace Muninn.NativeUi;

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

    // Once per version, after an update: a toast now and a row in Activity that opens the release notes.
    private void AnnounceInstalledUpdate()
    {
        if(!Muninn.Updates.Updater.IsEnabled||AppSettings.SaveDisabled)return;
        var settings=AppSettings.Current;var current=Muninn.Updates.AppVersion.Current;
        if(settings.SeenVersion==current.ToString())return;
        var (show,_)=Muninn.Updates.ReleaseNotes.Check(settings.SeenVersion,settings.LoadedFromFile,current);
        settings.SeenVersion=current.ToString();settings.Save();
        if(!show)return;
        ShellActivityHistory.Current.RecordInstalledUpdate(current.Display);
        ToastText.Text=$"Muninn updated to {current.Display} \u00B7 See what's new in Activity";
        Toast.Visibility=Visibility.Visible;
        toastTimer.Start();
    }

    private void HideToast()
    {
        toastTimer.Stop();Toast.Visibility=Visibility.Collapsed;
    }
}