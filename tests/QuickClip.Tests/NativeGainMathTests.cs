using QuickClip.NativeUi;

namespace QuickClip.Tests;

public sealed class NativeGainMathTests
{
    [Theory]
    [InlineData("25%", false, .25)]
    [InlineData("200", false, 2)]
    [InlineData("0", false, 0)]
    [InlineData("-inf dB", true, 0)]
    [InlineData("0 dB", true, 1)]
    [InlineData("-20", true, .1)]
    [InlineData("-40", true, .01)]
    [InlineData("-6.020599913279624", true, .5)]
    public void Both_fields_edit_the_same_linear_gain(string text, bool db, double expected)
    {
        Assert.True(NativeGainMath.TryParse(text, db, out double gain));
        Assert.Equal(expected, gain, 6);
    }

    [Theory]
    [InlineData("201", false)]
    [InlineData("-1", false)]
    [InlineData("NaN", false)]
    [InlineData("Infinity", true)]
    [InlineData("+7 dB", true)]
    [InlineData("", true)]
    [InlineData("25 dB", false)]
    public void Rejects_invalid_values(string text, bool db) =>
        Assert.False(NativeGainMath.TryParse(text, db, out _));

    [Theory]
    [InlineData(0)]
    [InlineData(.000001)]
    [InlineData(.123456)]
    [InlineData(1)]
    [InlineData(2)]
    public void Displayed_values_are_valid(double gain)
    {
        Assert.True(NativeGainMath.TryParse(NativeGainMath.Percent(gain), false, out var percent));
        Assert.InRange(Math.Abs(gain-percent),0,.005001);
        Assert.True(NativeGainMath.TryParse(NativeGainMath.Decibels(gain), true, out var db));
        Assert.InRange(Math.Abs(db-gain),0,Math.Max(.000001,gain*.006));
    }

    [Fact]
    public void Whole_percent_and_rounded_signed_decibels_are_display_only()
    {
        Assert.Equal("12%",NativeGainMath.Percent(.123456));
        Assert.Equal("0%",NativeGainMath.Percent(0));
        Assert.Equal("1%",NativeGainMath.Percent(.01));
        Assert.Equal("+6 dB",NativeGainMath.Decibels(2));
        Assert.Equal("Muted",NativeGainMath.Decibels(0));
        Assert.Equal("-12 dB",NativeGainMath.Decibels(.25));
        Assert.True(NativeGainMath.TryParse("Muted",true,out var zero));Assert.Equal(0,zero);
        Assert.True(NativeGainMath.TryParse("12.3456%",false,out var exact));Assert.Equal(.123456,exact,6);
    }
}
