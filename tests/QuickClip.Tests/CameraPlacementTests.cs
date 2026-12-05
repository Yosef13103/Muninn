using QuickClip.Recording;

namespace QuickClip.Tests;

/// <summary>Pixel editing over the fractions the capture engine consumes. Pure arithmetic; no devices.</summary>
public sealed class CameraPlacementTests
{
    [Fact]
    public void Match_format_uses_source_pixels_and_preserves_anchored_offsets()
    {
        var canvas = new CameraCanvas(1920, 1080);
        var anchor = new CameraAnchor(CameraEdge.End, CameraEdge.End);
        var original = CameraPlacement.Place(new CameraOptions(), canvas, anchor, 24, 16);
        var matched = CameraPlacement.MatchFormat(original, canvas, anchor, 641, 360);

        Assert.Equal(641d / 360, matched.Width * canvas.Width / (matched.Height * canvas.Height), 10);
        Assert.Equal(original.Width, matched.Width);
        Assert.Equal(24, CameraPlacement.OffsetX(matched, canvas, anchor.Horizontal));
        Assert.Equal(16, CameraPlacement.OffsetY(matched, canvas, anchor.Vertical));
        Assert.Equal(original, CameraPlacement.MatchFormat(original, canvas, anchor, 0, 0));
    }

    [Theory]
    [InlineData(1080, 1920)]
    [InlineData(1440, 1080)]
    [InlineData(2560, 1080)]
    public void Alternate_canvas_preserves_overlay_pixels_and_edge_offsets_where_they_fit(int width, int height)
    {
        var recording = new CameraCanvas(1920, 1080);
        var alternate = new CameraCanvas(width, height);
        var anchor = new CameraAnchor(CameraEdge.End, CameraEdge.End);
        var original = CameraPlacement.Place(new CameraOptions(), recording, anchor, 24, 16);
        var projected = CameraPlacement.Illustrate(original, recording, alternate, anchor);
        var baseline = CameraPlacement.Pixels(original, recording);
        var expected = new CameraPixels(width - baseline.Width - 24, height - baseline.Height - 16,
            baseline.Width, baseline.Height);

        Assert.Equal(expected, CameraPlacement.Pixels(projected, alternate));
        Assert.Equal(original.Enabled, projected.Enabled);
    }
    [Fact]
    public void Transform_handles_preserve_axes_center_and_proportions_at_bounds()
    {
        var start = new CameraOptions { X = .25, Y = .2, Width = .3, Height = .4 };
        foreach (int x in new[] { -1, 0, 1 })
        foreach (int y in new[] { -1, 0, 1 })
        foreach (bool centered in new[] { false, true })
        foreach (bool proportional in new[] { false, true })
        {
            if (x == 0 && y == 0) continue;
            foreach (double distance in new[] { -.8, -.04, .03, 2 })
            {
                var next = CameraPlacement.Transform(start, x, y, x * distance, y * distance * .6, proportional, centered);
                AssertEngineSafe(next, CameraCanvas.Reference);
                if (x == 0) Assert.Equal((start.X, start.Width), (next.X, next.Width));
                if (y == 0) Assert.Equal((start.Y, start.Height), (next.Y, next.Height));
                if (x != 0 && y != 0 && proportional) Assert.Equal(start.Width / start.Height, next.Width / next.Height, 9);
                if (centered)
                {
                    Assert.Equal(start.X + start.Width / 2, next.X + next.Width / 2, 9);
                    Assert.Equal(start.Y + start.Height / 2, next.Y + next.Height / 2, 9);
                }
                else
                {
                    if (x < 0) Assert.Equal(start.X + start.Width, next.X + next.Width, 9);
                    if (x > 0) Assert.Equal(start.X, next.X, 9);
                    if (y < 0) Assert.Equal(start.Y + start.Height, next.Y + next.Height, 9);
                    if (y > 0) Assert.Equal(start.Y, next.Y, 9);
                }
            }
        }
    }

    [Fact]
    public void Editable_projection_preserves_pixel_shape_and_round_trips_travel()
    {
        var start = new CameraOptions { X = .2, Y = .3, Width = .3, Height = .2 };
        foreach (var actual in Canvases)
        foreach (var alternate in Canvases)
        {
            var projected = CameraPlacement.ProjectEditable(start, actual, alternate);
            Assert.Equal(start.Width * actual.Width / (start.Height * actual.Height),
                projected.Width * alternate.Width / (projected.Height * alternate.Height), 9);
            Assert.InRange(projected.X + projected.Width, 0, 1.00000001);
            Assert.InRange(projected.Y + projected.Height, 0, 1.00000001);
            if (projected.Width < 1) Assert.Equal(start.X, CameraPlacement.MapTravel(projected.X, projected.Width, start.Width), 9);
            if (projected.Height < 1) Assert.Equal(start.Y, CameraPlacement.MapTravel(projected.Y, projected.Height, start.Height), 9);
        }
        var natural = CameraPlacement.NaturalSize(start, new(1080, 1920), 1920, 1080);
        Assert.Equal(1920d / 1080, natural.Width * 1080 / (natural.Height * 1920), 9);
        Assert.Equal(1, natural.Width, 9);
        AssertEngineSafe(natural, new(1080, 1920));
    }

    private static readonly CameraCanvas[] Canvases =
    [
        new(1920, 1080), new(2560, 1440), new(3440, 1440), new(2560, 1072), new(1280, 720),
        new(1728, 1080), new(1080, 1920), new(3840, 2160), new(1366, 768),
    ];

    private static IEnumerable<CameraAnchor> Anchors() =>
        from x in Enum.GetValues<CameraEdge>() from y in Enum.GetValues<CameraEdge>() select new CameraAnchor(x, y);

    // What the native engine does with the saved layout: float fractions times the canvas.
    private static void AssertEngineSafe(CameraOptions options, CameraCanvas canvas)
    {
        Assert.Equal(options.Normalized(), options);
        var layout = options.Layout;
        Assert.InRange(layout.X, 0f, 1f);
        Assert.InRange(layout.Y, 0f, 1f);
        Assert.True(layout.X + layout.Width <= 1.000001f, $"{layout} on {canvas}");
        Assert.True(layout.Y + layout.Height <= 1.000001f, $"{layout} on {canvas}");
        Assert.InRange(Math.Abs(canvas.Width * layout.X - canvas.Width * options.X), 0, .01);
        Assert.InRange(Math.Abs(canvas.Height * layout.Y - canvas.Height * options.Y), 0, .01);
    }

    [Fact]
    public void Default_overlay_is_flush_in_the_bottom_right_corner_of_every_canvas()
    {
        var camera = new CameraOptions();
        Assert.Equal(camera, camera.Normalized());
        Assert.Equal(1 - camera.Width, camera.X, 12);
        foreach (var canvas in Canvases)
        {
            var anchor = CameraPlacement.Anchor(camera, canvas);
            Assert.Equal(new CameraAnchor(CameraEdge.End, CameraEdge.End), anchor);
            Assert.Equal(0, CameraPlacement.OffsetX(camera, canvas, anchor.Horizontal));
            Assert.Equal(0, CameraPlacement.OffsetY(camera, canvas, anchor.Vertical));
        }
    }

    [Fact]
    public void Anchor_cells_are_flush_and_typed_offsets_map_to_exact_pixels_on_each_canvas()
    {
        var camera = new CameraOptions();
        foreach (var canvas in Canvases)
        foreach (var anchor in Anchors())
        {
            var horizontal = CameraPlacement.OffsetRange(camera.Width, canvas.Width, anchor.Horizontal);
            var vertical = CameraPlacement.OffsetRange(camera.Height, canvas.Height, anchor.Vertical);
            foreach (int x in new[] { horizontal.Minimum, 0, 1, 37, horizontal.Maximum }.Where(v => v >= horizontal.Minimum))
            foreach (int y in new[] { vertical.Minimum, 0, 1, 23, vertical.Maximum }.Where(v => v >= vertical.Minimum))
            {
                var placed = CameraPlacement.Place(camera, canvas, anchor, x, y);
                Assert.Equal(x, CameraPlacement.OffsetX(placed, canvas, anchor.Horizontal));
                Assert.Equal(y, CameraPlacement.OffsetY(placed, canvas, anchor.Vertical));
                Assert.Equal((camera.Width, camera.Height), (placed.Width, placed.Height));
                AssertEngineSafe(placed, canvas);
            }
            var flush = CameraPlacement.Place(camera, canvas, anchor, 0, 0);
            if (anchor.Horizontal == CameraEdge.Start) Assert.Equal(0, flush.X);
            if (anchor.Horizontal == CameraEdge.End) Assert.Equal(1 - flush.Width, flush.X);
            if (anchor.Vertical == CameraEdge.Start) Assert.Equal(0, flush.Y);
            if (anchor.Vertical == CameraEdge.End) Assert.Equal(1 - flush.Height, flush.Y);
        }
    }

    [Fact]
    public void Offsets_are_measured_inward_from_the_named_edges()
    {
        var canvas = new CameraCanvas(1920, 1080);
        var camera = CameraPlacement.Resize(new CameraOptions(), canvas,
            new(CameraEdge.End, CameraEdge.End), 480, 270);
        var placed = CameraPlacement.Place(camera, canvas, new(CameraEdge.End, CameraEdge.Start), 24, 16);
        Assert.Equal(new CameraPixels(1920 - 480 - 24, 16, 480, 270), CameraPlacement.Pixels(placed, canvas));
        placed = CameraPlacement.Place(camera, canvas, new(CameraEdge.Start, CameraEdge.End), 24, 16);
        Assert.Equal(new CameraPixels(24, 1080 - 270 - 16, 480, 270), CameraPlacement.Pixels(placed, canvas));
        placed = CameraPlacement.Place(camera, canvas, new(CameraEdge.Center, CameraEdge.Center), -10, 5);
        Assert.Equal(new CameraPixels(720 - 10, 405 + 5, 480, 270), CameraPlacement.Pixels(placed, canvas));
    }

    [Fact]
    public void Presets_and_custom_sizes_keep_the_anchored_edges_and_the_frame_shape()
    {
        var canvas = new CameraCanvas(2560, 1440);
        foreach (var anchor in Anchors())
        {
            var start = CameraPlacement.Place(new CameraOptions(), canvas, anchor,
                anchor.Horizontal == CameraEdge.Center ? 12 : 40, anchor.Vertical == CameraEdge.Center ? -8 : 30);
            foreach (double share in new[] { .18, .26, .36 })
            {
                var sized = CameraPlacement.Preset(start, anchor, share);
                Assert.True(CameraPlacement.MatchesPreset(sized, canvas, share));
                Assert.Equal(start.Width / start.Height, sized.Width / sized.Height, 9);
                Assert.Equal(CameraPlacement.OffsetX(start, canvas, anchor.Horizontal),
                    CameraPlacement.OffsetX(sized, canvas, anchor.Horizontal));
                Assert.Equal(CameraPlacement.OffsetY(start, canvas, anchor.Vertical),
                    CameraPlacement.OffsetY(sized, canvas, anchor.Vertical));
                AssertEngineSafe(sized, canvas);
            }
            var custom = CameraPlacement.Resize(start, canvas, anchor, 641, 359);
            Assert.Equal((641, 359), (CameraPlacement.Pixels(custom, canvas).Width, CameraPlacement.Pixels(custom, canvas).Height));
            AssertEngineSafe(custom, canvas);
        }
        // Flush stays bit-for-bit flush through repeated resizing.
        var flush = new CameraOptions();
        foreach (int width in new[] { 301, 777, 129, 999, 480 })
            flush = CameraPlacement.Resize(flush, canvas, new(CameraEdge.End, CameraEdge.End), width, width / 2);
        Assert.Equal(1 - flush.Width, flush.X);
        Assert.Equal(1 - flush.Height, flush.Y);
        var tooSmall = CameraPlacement.Resize(flush, canvas, new(CameraEdge.End, CameraEdge.End), 1, 1);
        Assert.Equal((CameraOptions.MinimumSize, CameraOptions.MinimumSize), (tooSmall.Width, tooSmall.Height));
        var tooBig = CameraPlacement.Resize(flush, canvas, new(CameraEdge.Start, CameraEdge.Start), 99999, 99999);
        Assert.Equal((0d, 0d, 1d, 1d), (tooBig.X, tooBig.Y, tooBig.Width, tooBig.Height));
    }

    [Fact]
    public void Dragging_snaps_to_corners_and_centre_and_otherwise_settles_on_whole_pixels()
    {
        var canvas = new CameraCanvas(1920, 1080);
        var camera = CameraPlacement.Resize(new CameraOptions(), canvas, new(CameraEdge.End, CameraEdge.End), 480, 270);
        const double snapX = 8d / 460, snapY = 8d / 259;
        var corner = CameraPlacement.MoveTo(camera, canvas, .01, -.5, snapX, snapY);
        Assert.Equal((0d, 0d), (corner.X, corner.Y));
        corner = CameraPlacement.MoveTo(camera, canvas, 5, .745, snapX, snapY);
        Assert.Equal((1 - camera.Width, 1 - camera.Height), (corner.X, corner.Y));
        var centre = CameraPlacement.MoveTo(camera, canvas, .376, .38, snapX, snapY);
        Assert.Equal(new CameraAnchor(CameraEdge.Center, CameraEdge.Center), CameraPlacement.Anchor(centre, canvas));
        var free = CameraPlacement.MoveTo(camera, canvas, .1234567, .6, snapX, snapY);
        Assert.Equal(237, free.X * 1920, 7);
        var anchor = CameraPlacement.Anchor(free, canvas);
        Assert.Equal(new CameraAnchor(CameraEdge.Start, CameraEdge.End), anchor);
        Assert.Equal((1 - free.Height - free.Y) * 1080, Math.Round((1 - free.Height - free.Y) * 1080), 7);
        AssertEngineSafe(free, canvas);
        var invalid = CameraPlacement.MoveTo(camera, canvas, double.NaN, double.PositiveInfinity, snapX, snapY);
        Assert.Equal((0d, 0d), (invalid.X, invalid.Y));
    }

    [Fact]
    public void Corner_resize_holds_the_anchored_edges_and_respects_limits()
    {
        var canvas = new CameraCanvas(1920, 1080);
        var camera = new CameraOptions();
        var bottomRight = new CameraAnchor(CameraEdge.End, CameraEdge.End);
        var grown = CameraPlacement.SizeTo(camera, canvas, bottomRight, .5, .4);
        Assert.Equal((.5, .4), (grown.Width, grown.Height));
        Assert.Equal((1 - grown.Width, 1 - grown.Height), (grown.X, grown.Y));
        var inset = CameraPlacement.Place(camera, canvas, new(CameraEdge.Start, CameraEdge.Start), 192, 108);
        var limited = CameraPlacement.SizeTo(inset, canvas, new(CameraEdge.Start, CameraEdge.Start), 4, 4);
        Assert.Equal(inset.X, limited.X, 12);
        Assert.Equal(inset.Y, limited.Y, 12);
        Assert.Equal((.9, .9), (Math.Round(limited.Width, 9), Math.Round(limited.Height, 9)));
        var smallest = CameraPlacement.SizeTo(camera, canvas, bottomRight, -3, double.NaN);
        Assert.Equal(CameraOptions.MinimumSize, smallest.Width);
        AssertEngineSafe(smallest, canvas);
    }

    [Fact]
    public void Canvas_follows_the_recorder_area_and_output_size_arithmetic()
    {
        Assert.Equal(new CameraCanvas(3440, 1440), CameraCanvas.From(3440, 1440, "", 0));
        var area = RecordingPresets.Area(3440, 1440, "16:9");
        var output = RecordingPresets.OutputSize(area.Width, area.Height, 1080);
        Assert.Equal(new CameraCanvas(output.Width, output.Height), CameraCanvas.From(3440, 1440, "16:9", 1080));
        Assert.Equal(CameraCanvas.Reference, CameraCanvas.From(0, 0, null, 0));
    }

    [Fact]
    public void Random_edits_stay_accepted_by_the_recorder_and_survive_a_settings_reload()
    {
        var random = new Random(20261201);
        var settings = new AppSettings { Camera = new CameraOptions { DeviceId = "fixture", DeviceName = "Fixture" } };
        for (int i = 0; i < 4000; i++)
        {
            var canvas = Canvases[random.Next(Canvases.Length)];
            var before = settings.Camera;
            var anchor = Anchors().ElementAt(random.Next(9));
            var next = random.Next(5) switch
            {
                0 => CameraPlacement.Place(before, canvas, anchor, random.Next(-3000, 3000), random.Next(-2000, 2000)),
                1 => CameraPlacement.Resize(before, canvas, anchor, random.Next(-10, 5000), random.Next(-10, 3000)),
                2 => CameraPlacement.Preset(before, anchor, random.NextDouble()),
                3 => CameraPlacement.MoveTo(before, canvas, random.NextDouble() * 1.4 - .2, random.NextDouble() * 1.4 - .2, .02, .03),
                _ => CameraPlacement.SizeTo(before, canvas, anchor, random.NextDouble() * 1.2, random.NextDouble() * 1.2),
            };
            AssertEngineSafe(next, canvas);
            // A layout edit never needs a device listing and is never rejected as malformed.
            Assert.False(Recorder.CameraNeedsInventory(before, next));
            Assert.True(Recorder.ChangeCameraPreferences(settings, before, next, null,
                value => { settings.Camera = value; return true; }).Accepted);
            if (i % 400 != 0) continue;
            var restored = AppSettings.Parse(settings.ToJson()).Camera;
            Assert.Equal(settings.Camera, restored);
            Assert.Equal(CameraPlacement.Pixels(settings.Camera, canvas), CameraPlacement.Pixels(restored, canvas));
        }
    }
}
