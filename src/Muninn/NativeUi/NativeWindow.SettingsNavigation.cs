using System.Windows.Threading;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    /// <summary>
    /// Shell entry point for other surfaces (guides, notifications, popovers): shows Settings and the setting with this
    /// stable ID, focusing an enabled control in it without changing anything. Stable IDs are listed in
    /// <see cref="NativeSettingsView.SettingIds"/> (for example <c>recording.hotkeys.save</c>).
    /// </summary>
    internal async Task<SettingNavigationResult> OpenSetting(string id)
    {
        if (!NativeSettingsView.IsKnownSetting(id))
            return SettingNavigationResult.Unknown;
        if (closed || transition || libraryMutation || modalDepth > 0)
            return SettingNavigationResult.Busy;
        if (page != "Settings")
            await ShowNativeWorkspaceAsync("Settings");
        if (page != "Settings" || OtherWorkspace.Content is not NativeSettingsView view)
            return SettingNavigationResult.Busy;
        await Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Loaded);
        return ReferenceEquals(OtherWorkspace.Content, view) ? await view.OpenSetting(id) : SettingNavigationResult.Busy;
    }
}
