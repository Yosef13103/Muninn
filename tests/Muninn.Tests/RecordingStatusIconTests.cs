using Muninn.Recording;
using Muninn.Shell;

namespace Muninn.Tests;

public sealed class RecordingStatusIconTests
{
    [Theory]
    [InlineData(false, false, RecordingMode.Off, 0)]
    [InlineData(true, false, RecordingMode.Armed, 1)]
    [InlineData(true, false, RecordingMode.Recovering, 1)]
    [InlineData(true, true, RecordingMode.GameTriggered, 2)]
    [InlineData(true, true, RecordingMode.ManualDesktop, 3)]
    [InlineData(false, true, RecordingMode.ManualDesktop, 0)]
    public void Badge_tracks_master_and_actual_capture(bool enabled, bool running, RecordingMode mode, int expected)
    {
        var state = new RecorderState(running, null, "", [], []) { Mode = mode };
        Assert.Equal((RecordingBadge)expected, RecordingStatusIcon.From(enabled, state));
        Assert.Equal(RecordingBadge.Manual, RecordingStatusIcon.From(enabled, state, FullRecordingPhase.Recording));
        Assert.Equal((RecordingBadge)expected, RecordingStatusIcon.From(enabled, state, FullRecordingPhase.Saved));
    }
    [Fact]
    public Task Personal_window_and_tray_icons_fill_the_canvas_at_every_shell_size()=>NativeOverlayTests.Sta(()=>{
        if(!AppProfile.IsPersonal)return Task.CompletedTask;
        foreach(var badge in Enum.GetValues<RecordingBadge>())
        {
            if (badge == RecordingBadge.Off) Assert.Null(RecordingStatusIcon.Overlay(badge));
            else Assert.NotNull(RecordingStatusIcon.Overlay(badge));
            var window=Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(RecordingStatusIcon.StatusIcon(badge));
            Assert.Equal(256,window.PixelWidth);Assert.Equal(256,window.PixelHeight);
            Assert.True(window.IsFrozen);
            Assert.Same(window,RecordingStatusIcon.StatusIcon(badge));
            foreach(int size in new[]{16,20,24,32,40,48,64,256})
            {
                var icon=Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(RecordingStatusIcon.StatusIcon(badge,size));
                Assert.Equal(size,icon.PixelWidth);Assert.Equal(size,icon.PixelHeight);
                var bounds=RecordingStatusIcon.VisibleBounds(icon);
                Assert.True(bounds.Width>=size-1&&bounds.Height>=size-1,$"{badge} {size}: {bounds}");
                Assert.Same(icon,RecordingStatusIcon.StatusIcon(badge,size));
            }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void Personal_state_and_overlay_icons_decode_distinct_verified_embedded_assets()
    {
        if (!AppProfile.IsPersonal) return;
        var hashes = new HashSet<string>();
        foreach(var badge in Enum.GetValues<RecordingBadge>())
        {
            if (badge == RecordingBadge.Manual) continue; // Generated vector, no embedded ICO.
            foreach(bool overlay in new[]{false,true})
            {
                var icon=Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(RecordingStatusIcon.BrandIcon(badge,overlay));
                Assert.True(icon.IsFrozen);
                Assert.True(icon.PixelWidth>=16);
                Assert.True(icon.PixelHeight>=16);
                string name="Muninn.Brand."+(overlay?"overlay-":"state-")+badge.ToString().ToLowerInvariant()+".ico";
                using var stream=typeof(RecordingStatusIcon).Assembly.GetManifestResourceStream(name);
                Assert.NotNull(stream);
                Assert.True(hashes.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))));
            }
        }
    }
}
