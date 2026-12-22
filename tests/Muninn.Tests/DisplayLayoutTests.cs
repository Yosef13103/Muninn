using Muninn.Recording;

namespace Muninn.Tests;

public sealed class DisplayLayoutTests
{
    private static readonly MonitorInfo Left = new("one", "Panel", -1920, 0, 1920, 1080) { CaptureIdentity = "A" };
    private static readonly MonitorInfo Main = new("two", "Panel", 0, 0, 2560, 1440) { CaptureIdentity = "B" };
    private static readonly MonitorInfo Above = new("three", "Portrait", 0, -1920, 1080, 1920) { CaptureIdentity = "C" };
    private static readonly DisplayLayoutLimits Limits = new(8192, 8192, 40_000_000, 3);
    private readonly AppSettings _settings = new() { AllowedRecordingDisplays = ["a", "B", "C"] };

    private DisplayLayout? Plan(DisplayLayoutMode mode, DisplayLayoutLimits? limits = null) =>
        DisplayLayout.Create(7, _settings, [Main, Left], ["A", "B"], mode, limits ?? Limits);

    [Fact]
    public void Cursor_is_explicit_half_open_and_never_falls_back()
    {
        DisplayLayout? Pick(int x, int y) =>
            DisplayLayout.Create(7, _settings, [Left, Main], [], DisplayLayoutMode.Native, Limits, (x, y));
        Assert.Null(DisplayLayout.Create(7, _settings, [Main], [], DisplayLayoutMode.Native, Limits));
        Assert.Null(DisplayLayout.Create(7, _settings, [Main], ["B"], DisplayLayoutMode.Native, Limits, (0, 0)));
        Assert.Equal(Left, Pick(-1, 0)!.Outputs.Single().Tiles.Single().Source);
        Assert.Equal(Main, Pick(0, 0)!.Outputs.Single().Tiles.Single().Source);
        Assert.Null(Pick(-1, 1080));
        Assert.Null(Pick(2560, 0));
        _settings.AllowRecordingDisplaysByDefault = true;
        _settings.AllowedRecordingDisplays = ["A"];
        Assert.Null(Pick(0, 0));
        Assert.Null(Plan(DisplayLayoutMode.Separate));
    }

    [Fact]
    public void Reject_ambiguous_or_missing_sources()
    {
        var mirror = Left with { Left = 0 };
        Assert.Null(DisplayLayout.Create(7, _settings, [mirror, Main], [], DisplayLayoutMode.Native, Limits, (0, 0)));
        Assert.Null(DisplayLayout.Create(7, _settings, [mirror, Main], ["A", "B"], DisplayLayoutMode.Native, Limits));
        Assert.Null(DisplayLayout.Create(7, _settings, [Main], ["B", "b"], DisplayLayoutMode.Separate, Limits));
        foreach (var other in new[] { Left with { CaptureIdentity = "b" }, Left with { DeviceName = "two" } })
            Assert.Null(DisplayLayout.Create(7, _settings, [Main, other], ["B"], DisplayLayoutMode.Native, Limits));
        Assert.Null(DisplayLayout.Create(7, _settings, [Main], ["A"], DisplayLayoutMode.Native, Limits));
        Assert.Null(DisplayLayout.Create(7, _settings, [Main with { Width = 0 }], ["B"], DisplayLayoutMode.Native, Limits));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Invalidate_entire_generation_on_loss_change_or_denial(bool separate)
    {
        var mode = separate ? DisplayLayoutMode.Separate : DisplayLayoutMode.Native;
        var plan = Plan(mode)!;
        Assert.True(plan.IsCurrent(7, _settings, [Left, Main]));
        Assert.False(plan.IsCurrent(8, _settings, [Left, Main]));
        Assert.False(plan.IsCurrent(7, _settings, [Main]));
        Assert.False(plan.IsCurrent(7, _settings, [Left with { Top = 1 }, Main]));
        Assert.False(plan.IsCurrent(7, _settings, [Left with { CaptureIdentity = "C" }, Main]));
        _settings.ExcludedGameDisplays = ["a"];
        Assert.False(plan.IsCurrent(7, _settings, [Left, Main]));
        Assert.Null(Plan(mode));
    }

    [Fact]
    public void Separate_files_follow_requested_order_with_local_origins()
    {
        var outputs = Plan(DisplayLayoutMode.Separate, new(2560, 1440, 2560 * 1440, 2))!.Outputs;
        Assert.Equal(2, outputs.Length);
        Assert.Equal(new DisplayLayoutTile(Left, 0, 0, 1920, 1080), outputs[0].Tiles.Single());
        Assert.Equal(new DisplayLayoutTile(Main, 0, 0, 2560, 1440), outputs[1].Tiles.Single());
    }

    [Theory]
    [InlineData(0, 4480, 1440, 1920, 1080)]
    [InlineData(1, 5120, 1440, 2560, 1440)]
    [InlineData(2, 3840, 1080, 1920, 1080)]
    public void Rows_preserve_aspect_and_native_black_space(int choice, int w, int h, int split, int leftHeight)
    {
        var mode = new[] { DisplayLayoutMode.Native, DisplayLayoutMode.UpscaleSmaller, DisplayLayoutMode.DownscaleLarger }[choice];
        var output = Plan(mode)!.Outputs.Single();
        Assert.Equal((w, h), (output.Width, output.Height));
        Assert.Equal(new DisplayLayoutTile(Left, 0, 0, split, leftHeight), output.Tiles[0]);
        Assert.Equal(new DisplayLayoutTile(Main, split, 0, w - split, h), output.Tiles[1]);
    }

    [Fact]
    public void Vertical_stack_matches_width_without_stretching_portrait()
    {
        var output = DisplayLayout.Create(7, _settings, [Above, Main], ["B", "C"],
            DisplayLayoutMode.UpscaleSmaller, Limits)!.Outputs.Single();
        Assert.Equal(new DisplayLayoutTile(Above, 0, 0, 2560, 4551), output.Tiles[1]);
        Assert.Equal(new DisplayLayoutTile(Main, 0, 4551, 2560, 1440), output.Tiles[0]);
        Assert.Equal(5992, output.Height);
    }

    [Theory]
    [InlineData(false, 1920, 1920, 1080)]
    [InlineData(true, 2560, 2560, 1440)]
    public void Mixed_physical_bounds_preserve_gaps_offsets_and_rotation(bool upscale, int split, int portraitHeight, int shortEdge)
    {
        var top = Above with { Top = -2020 };
        var side = Left with { Top = 60 };
        var output = DisplayLayout.Create(7, _settings, [Main, side, top], ["C", "A", "B"],
            upscale ? DisplayLayoutMode.UpscaleSmaller : DisplayLayoutMode.Native, Limits)!.Outputs.Single();
        Assert.Equal(new DisplayLayoutTile(top, split, 0, shortEdge, portraitHeight), output.Tiles[0]);
        Assert.Equal(new DisplayLayoutTile(side, 0, portraitHeight + 160, split, shortEdge), output.Tiles[1]);
        Assert.Equal(new DisplayLayoutTile(Main, split, portraitHeight + 100, 2560, 1440), output.Tiles[2]);
    }

    [Fact]
    public void Downscale_preserves_staggered_origin_order_across_rows()
    {
        var right = Left with { Left = 2560 };
        var top = Above with { Left = 2400 };
        var output = DisplayLayout.Create(7, _settings, [Main, right, top], ["B", "A", "C"],
            DisplayLayoutMode.DownscaleLarger, Limits)!.Outputs.Single();
        Assert.Equal(1920, output.Tiles[0].Width);
        Assert.True(output.Tiles[1].X > output.Tiles[2].X);
    }

    [Fact]
    public void Reject_over_budget_outputs_including_padding_and_extreme_coordinates()
    {
        Assert.Null(Plan(DisplayLayoutMode.Separate, Limits with { Sessions = 1 }));
        Assert.Null(Plan(DisplayLayoutMode.Native, Limits with { Width = 4479 }));
        Assert.Null(Plan(DisplayLayoutMode.Native, Limits with { Height = 1439 }));
        Assert.Null(Plan(DisplayLayoutMode.Native, Limits with { PixelsPerOutput = 4480 * 1440 - 1 }));
        Assert.Null(DisplayLayout.Create(7, _settings, [Left with { Left = int.MinValue }, Main with { Left = int.MaxValue }],
            ["A", "B"], DisplayLayoutMode.Native, Limits));
        Assert.Null(DisplayLayout.Create(7, _settings, [Main with { Width = 2559 }], ["B"],
            DisplayLayoutMode.Native, Limits with { Width = 2559 }));
    }
}
