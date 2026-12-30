using Muninn.Recording;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    // Display preference is independent of permission. No selection here grants capture.
    internal sealed record ManualTargetChoice(string Label, string? Identity, bool Selectable = true);
    internal static (ManualTargetChoice[] Choices, int Selected) ManualTargetChoices(AppSettings settings, IReadOnlyList<MonitorInfo> displays)
    {
        var choices = new List<ManualTargetChoice>();
        var selected = CaptureSourcePolicy.ResolveManualDefault(settings, displays);
        int index = -1;
        foreach (var display in displays)
        {
            if (display.CaptureIdentity is not { } id || Monitors.FindPhysicalDisplay(displays, id) != display) continue;
            bool allowed = CaptureSourcePolicy.HasExplicitDisplayPermission(settings, id);
            choices.Add(new(display.Label + (allowed ? "" : " (not allowed)"), id, allowed));
            if (display == selected) index = choices.Count - 1;
        }
        return (choices.ToArray(), index);
    }
}
