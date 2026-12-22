using System.Windows.Controls;
using Muninn.NativeUi;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Muninn.Tests;

public sealed partial class NativeSettingsPresentationTests
{
    [Theory]
    [InlineData(560, "Light")]
    [InlineData(1280, "Dark")]
    public Task Labs_displays_real_recording_controls_without_arming_capture(int width, string theme) => Sta(() =>
    {
        var before = AppSettings.Current.ToJson();
        var view = View(theme);
        Find<RadioButton>(view, "SettingsCategory:labs").IsChecked = true;
        Arrange(view, width);
        var output = Find<ComboBox>(view, "LabMode");
        var start = Find<System.Windows.Controls.Button>(view, "LabStart");
        Assert.True(VisibleLayout(output));
        Assert.False(start.IsEnabled);
        Assert.Equal(5,output.Items.Count);
        for (int i=0; i<5; i++)
        {
            output.SelectedIndex=i;
            Assert.False(start.IsEnabled);
        }
        Assert.Equal(before, AppSettings.Current.ToJson());
    });
}
