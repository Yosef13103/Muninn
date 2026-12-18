using System.Windows;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void BuildDiscordPolicy(GroupUi group, AppSettings settings)
    {
        var action = ActionButton("Discord clips settings", "OpenDiscordRecordingSettings");
        action.Click += async (_, _) =>
        {
            if (Window.GetWindow(this) is NativeWindow owner)
                await NativeDiscordSettings.OpenAsync(owner, action);
        };
        Row(group, "Discord clips",
            "Choose which Discord windows to record and when.", action);
    }
}
