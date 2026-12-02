using System.Windows;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void BuildDiscordPolicy(GroupUi group, AppSettings settings)
    {
        var action = ActionButton("Discord recording settings", "OpenDiscordRecordingSettings");
        action.Click += async (_, _) =>
        {
            if (Window.GetWindow(this) is NativeWindow owner)
                await NativeDiscordSettings.OpenAsync(owner, action);
        };
        Row(group, "Discord companion policy",
            "Choose one edition, capture eligibility, windows, composition and placeholder. Games and deliberately started desktop capture retain priority.", action);
    }
}
