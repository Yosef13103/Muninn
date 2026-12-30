using Muninn.Recording;
using Panel = System.Windows.Controls.Panel;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void BuildLabs(Panel page)
    {
        var section = Section(page, "labs", UiText.Get("labs.title"), UiText.Get("labs.help"));
        BuildLabRecording(section);
        BuildVoiceLab(section);
    }

    internal static string PlanSummary(DisplayLayout plan)
    {
        var first = plan.Outputs[0];
        return plan.Outputs.Length == 1
            ? UiText.Format("labs.single", first.Width, first.Height)
            : UiText.Format("labs.two", first.Width, first.Height, plan.Outputs[1].Width, plan.Outputs[1].Height);
    }
}
