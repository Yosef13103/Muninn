using System.Diagnostics;
using System.Text.Json;
using Muninn.Recording;

namespace Muninn.Tests;

// Recovery acts only on files the storage could have created. Every case builds its own synthetic folder tree under a
// disposable temp directory; no capture, user media, profile or recording folder is read or written.
public sealed class FullRecordingStorageTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "muninn-fullstore-" + Guid.NewGuid().ToString("N"));
    private readonly string journal;
    private readonly string recordings;
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 14, 3, 11, TimeSpan.Zero);

    public FullRecordingStorageTests()
    {
        journal = Path.Combine(root, "journal");
        recordings = Path.Combine(root, "Recordings");
        Directory.CreateDirectory(recordings);
    }

    private readonly List<string> links = [];

    public void Dispose()
    {
        // A link is removed as a link first, so deleting the tree can never reach through it.
        foreach (var link in links)
            try { if (Directory.Exists(link)) Directory.Delete(link, false); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try { Directory.Delete(root, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private FullRecordingStorage Storage(string? folder = null) => new(() => folder ?? recordings, journal);

    private string Name(string stem = "Muninn Recording 2026-12-20 14-03-11") => Path.Combine(recordings, stem + ".mkv");

    private static byte[] Matroska(int bytes)
    {
        var data = new byte[bytes];
        data[0] = 0x1A; data[1] = 0x45; data[2] = 0xDF; data[3] = 0xA3;
        return data;
    }

    // A journal exactly as the storage writes it.
    private FullRecordingStorage.JournalEntry Journal(FullRecordingStorage storage, string final)
    {
        var entry = new FullRecordingStorage.JournalEntry(final, Start, 3, 1);
        storage.WriteJournal(entry);
        return entry;
    }

    // A journal written by something else: any name, any content.
    private string Forge(string fileName, object content)
    {
        Directory.CreateDirectory(journal);
        var path = Path.Combine(journal, fileName);
        File.WriteAllText(path, content as string ?? JsonSerializer.Serialize(content));
        return path;
    }

    private int Journals() => Directory.Exists(journal) ? Directory.EnumerateFiles(journal, "*.json").Count() : 0;

    [Fact]
    public void An_owned_interrupted_part_becomes_a_visible_unverified_partial_and_is_reported_once()
    {
        var storage = Storage();
        var final = Name();
        Journal(storage, final);
        File.WriteAllBytes(final + ".part", Matroska(4096));
        var report = storage.RecoverInterrupted();
        var found = Assert.Single(report.Recovered);
        Assert.Equal(0, report.Unresolved);
        Assert.False(found.Verified);                                       // a crash never produces a verified file
        Assert.Equal(FullRecordingStorage.RecoveredKind.UnverifiedPartial, found.Kind);
        Assert.EndsWith("(recovered partial).mkv", found.Path);
        Assert.Equal(4096, new FileInfo(found.Path).Length);
        Assert.False(File.Exists(final + ".part"));
        Assert.False(File.Exists(final));                                   // never promoted to the real name
        Assert.Equal(0, Journals());
        Assert.Empty(storage.RecoverInterrupted().Recovered);
    }

    [Fact]
    public void Bytes_that_are_not_matroska_are_kept_as_they_are_and_never_renamed_to_mkv()
    {
        var storage = Storage();
        var final = Name();
        Journal(storage, final);
        File.WriteAllBytes(final + ".part", [1, 2, 3, 4, 5, 6, 7, 8]);
        var found = Assert.Single(storage.RecoverInterrupted().Recovered);
        Assert.Equal(FullRecordingStorage.RecoveredKind.UnrecognizedBytes, found.Kind);
        Assert.Equal(final + ".part", found.Path);
        Assert.Equal(8, new FileInfo(final + ".part").Length);
        Assert.Empty(Directory.EnumerateFiles(recordings, "*.mkv"));
    }

    [Fact]
    public void A_journal_naming_a_file_outside_the_recordings_folder_moves_nothing()
    {
        var elsewhere = Path.Combine(root, "Elsewhere");
        Directory.CreateDirectory(elsewhere);
        var victim = Path.Combine(elsewhere, "Muninn Recording 2026-12-20 14-03-11.mkv");
        File.WriteAllBytes(victim + ".part", Matroska(512));
        var storage = Storage();
        var path = Forge(FullRecordingStorage.JournalName(victim), new FullRecordingStorage.JournalEntry(victim, Start, 3, 1));
        var report = storage.RecoverInterrupted();
        Assert.Empty(report.Recovered);
        Assert.Equal(1, report.Unresolved);
        Assert.True(File.Exists(victim + ".part"));                         // untouched
        Assert.True(File.Exists(path));                                     // evidence kept
        Assert.Empty(Directory.EnumerateFiles(elsewhere, "*.mkv"));
    }

    [Theory]
    [InlineData("traversal")]
    [InlineData("subfolder")]
    [InlineData("wrongname")]
    [InlineData("wrongextension")]
    [InlineData("relative")]
    [InlineData("stream")]
    public void A_journal_path_that_this_storage_could_not_have_written_is_never_acted_on(string kind)
    {
        Directory.CreateDirectory(Path.Combine(recordings, "sub"));
        var good = "Muninn Recording 2026-12-20 14-03-11";
        var final = kind switch
        {
            "traversal" => Path.Combine(recordings, "sub", "..", good + ".mkv"),
            "subfolder" => Path.Combine(recordings, "sub", good + ".mkv"),
            "wrongname" => Path.Combine(recordings, "My holiday.mkv"),
            "wrongextension" => Path.Combine(recordings, good + ".mp4"),
            "relative" => good + ".mkv",
            _ => Path.Combine(recordings, good + ".mkv:evil"),
        };
        File.WriteAllBytes(Path.Combine(recordings, "My holiday.mkv.part"), Matroska(64));
        File.WriteAllBytes(Path.Combine(recordings, good + ".mkv.part"), Matroska(64));
        File.WriteAllBytes(Path.Combine(recordings, "sub", good + ".mkv.part"), Matroska(64));
        Forge(FullRecordingStorage.JournalName(final), new FullRecordingStorage.JournalEntry(final, Start, 3, 1));
        var report = Storage().RecoverInterrupted();
        Assert.Empty(report.Recovered);
        Assert.Equal(1, report.Unresolved);
        Assert.Equal(0, Directory.EnumerateFiles(recordings, "*(recovered*", SearchOption.AllDirectories).Count());
        Assert.Equal(3, Directory.EnumerateFiles(recordings, "*.part", SearchOption.AllDirectories).Count());
        Assert.Equal(1, Journals());
    }

    [Fact]
    public void A_journal_with_an_unexpected_version_hash_or_content_is_left_alone()
    {
        var final = Name();
        File.WriteAllBytes(final + ".part", Matroska(256));
        var entry = new FullRecordingStorage.JournalEntry(final, Start, 3, 1);
        Forge(FullRecordingStorage.JournalName(final), entry with { Version = 2 });                 // newer or older writer
        Forge("0123456789ABCDEF01234567.json", entry);                                                // does not match its own hash
        Forge("garbage.json", "{ not json");
        Forge("empty.json", "");
        var other = Name("Muninn Recording 2026-12-20 14-03-14");
        Forge(FullRecordingStorage.JournalName(other), new FullRecordingStorage.JournalEntry(other, Start, 0, 1));   // no capture epoch
        Forge("huge.json", new string(' ', 64 * 1024) + "{}");
        var report = Storage().RecoverInterrupted();
        Assert.Empty(report.Recovered);
        Assert.Equal(6, report.Unresolved);
        Assert.Equal(6, Journals());
        Assert.True(File.Exists(final + ".part"));
        Assert.Equal(256, new FileInfo(final + ".part").Length);
    }

    [Fact]
    public void Two_candidates_for_one_recording_are_both_kept_and_the_journal_is_not_dropped()
    {
        var storage = Storage();
        var final = Name();
        Journal(storage, final);
        File.WriteAllBytes(final, Matroska(900));
        File.WriteAllBytes(final + ".part", Matroska(300));
        var report = storage.RecoverInterrupted();
        Assert.Empty(report.Recovered);
        Assert.Equal(1, report.Unresolved);
        Assert.Equal(900, new FileInfo(final).Length);
        Assert.Equal(300, new FileInfo(final + ".part").Length);
        Assert.Equal(1, Journals());
    }

    [Fact]
    public void A_finished_file_only_loses_its_journal_and_an_empty_part_is_the_only_thing_ever_deleted()
    {
        var storage = Storage();
        var finished = Name();
        Journal(storage, finished);
        File.WriteAllBytes(finished, Matroska(777));
        var empty = Name("Muninn Recording 2026-12-20 14-03-12");
        Journal(storage, empty);
        File.WriteAllBytes(empty + ".part", []);
        var absent = Name("Muninn Recording 2026-12-20 14-03-13");
        Journal(storage, absent);
        var report = storage.RecoverInterrupted();
        Assert.Empty(report.Recovered);
        Assert.Equal(0, report.Unresolved);
        Assert.Equal(777, new FileInfo(finished).Length);
        Assert.False(File.Exists(empty + ".part"));
        Assert.Equal(0, Journals());
    }

    [Fact]
    public void A_name_taken_in_the_meantime_gets_a_numbered_recovery_name_and_never_overwrites()
    {
        var storage = Storage();
        var final = Name();
        Journal(storage, final);
        File.WriteAllBytes(final + ".part", Matroska(100));
        var taken = Name("Muninn Recording 2026-12-20 14-03-11 (recovered partial)");
        File.WriteAllBytes(taken, [9, 9, 9]);
        var found = Assert.Single(storage.RecoverInterrupted().Recovered);
        Assert.EndsWith("(recovered partial 2).mkv", found.Path);
        Assert.Equal(3, new FileInfo(taken).Length);
        Assert.Equal(100, new FileInfo(found.Path).Length);
    }

    [Fact]
    public void A_missing_recordings_folder_decides_nothing()
    {
        var storage = Storage();
        var final = Name();
        Journal(storage, final);
        File.WriteAllBytes(final + ".part", Matroska(64));
        Directory.Move(recordings, recordings + "-away");                  // an unplugged or renamed location
        var report = storage.RecoverInterrupted();
        Assert.Empty(report.Recovered);
        Assert.Equal(1, report.Unresolved);
        Assert.Equal(1, Journals());
        Assert.True(File.Exists(Path.Combine(recordings + "-away", Path.GetFileName(final) + ".part")));
    }

    [Fact]
    public void A_changed_clips_folder_leaves_the_old_folders_journals_untouched()
    {
        var old = Storage();
        var final = Name();
        Journal(old, final);
        File.WriteAllBytes(final + ".part", Matroska(64));
        var moved = Path.Combine(root, "NewClips", "Recordings");
        Directory.CreateDirectory(moved);
        var report = Storage(moved).RecoverInterrupted();
        Assert.Empty(report.Recovered);
        Assert.Equal(1, report.Unresolved);
        Assert.True(File.Exists(final + ".part"));
        Assert.Equal(1, Journals());
    }

    [Fact]
    public void A_recordings_folder_that_is_a_link_or_a_part_file_that_is_a_link_is_never_followed()
    {
        // Real link to a synthetic folder, created only inside this test's own temp tree.
        var outside = Path.Combine(root, "Outside");
        Directory.CreateDirectory(outside);
        var linkedRoot = Path.Combine(root, "LinkedRecordings");
        links.Add(linkedRoot);
        if (!TryLinkDirectory(linkedRoot, outside)) return;               // links unavailable here: nothing to prove
        var final = Path.Combine(linkedRoot, "Muninn Recording 2026-12-20 14-03-11.mkv");
        var storage = Storage(linkedRoot);
        File.WriteAllBytes(Path.Combine(outside, "Muninn Recording 2026-12-20 14-03-11.mkv.part"), Matroska(64));
        storage.WriteJournal(new(final, Start, 3, 1));
        var report = storage.RecoverInterrupted();
        Assert.Empty(report.Recovered);
        Assert.Equal(1, report.Unresolved);
        Assert.True(File.Exists(Path.Combine(outside, "Muninn Recording 2026-12-20 14-03-11.mkv.part")));
        Assert.Empty(Directory.EnumerateFiles(outside, "*recovered*"));
        Assert.Throws<IOException>(() => storage.Allocate(Start));          // and it never records through the link
    }

    [Fact]
    public void A_part_file_that_is_a_symbolic_link_is_left_in_place()
    {
        var storage = Storage();
        var final = Name();
        Journal(storage, final);
        var target = Path.Combine(root, "precious.bin");
        File.WriteAllBytes(target, Matroska(64));
        try { File.CreateSymbolicLink(final + ".part", target); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException) { return; }
        var report = storage.RecoverInterrupted();
        Assert.Empty(report.Recovered);
        Assert.Equal(1, report.Unresolved);
        Assert.True(File.Exists(target));
        Assert.Equal(64, new FileInfo(target).Length);
        Assert.NotNull(new FileInfo(final + ".part").LinkTarget);
        Assert.Equal(1, Journals());
        Assert.Equal(final + ".part", storage.KeepPartial(final));          // KeepPartial refuses to move or remove it too
        Assert.NotNull(new FileInfo(final + ".part").LinkTarget);
    }

    [Fact]
    public void Allocate_never_hands_out_a_name_a_part_file_or_a_dangling_link_already_holds()
    {
        var storage = Storage();
        var first = storage.Allocate(Start);
        File.WriteAllBytes(first + ".part", [1]);
        var second = storage.Allocate(Start);
        Assert.NotEqual(first, second);
        Assert.Equal(recordings, Path.GetDirectoryName(second));
        try { File.CreateSymbolicLink(second, Path.Combine(root, "missing-target")); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException) { return; }
        Assert.NotEqual(second, storage.Allocate(Start));
    }

    private static bool TryLinkDirectory(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return new DirectoryInfo(link).LinkTarget != null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException) { }
        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            process.WaitForExit(10_000);
            return new DirectoryInfo(link).Exists && new DirectoryInfo(link).LinkTarget != null;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return false; }
    }
}
