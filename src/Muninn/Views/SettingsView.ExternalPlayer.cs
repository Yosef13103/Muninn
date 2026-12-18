using System.Windows;
using Muninn.Shell;

namespace Muninn.Views;

public partial class SettingsView
{
    private void ExternalPlayer_Choose(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement anchor)
            ExternalPlayerDialogs.ChooseDefault(anchor,
                () => ExternalPlayerText.Text = ExternalPlayer.Label(AppSettings.Current.ExternalPlayerPath));
    }
}
