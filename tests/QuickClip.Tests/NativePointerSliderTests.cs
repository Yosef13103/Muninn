using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using QuickClip.NativeUi;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativePointerSliderTests
{
    [Theory]
    [InlineData(71.5,0,false)]
    [InlineData(300.25,-7,false)]
    [InlineData(1200.75,-7,false)]
    [InlineData(125.5,3,true)]
    public Task Absolute_pointer_value_matches_arranged_thumb(double width,double margin,bool reversed)
    {
        var result=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try
            {
                // Actual WPF Track layout with both the normal gain inset and the
                // seek template's negative margin. No physical desktop input.
                var template=(ControlTemplate)XamlReader.Parse($$"""
                    <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider">
                      <Grid>
                        <Track x:Name="PART_Track" Margin="{{margin.ToString(System.Globalization.CultureInfo.InvariantCulture)}},0"
                          Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}"
                          Value="{TemplateBinding Value}" IsDirectionReversed="{TemplateBinding IsDirectionReversed}">
                          <Track.Thumb><Thumb Width="14" Height="14"/></Track.Thumb>
                          <Track.DecreaseRepeatButton><RepeatButton/></Track.DecreaseRepeatButton>
                          <Track.IncreaseRepeatButton><RepeatButton/></Track.IncreaseRepeatButton>
                        </Track>
                      </Grid>
                    </ControlTemplate>
                    """);
                var slider=new NativePointerSlider{Minimum=2,Maximum=102,Template=template,IsDirectionReversed=reversed};
                slider.Measure(new Size(width,24));
                slider.Arrange(new Rect(0,0,width,24));
                slider.UpdateLayout();
                var track=(Track)template.FindName("PART_Track",slider);
                var thumb=track.Thumb;
                foreach(double v in new[]{2d,27,52,83,102})
                {
                    slider.Value=v;
                    slider.UpdateLayout();
                    Point center=thumb.TranslatePoint(new Point(thumb.ActualWidth/2,thumb.ActualHeight/2),slider);
                    Assert.True(slider.TryValueAt(center,out double actual));
                    Assert.Equal(v,actual,5);
                }
                // Changing Value without a layout pass must not offset the next absolute pointer event.
                var at=track.TranslatePoint(new Point(7+(track.ActualWidth-14)*.25,12),slider);
                slider.Value=93;
                Assert.True(slider.TryValueAt(at,out double picked));
                Assert.Equal(reversed?77:27,picked,5);
                Assert.True(slider.TryValueAt(new Point(-100,12),out double left));
                Assert.True(slider.TryValueAt(new Point(width+100,12),out double right));
                Assert.Equal(reversed?102:2,left);
                Assert.Equal(reversed?2:102,right);
                result.SetResult();
            }
            catch(Exception ex){result.SetException(ex);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
}
