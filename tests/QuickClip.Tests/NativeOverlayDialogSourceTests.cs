namespace QuickClip.Tests;

// G0-07: native application dialogs are centered in-window overlays, never detached
// MessageBox windows. Native OS file/device pickers remain allowed.
public sealed class NativeOverlayDialogSourceTests
{
    [Fact]
    public void Native_ui_sources_do_not_open_detached_message_boxes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "QuickClip.slnx"))) dir = dir.Parent;
        string native = Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found."),
            "src", "QuickClip", "NativeUi");
        var offenders = Directory.EnumerateFiles(native, "*.cs", SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains("MessageBox.Show(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToArray();
        Assert.Empty(offenders);
    }
}
