using System.Reflection;
using System.Windows.Controls;
using QuickClip.Library;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

/// <summary>
/// A fresh profile has no clips folder yet. The Gallery must open empty ("No clips yet") instead of
/// failing with "Couldn't load clips", but only the profile default may be created: a configured folder
/// that went missing (removed drive, deleted share) must stay unavailable rather than be silently recreated.
/// </summary>
[Collection("Exclusive profile settings")]
public sealed class DefaultClipsFolderInitializationTests
{
    [Fact]
    public async Task Fresh_profile_gallery_loads_empty_and_creates_only_the_default_clips_folder()
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(AppProfile.UsesDefaultDataRoot);
        var settings = AppSettings.Current;
        var previous = (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex);
        string clips = AppProfile.ClipsDirectory;
        try
        {
            if (Directory.Exists(clips)) Directory.Delete(clips, recursive: true);
            settings.ClipsFolder = clips;
            settings.AdditionalClipSources = [];
            settings.LibraryExclusions = [];
            settings.EnableLibraryIndex = true;
            Assert.False(Directory.Exists(clips));

            var library = LibraryPageService.ForPersonalLibrary(new SessionMediaRegistry(), reconcileOnFirstLoad: true);
            var page = await library.PageAsync(new(0, 100, "", true, false), 0, default);

            Assert.Empty(page.Items);
            Assert.True(Directory.Exists(clips), "The default clips folder was not initialized.");
            Assert.Equal(new[] { clips }, LibraryPageService.EligibleRoots(settings));
        }
        finally
        {
            (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex) = previous;
        }
    }

    [Fact]
    public Task Fresh_profile_native_gallery_shows_no_clips_yet_instead_of_the_load_error() => NativeOverlayTests.Sta(async () =>
    {
        Assert.True(AppSettings.SaveDisabled);
        Assert.False(NativeWindow.LiveRecorderAllowed);
        var settings = AppSettings.Current;
        var previous = (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex);
        string clips = AppProfile.ClipsDirectory;
        NativeWindow? window = null;
        try
        {
            if (Directory.Exists(clips)) Directory.Delete(clips, recursive: true);
            settings.ClipsFolder = clips;
            settings.AdditionalClipSources = [];
            settings.LibraryExclusions = [];
            settings.EnableLibraryIndex = true;

            window = new NativeWindow();
            typeof(NativeWindow).GetField("libraryReady", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
            await window.RefreshAsync(true);

            var list = (ListBox)window.FindName("GalleryList");
            var empty = Assert.Single(list.Items.Cast<NativeGalleryRow>(), row => row.Kind == "empty");
            Assert.Equal("No clips yet", empty.Label);
            Assert.True(Directory.Exists(clips));
        }
        finally
        {
            if (window != null) typeof(NativeWindow).GetMethod("DisposeWindow", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex) = previous;
        }
    });

    [Fact]
    public void A_missing_non_default_folder_is_not_created_and_stays_unavailable()
    {
        Assert.True(AppSettings.SaveDisabled);
        var settings = AppSettings.Current;
        var previous = (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex);
        var scratch = Directory.CreateTempSubdirectory("muninn-default-clips-");
        try
        {
            string missing = Path.Combine(scratch.FullName, "gone");
            settings.ClipsFolder = missing;
            settings.AdditionalClipSources = [];
            settings.EnableLibraryIndex = true;

            Assert.Empty(LibraryPageService.EligibleRoots(settings) ?? []);
            Assert.False(Directory.Exists(missing));
        }
        finally
        {
            (settings.ClipsFolder, settings.AdditionalClipSources, settings.LibraryExclusions, settings.EnableLibraryIndex) = previous;
            scratch.Delete(recursive: true);
        }
    }
}
