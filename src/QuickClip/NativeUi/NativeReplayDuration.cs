using System.Globalization;
using System.Windows.Automation;
using QuickClip.Recording;
using ComboBox = System.Windows.Controls.ComboBox;

namespace QuickClip.NativeUi;

// Shared bounded conversion; persisted values are always exact seconds.
internal static class NativeReplayDuration
{
    internal const string Range = "10-300 seconds or 1-5 whole minutes";
    internal static bool TrySeconds(string value, bool minutes, out int seconds)
    {
        seconds = 0;
        if (!int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int amount) ||
            amount < 1 || amount > (minutes ? RecordingPresets.MaxBufferSeconds / 60 : RecordingPresets.MaxBufferSeconds))
            return false;
        seconds = minutes ? amount * 60 : amount;
        return RecordingPresets.ValidCustomBufferSeconds(seconds);
    }

    internal static ComboBox Units(string id)
    {
        var units = new ComboBox { MinWidth = 88, ItemsSource = new[] { "Seconds", "Minutes" }, SelectedIndex = 0 };
        AutomationProperties.SetAutomationId(units, id);
        AutomationProperties.SetName(units, "Replay duration unit");
        return units;
    }
}
