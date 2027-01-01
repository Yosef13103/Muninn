using System.Windows;
using System.Windows.Automation;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void BuildDiscordPolicy(GroupUi group, AppSettings settings)
    {
        var action = ActionButton(SettingsLayoutText.Get("row.setUp"), "OpenDiscordRecordingSettings");
        AutomationProperties.SetName(action, SettingsLayoutText.Get("row.discordSetUp"));
        action.Click += async (_, _) =>
        {
            if (Window.GetWindow(this) is NativeWindow owner)
                await NativeDiscordSettings.OpenAsync(owner, action);
        };
        Row(group, "Discord clips",
            "Choose which Discord windows to record and when.", action);
    }
}
