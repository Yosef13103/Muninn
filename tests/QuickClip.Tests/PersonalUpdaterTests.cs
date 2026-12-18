using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Library;
using QuickClip.Updates;

namespace QuickClip.Tests;

public sealed class PersonalUpdaterTests : IDisposable
{
    private readonly string _scratch = Directory.CreateTempSubdirectory("quickclip-personal-update-").FullName;
    private static readonly IProgress<double> Progress = new Sink();

    [Fact]
    public void Shipped_personal_132_requires_a_newer_legacy_bridge_on_the_original_feed()
    {
        var old = new AppVersion(1, 3, 2, null);
        string Feed(string repo, string tag, string stem) => JsonSerializer.Serialize(new[] { new
        {
            tag_name = tag, draft = false, prerelease = false,
            html_url = $"https://github.com/{repo}/releases/tag/{tag}",
            assets = new[] { "-setup.exe", "-win-x64.zip" }.Select(suffix => new
            {
                name = stem + suffix, size = 4096, digest = "sha256:" + new string('A', 64),
                browser_download_url = $"https://github.com/{repo}/releases/download/{tag}/{stem}{suffix}"
            })
        }});
        const string repo = "Yosef13103/QuickClip";
        Assert.Null(Updater.PickPersonalUpdate(Feed(repo, "personal-v1.3.2", "QuickClip-Personal-1.3.2"), old));
        Assert.Null(Updater.PickPersonalUpdate(Feed(MuninnReleaseFeed.Repository, "v2.0.0", "Muninn-2.0.0"), old));
        var wrong = Updater.PickPersonalUpdate(Feed(MuninnReleaseFeed.Repository, "personal-v1.3.3", "QuickClip-Personal-1.3.3"), old);
        Assert.NotNull(wrong);
        Assert.Null(wrong.Setup);
        Assert.Null(wrong.Portable);
        string bridge = Feed(repo, "personal-v1.3.3", "QuickClip-Personal-1.3.3");
        var candidate = Updater.PickPersonalUpdate(bridge, old);
        Assert.NotNull(candidate?.Setup);
        Assert.NotNull(candidate.Portable);
        Assert.Null(MuninnReleaseFeed.Pick(bridge, old));
    }

    [Theory]
    [InlineData("missing digest")]
    [InlineData("wrong digest")]
    [InlineData("wrong header length")]
    [InlineData("interrupted")]
    [InlineData("overlong body")]
    public async Task Invalid_downloads_leave_no_executable_or_partial_file(string failure)
    {
        byte[] bytes = [1, 2, 3];
        long size = failure is "interrupted" ? 4 : failure is "overlong body" ? 2 : 3;
        string? hash = failure switch
        {
            "missing digest" => null,
            "wrong digest" => new string('0', 64),
            _ => Convert.ToHexString(SHA256.HashData(bytes))
        };
        using var client = new HttpClient(new ResponseHandler(bytes, failure is "wrong header length" ? 9 : size));
        string path = Path.Combine(_scratch, "setup.exe");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Updater.StagePersonalDownloadAsync(client,
            new("https://example.test/setup.exe", size, hash), path, Progress, CancellationToken.None));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_scratch));
    }

    [Fact]
    public async Task Personal_portable_download_stays_an_archive_even_with_a_traversal_entry()
    {
        using var data = new MemoryStream();
        using (var archive = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var payload = archive.CreateEntry("../outside.exe").Open();
            payload.WriteByte(123);
        }
        byte[] bytes = data.ToArray();
        var asset = new ReleaseAsset("https://example.test/portable.zip", bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)));
        using var client = new HttpClient(new ResponseHandler(bytes, bytes.LongLength));
        string path = Path.Combine(_scratch, "portable.zip");
        Assert.Equal(path, await Updater.StagePersonalDownloadAsync(client, asset, path, Progress, CancellationToken.None));
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(_scratch)));
    }

    [Theory]
    [InlineData(true, false, false, "export")]
    [InlineData(false, true, false, "export")]
    [InlineData(false, false, true, "clip")]
    public void Installation_waits_for_active_exports_and_saves(bool editor, bool montage, bool saving, string message)
    {
        Assert.Contains(message, PersonalInstaller.ShutdownBlock(editor, montage, saving)!);
        Assert.Null(PersonalInstaller.ShutdownBlock(false, false, false));
    }

    [Theory]
    [InlineData(false, true, true, "disabled")]
    [InlineData(true, false, true, "registered")]
    [InlineData(true, true, false, "inventory")]
    [InlineData(true, true, true, null)]
    public void Automatic_install_block_explains_ineligible_layout(bool enabled, bool registered, bool inventory, string? expected)
    {
        string? reason = PersonalInstaller.GetAutomaticInstallBlock(enabled, registered, inventory);
        if (expected == null) Assert.Null(reason);
        else Assert.Contains(expected, reason!);
    }

    [Theory]
    [InlineData(false, null, false, "Portable")]
    [InlineData(true, "inventory missing", false, "inventory missing")]
    [InlineData(true, null, false, "protocol")]
    [InlineData(true, null, true, null)]
    public void Manual_fallback_preserves_package_type_and_reason(bool setup, string? block, bool handoff, string? expected)
    {
        string? reason = PersonalInstaller.ManualFallbackReason(setup, block, handoff);
        if (expected == null) Assert.Null(reason);
        else Assert.Contains(expected, reason!);
    }

    [Theory]
    [InlineData(@"C:\Users\Test User\AppData\Local\QuickClip Personal\updates\abc\QuickClip-Personal-1.2.1-setup.exe")]
    [InlineData(@"E:\Alternate Drive\staged package.zip")]
    public void Explorer_select_switch_quotes_only_the_path(string path)
    {
        var start = PersonalInstaller.CreatePackageRevealStartInfo(path);
        Assert.Equal($"/select,\"{path}\"", start.Arguments);
        Assert.Empty(start.ArgumentList);
        Assert.True(start.UseShellExecute);
        Assert.Equal("explorer.exe", Path.GetFileName(start.FileName), ignoreCase: true);
    }

    [Theory]
    [InlineData("relative.exe")]
    [InlineData("C:\\invalid\"name.exe")]
    public void Explorer_reveal_rejects_invalid_package_paths(string path) =>
        Assert.Throws<ArgumentException>(() => PersonalInstaller.CreatePackageRevealStartInfo(path));

    [Fact]
    public void Isolated_or_upstream_profile_cannot_apply_a_personal_update()
    {
        if (AppProfile.IsPersonal) Assert.False(Updater.IsEnabled); // test assembly uses an isolated profile
        Assert.False(PersonalInstaller.CanApply);
    }

    [Fact]
    public async Task Worker_requires_permission_and_a_clean_exit()
    {
        await RunWorkerFixtureAsync("""
            $commit = Join-Path $Scratch 'commit'
            try {
                Confirm-ApprovedExit 0 $commit
                throw 'An unapproved exit was accepted'
            } catch {
                if ($_.Exception.Message -notlike '*approved shutdown*') { throw }
            }
            [IO.File]::WriteAllText($commit, '')
            try {
                Confirm-ApprovedExit 3 $commit
                throw 'An abnormal exit was accepted'
            } catch {
                if ($_.Exception.Message -notlike '*approved shutdown*') { throw }
            }
            Confirm-ApprovedExit 0 $commit
            """);
    }

    [Fact]
    public async Task Worker_rejects_a_redirected_owned_directory()
    {
        await RunWorkerFixtureAsync("""
            $root = Join-Path $Scratch 'app'
            $outside = Join-Path $Scratch 'external'
            $null = [IO.Directory]::CreateDirectory($root)
            $null = [IO.Directory]::CreateDirectory($outside)
            [IO.File]::WriteAllLines((Join-Path $root 'quickclip-install-files.txt'), @('Muninn.exe', 'ffmpeg\ffmpeg.exe'))
            [IO.File]::WriteAllText((Join-Path $root 'unins000.exe'), 'fixture')
            [IO.File]::WriteAllText((Join-Path $outside 'ffmpeg.exe'), 'unchanged')
            $link = Join-Path $root 'ffmpeg'
            $null = New-Item -ItemType Junction -Path $link -Target $outside
            try {
                try {
                    $null = Read-OwnedFiles $root
                    throw 'Followed a redirected installer directory'
                } catch {
                    if ($_.Exception.Message -notlike '*redirected path*') { throw }
                }
                if ([IO.File]::ReadAllText((Join-Path $outside 'ffmpeg.exe')) -ne 'unchanged') { throw 'External fixture changed' }
            } finally { [IO.Directory]::Delete($link) }
            """);
    }

    [Fact]
    public async Task Worker_wait_requires_the_correct_process_and_actual_exit()
    {
        string fixture = """
            $ready = Join-Path $Scratch 'ready'
            $started = Join-Path $Scratch 'child-started'
            $command = "[IO.File]::WriteAllText('" + $started.Replace("'", "''") + "',''); while (![IO.File]::Exists('" + $ready.Replace("'", "''") + "')) { Start-Sleep -Milliseconds 50 }; exit 13"
            $psi = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSHOME 'powershell.exe'))
            $psi.UseShellExecute = $false
            $psi.CreateNoWindow = $true
            $psi.Arguments = '-NoProfile -NonInteractive -EncodedCommand ' + [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
            $child = [Diagnostics.Process]::Start($psi)
            try {
                # Process.MainModule may be empty before the child has initialized.
                # Wait for actual child execution, not an arbitrary startup delay.
                $deadline = [DateTime]::UtcNow.AddSeconds(10)
                while (![IO.File]::Exists($started)) {
                    if ($child.HasExited -or [DateTime]::UtcNow -ge $deadline) { throw 'Fixture child did not start' }
                    Start-Sleep -Milliseconds 20
                }
                $child.Refresh()
                $start = $child.StartTime.ToFileTimeUtc()
                $exe = $child.MainModule.FileName
                if (!$exe -or $exe -ine $psi.FileName) { throw 'Fixture child executable identity did not settle' }
                try {
                    $null = Wait-ForQuickClipExit $child.Id ($start - 1) $exe $ready 100
                    throw 'Wrong process start was accepted'
                } catch {
                    if ($_.Exception.Message -notlike '*process changed*') { throw }
                }
                if ([IO.File]::Exists($ready)) { throw 'Invalid parent signaled ready' }
                try {
                    $null = Wait-ForQuickClipExit $child.Id $start (Join-Path $Scratch 'wrong.exe') $ready 100
                    throw 'Wrong process executable was accepted'
                } catch {
                    if ($_.Exception.Message -notlike '*process changed*') { throw }
                }
                if ([IO.File]::Exists($ready)) { throw 'Invalid executable signaled ready' }
                try {
                    $null = Wait-ForQuickClipExit $child.Id $start $exe (Join-Path $Scratch 'ready-timeout') 10
                    throw 'Process was treated as exited while running'
                } catch {
                    if ($_.Exception.Message -notlike '*did not exit*') { throw }
                }
                $exitCode = Wait-ForQuickClipExit $child.Id $start $exe $ready 30000
                if ($exitCode -ne 13) { throw "Expected exit code 13, got $exitCode" }
            } finally {
                if (!$child.HasExited) { $child.Kill() }
                $child.Dispose()
            }
            """;
        await RunWorkerFixtureAsync(fixture);
    }

    [Fact]
    public async Task Failed_install_restores_files_and_interrupted_recovery_leaves_a_retry_marker()
    {
        if (!AppProfile.IsPersonal) return;
        string fixture = """
            $root = Join-Path $Scratch 'nondefault installation'
            $backup = Join-Path $Scratch 'backup'
            $pending = Join-Path $Scratch 'pending'
            $null = [IO.Directory]::CreateDirectory($root)
            $exe = Join-Path $root 'Muninn.exe'
            [IO.File]::Copy($Application, $exe)
            [IO.File]::WriteAllText((Join-Path $root 'unins000.exe'), 'uninstall test fixture')
            $data = Join-Path $root 'runtime.dll'
            [IO.File]::WriteAllText($data, 'old runtime')
            $inventory = Join-Path $root 'quickclip-install-files.txt'
            [IO.File]::WriteAllLines($inventory, @('Muninn.exe', 'runtime.dll'))
            $script:registrationRestored = $false
            try {
                Invoke-InstallTransaction $root $backup $pending 'test' $Version '99.0.0' {
                    if (![IO.File]::Exists($pending)) { throw 'Setup started without a recovery marker' }
                    [IO.File]::WriteAllText($exe, 'partially written exe')
                    [IO.File]::Delete($data)
                    throw 'Synthetic setup failure'
                } { $script:registrationRestored = $true }
                throw 'The transaction reported success'
            } catch {
                if ($_.Exception.Message -notlike 'Synthetic setup failure*previous installation was restored*') { throw }
            }
            if (!$script:registrationRestored -or [IO.File]::Exists($pending) -or [IO.File]::ReadAllText($data) -ne 'old runtime') {
                throw 'Incomplete rollback'
            }
            [IO.File]::WriteAllText($data, 'second interrupted update')
            [IO.File]::WriteAllText($pending, 'test')
            $lock = [IO.File]::Open($data, 'Open', 'Read', 'None')
            try {
                try {
                    Restore-Installation $root $backup $Version
                    throw 'Locked application file unexpectedly allowed restore'
                } catch {
                    if (!$_.Exception.InnerException -or $_.Exception.InnerException -isnot [IO.IOException]) { throw }
                }
                if (![IO.File]::Exists($pending)) { throw 'Recovery marker was removed too early' }
            } finally { $lock.Dispose() }
            Restore-Installation $root $backup $Version
            if ([IO.File]::ReadAllText($data) -ne 'old runtime') { throw 'Retry did not restore the runtime' }
            """;
        await RunWorkerFixtureAsync(fixture);
    }

    [Fact]
    public async Task Partial_install_with_unknown_new_files_retains_recovery_marker()
    {
        if (!AppProfile.IsPersonal) return;
        await RunWorkerFixtureAsync("""
            $root = Join-Path $Scratch 'partial installation'
            $backup = Join-Path $Scratch 'backup'
            $pending = Join-Path $Scratch 'pending'
            $null = [IO.Directory]::CreateDirectory($root)
            $exe = Join-Path $root 'Muninn.exe'
            [IO.File]::Copy($Application, $exe)
            [IO.File]::WriteAllText((Join-Path $root 'unins000.exe'), 'fixture uninstaller')
            $old = Join-Path $root 'old.dll'
            $extra = Join-Path $root 'new.dll'
            [IO.File]::WriteAllText($old, 'old content')
            [IO.File]::WriteAllLines((Join-Path $root 'quickclip-install-files.txt'), @('Muninn.exe', 'old.dll'))
            $script:registrationRestored = $false
            try {
                Invoke-InstallTransaction $root $backup $pending 'test' $Version '99.0.0' {
                    [IO.File]::WriteAllText($old, 'overwritten')
                    [IO.File]::WriteAllText($extra, 'unknown new content')
                    throw 'Synthetic partial installation failure'
                } { $script:registrationRestored = $true }
                throw 'The transaction reported success'
            } catch {
                if ($_.Exception.Message -notlike 'Synthetic partial installation failure*Recovery was incomplete*') { throw }
            }
            if (!$script:registrationRestored -or ![IO.File]::Exists($pending) -or
                [IO.File]::ReadAllText($old) -ne 'old content' -or
                [IO.File]::ReadAllText($extra) -ne 'unknown new content') {
                throw 'Rollback did not preserve recovery state and unknown files'
            }
            try {
                Complete-Restoration $root $backup $pending
                throw 'Recovery completed despite unknown files'
            } catch {
                if ($_.Exception.Message -notlike '*outside the installer inventory*') { throw }
            }
            if (![IO.File]::Exists($pending)) { throw 'Recovery marker was cleared too early' }
            # Only the fixture owns this known generated file. A real worker must not remove unknown files.
            [IO.File]::Delete($extra)
            [IO.File]::WriteAllText($old, 'unexpected modification')
            try {
                Complete-Restoration $root $backup $pending
                throw 'Changed file was accepted'
            } catch {
                if ($_.Exception.Message -notlike '*content differs from the backup*') { throw }
            }
            if (![IO.File]::Exists($pending)) { throw 'Recovery marker was cleared before content validation' }
            Restore-Installation $root $backup $Version
            Complete-Restoration $root $backup $pending
            if ([IO.File]::Exists($pending)) { throw 'Verified recovery did not clear its marker' }
            """);
    }

    [Fact]
    public async Task Worker_rejects_inventory_with_missing_owned_file()
    {
        await RunWorkerFixtureAsync("""
            [IO.File]::WriteAllText((Join-Path $Scratch 'Muninn.exe'), 'fixture')
            [IO.File]::WriteAllText((Join-Path $Scratch 'unins000.exe'), 'fixture')
            [IO.File]::WriteAllLines((Join-Path $Scratch 'quickclip-install-files.txt'), @('Muninn.exe', 'missing.dll', 'worker.ps1', 'fixture.ps1'))
            try {
                $null = Read-OwnedFiles $Scratch
                throw 'Missing owned file was accepted'
            } catch {
                if ($_.Exception.Message -notlike '*missing file*') { throw }
            }
            """);
    }

    [Theory]
    [InlineData(@"..\outside.dll")]
    [InlineData(@"C:\outside.dll")]
    [InlineData(@"runtime.dll:stream")]
    [InlineData(@"NUL.txt")]
    public async Task Worker_does_not_accept_unsafe_inventory_paths(string unsafePath)
    {
        File.WriteAllLines(Path.Combine(_scratch, "quickclip-install-files.txt"), ["Muninn.exe", unsafePath]);
        await RunWorkerFixtureAsync("""
            try {
                $null = Read-OwnedFiles $Scratch
                throw 'Accepted unsafe inventory'
            } catch {
                if ($_.Exception.Message -notlike '*unsafe path*') { throw }
            }
            """);
    }

    [Fact]
    public async Task Legacy_bridge_preflight_checks_real_pe_identity_digest_registration_and_inventory()
    {
        string root = Directory.CreateDirectory(Path.Combine(_scratch, "legacy install")).FullName;
        string executable = Path.Combine(root, "QuickClip.exe");
        string package = Path.Combine(_scratch, "QuickClip-Personal-1.3.3-setup.exe");
        string uninstaller = Path.Combine(root, "unins000.exe");
        await CompileLegacyFixtureAsync(executable, "QuickClip Personal", "QuickClip Personal", "1.2.2.0");
        await CompileLegacyFixtureAsync(package, "QuickClip Personal setup (in-place update v1)", "QuickClip Personal", "1.3.3.0");
        File.WriteAllText(uninstaller, "inert fixture only");
        File.WriteAllLines(Path.Combine(root, PersonalInstaller.Inventory), ["QuickClip.exe", "runtime.dll"]);
        File.WriteAllText(Path.Combine(root, "runtime.dll"), "old runtime");
        var registration = new LegacyInstallRegistration(executable, root + Path.DirectorySeparatorChar, "1.2.2", "\"" + uninstaller + "\"");
        var current = new AppVersion(1, 2, 2, null);
        var bridge = new AppVersion(1, 3, 3, null);
        var asset = new ReleaseAsset("https://github.com/Yosef13103/QuickClip/releases/download/personal-v1.3.3/QuickClip-Personal-1.3.3-setup.exe",
            new FileInfo(package).Length, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package))));
        var release = new ReleaseInfo(bridge, "personal-v1.3.3", "Fixture bridge", "", asset, null);

        var evidence = LegacyMigrationBridgePreflight.Verify(registration, current, release, package);
        Assert.Equal(4, evidence.OwnedFileCount);
        Assert.Equal(asset.Sha256, evidence.PackageSha256);
        Assert.Equal(bridge, evidence.BridgeVersion);
        Assert.Throws<InvalidOperationException>(() => LegacyMigrationBridgePreflight.Verify(registration, current,
            release with { Tag = "v1.3.3" }, package));
        Assert.Throws<InvalidOperationException>(() => LegacyMigrationBridgePreflight.Verify(registration, current,
            release with { Setup = asset with { Url = "https://example.invalid/setup.exe" } }, package));
        Assert.Throws<InvalidOperationException>(() => LegacyMigrationBridgePreflight.Verify(registration, current,
            release with { Setup = asset with { Sha256 = new string('0', 64) } }, package));
        Assert.Throws<InvalidOperationException>(() => LegacyMigrationBridgePreflight.Verify(registration, current,
            release with { Setup = asset with { Size = asset.Size + 1 } }, package));
        Assert.Throws<InvalidOperationException>(() => LegacyMigrationBridgePreflight.Verify(
            registration with { DisplayVersion = "1.2.1" }, current, release, package));

        string extra = Path.Combine(root, "unowned.txt");
        File.WriteAllText(extra, "retain this");
        Assert.Throws<InvalidOperationException>(() => LegacyMigrationBridgePreflight.Verify(registration, current, release, package));
        Assert.Equal("retain this", File.ReadAllText(extra));
        File.Delete(extra);
        string inventory = Path.Combine(root, PersonalInstaller.Inventory);
        File.WriteAllLines(inventory, ["QuickClip.exe", "..\\outside.dll"]);
        Assert.Throws<InvalidOperationException>(() => LegacyMigrationBridgePreflight.Verify(registration, current, release, package));
        File.WriteAllLines(inventory, ["QuickClip.exe", "runtime.dll"]);

        // A Muninn-shaped PE is not a legacy bridge, even with a matching name and digest.
        File.Delete(package);
        await CompileLegacyFixtureAsync(package, PersonalInstaller.Protocol, "Muninn", "1.3.3.0");
        var incompatible = asset with
        {
            Size = new FileInfo(package).Length, Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package)))
        };
        Assert.Throws<InvalidOperationException>(() => LegacyMigrationBridgePreflight.Verify(registration, current,
            release with { Setup = incompatible }, package));
        Assert.False(Updater.IsEnabled && AppProfile.IsPersonal);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("decline")]
    [InlineData("bad pin")]
    [InlineData("recorder busy")]
    [InlineData("switch failure")]
    [InlineData("restore failure")]
    [InlineData("cancel before activation")]
    [InlineData("cancel during switch")]
    public async Task Installed_migration_fixture_uses_pinned_setup_and_recovers_profile_on_switch_failure(string outcome)
    {
        string legacy = Directory.CreateDirectory(Path.Combine(_scratch, "legacy")).FullName;
        string settings = Directory.CreateDirectory(Path.Combine(_scratch, "old settings")).FullName;
        string local = Directory.CreateDirectory(Path.Combine(_scratch, "old local")).FullName;
        string stage = Directory.CreateDirectory(Path.Combine(_scratch, "stage")).FullName;
        string clips = Directory.CreateDirectory(Path.Combine(_scratch, "custom clips")).FullName;
        string target = Path.Combine(_scratch, "Muninn profile");
        string exe = Path.Combine(legacy, "QuickClip.exe");
        string uninstaller = Path.Combine(legacy, "unins000.exe");
        string bridge = Path.Combine(_scratch, "QuickClip-Personal-1.3.3-setup.exe");
        string setup = Path.Combine(_scratch, "Muninn-2.0.0-setup.exe");
        string payload = Path.Combine(_scratch, "fixture payload.exe");
        string installRoot = Directory.CreateDirectory(Path.Combine(_scratch, "custom Muninn install")).FullName;
        string installed = Path.Combine(installRoot, "Muninn.exe");
        string registrationPath = Path.Combine(_scratch, "fixture registration.txt");
        string leasePath = Path.Combine(_scratch, "fixture lifecycle.lock");
        string library = Directory.CreateDirectory(Path.Combine(local, "library")).FullName;
        string db = Path.Combine(library, "clips.sqlite3");
        string settingsPath = Path.Combine(settings, "settings.json");
        string recording = Path.Combine(clips, "original.mp4");
        const string oldRegistration = "QuickClip Personal|shortcut=QuickClip Personal|startup=off|channel=stable";
        const string newRegistration = "Muninn|shortcut=Muninn|startup=off|channel=stable";
        File.WriteAllText(registrationPath, oldRegistration);
        byte[] originalRegistration = File.ReadAllBytes(registrationPath);
        File.WriteAllText(recording, "fixture media");
        File.WriteAllText(settingsPath, JsonSerializer.Serialize(new { ClipsFolder = clips, RecordingEnabled = false, BufferSeconds = 47 }));
        using (var connection = new LibraryDatabase(db).Open())
            LibraryDatabase.Execute(connection, null, """
                INSERT INTO roots(id,path,path_key,category,exclusions) VALUES('fixture-root',$root,$root_key,0,'[]');
                INSERT INTO clips(id,root_id,path,path_key,file_id,created_ticks,modified_ticks,bytes,captured_ticks,captured_offset,
                    date_source,duration_ticks,availability,legacy_metadata,title,title_key,game,game_key)
                VALUES('fixture-clip','fixture-root',$clip,$clip_key,'fixture-clip',1,2,3,4,0,0,5,0,0,'Title','title','Fixture','fixture');
                """, ("$root", clips), ("$root_key", clips.ToUpperInvariant()),
                ("$clip", recording), ("$clip_key", recording.ToUpperInvariant()));
        string before = Digest(db);

        await CompileLegacyFixtureAsync(exe, "QuickClip Personal", "QuickClip Personal", "1.2.2.0");
        await CompileLegacyFixtureAsync(bridge, LegacyMigrationBridgePreflight.LegacyProtocol, "QuickClip Personal", "1.3.3.0");
        await CompileLegacyFixtureAsync(payload, "Muninn", "Muninn", "2.0.0.0",
            """return System.IO.File.Exists(args[0]) ? 0 : 9;""");
        await CompileLegacyFixtureAsync(setup, PersonalInstaller.Protocol, "Muninn", "2.0.0.0",
            """
            string work = System.IO.Path.GetDirectoryName(typeof(Fixture).Assembly.Location);
            string target = System.IO.Path.Combine(work, "custom Muninn install");
            if (System.Array.IndexOf(args, "/DIR=" + target) < 0 || System.Array.IndexOf(args, "/NORESTARTAPPLICATIONS") < 0)
                return 8;
            System.IO.File.Copy(System.IO.Path.Combine(work, "fixture payload.exe"),
                System.IO.Path.Combine(target, "Muninn.exe"));
            return 0;
            """);
        File.WriteAllText(uninstaller, "inert fixture only");
        File.WriteAllLines(Path.Combine(legacy, PersonalInstaller.Inventory), ["QuickClip.exe"]);

        var registration = new LegacyInstallRegistration(exe, legacy, "1.2.2", "\"" + uninstaller + "\"");
        var current = new AppVersion(1, 2, 2, null);
        var bridgeRelease = new ReleaseInfo(new AppVersion(1, 3, 3, null), "personal-v1.3.3", "Fixture bridge", "",
            new ReleaseAsset("https://github.com/Yosef13103/QuickClip/releases/download/personal-v1.3.3/QuickClip-Personal-1.3.3-setup.exe",
                new FileInfo(bridge).Length, Digest(bridge)), null);
        var setupPin = new PersonalInstaller.MigrationSetup(setup, new AppVersion(2, 0, 0, null),
            new FileInfo(setup).Length, outcome == "bad pin" ? new string('0', 64) : Digest(setup));
        var request = new PersonalProfileMigrationRequest
        {
            SourceSettingsDirectory = settings, SourceLocalDirectory = local, LegacyDefaultClipsDirectory = Path.Combine(_scratch, "old default clips"),
            LegacySharedDirectory = Path.Combine(_scratch, "old shared"), StagingRoot = stage,
            TargetSettingsDirectory = Path.Combine(target, "settings"), TargetLocalDirectory = Path.Combine(target, "local"),
            SourceQuiescenceConfirmed = true, LegacyRegistrationsConfirmedResolved = true
        };
        using var cancellation = new CancellationTokenSource();
        int offers = 0;
        PersonalProfileMigration.PortableActivation? published = null;
        Task<PersonalProfileMigration.PortableActivation?> Migrate() => PersonalInstaller.TryMigrateInstalledFixtureAsync(
            _scratch, registration, current, bridgeRelease, bridge, setupPin, request,
            () => File.Open(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None),
            offer =>
            {
                offers++;
                Assert.Contains("Your recordings will stay in their current folders.", offer);
                if (outcome == "cancel before activation") cancellation.Cancel();
                return outcome != "decline";
            },
            async (package, activation) =>
            {
                published = activation;
                Assert.Throws<IOException>(() => File.Open(leasePath, FileMode.Open, FileAccess.Read, FileShare.Read));
                Assert.Throws<IOException>(() => File.Open(package, FileMode.Open, FileAccess.Write, FileShare.Read));
                Assert.Equal(setup, package);
                await RunWorkerFixtureAsync("""
                    Invoke-PersonalSetup (Join-Path $Scratch 'Muninn-2.0.0-setup.exe') $Scratch (Join-Path $Scratch 'custom Muninn install') ''
                    """);
                File.WriteAllText(registrationPath, newRegistration);
                if (outcome == "cancel during switch")
                {
                    cancellation.Cancel();
                    cancellation.Token.ThrowIfCancellationRequested();
                }
                if (outcome is "switch failure" or "restore failure")
                    throw new InvalidOperationException("fixture switch failed");
                string migratedSettings = Path.Combine(activation.TargetRoot, "settings", "settings.json");
                RunFixtureExecutable(installed, migratedSettings);
                var parsed = AppSettings.Parse(File.ReadAllText(migratedSettings));
                Assert.Equal(clips, parsed.ClipsFolder);
                Assert.False(parsed.RecordingEnabled);
                Assert.Equal(47, parsed.BufferSeconds);
                using var reopened = new LibraryDatabase(Path.Combine(activation.TargetRoot, "local", "library", "clips.sqlite3")).Open();
                Assert.Equal(clips, LibraryDatabase.Scalar(reopened, null, "SELECT path FROM roots WHERE id='fixture-root';"));
                Assert.Equal(recording, LibraryDatabase.Scalar(reopened, null, "SELECT path FROM clips WHERE id='fixture-clip';"));
            },
            () =>
            {
                if (outcome == "restore failure") throw new IOException("fixture registration restoration failed");
                File.WriteAllBytes(registrationPath, originalRegistration);
                if (File.Exists(installed)) File.Move(installed, installed + ".quarantine");
            }, cancellation.Token);

        using var recorderLease = outcome == "recorder busy"
            ? File.Open(leasePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None) : null;
        if (outcome == "success")
        {
            var result = await Migrate();
            Assert.NotNull(result);
            Assert.Equal(published, result);
            Assert.Equal(newRegistration, File.ReadAllText(registrationPath));
            // Repeating an installed migration must not replay an installation switch.
            await Assert.ThrowsAsync<InvalidOperationException>(() => Migrate());
            Assert.Equal(newRegistration, File.ReadAllText(registrationPath));
        }
        else
        {
            if (outcome == "decline")
                Assert.Null(await Migrate());
            else if (outcome is "cancel before activation" or "cancel during switch")
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Migrate());
            else if (outcome == "recorder busy")
                await Assert.ThrowsAsync<IOException>(() => Migrate());
            else if (outcome == "restore failure")
            {
                var failure = await Assert.ThrowsAsync<AggregateException>(() => Migrate());
                Assert.Contains(failure.InnerExceptions, e => e.Message.Contains("fixture switch failed"));
                Assert.Contains(failure.InnerExceptions, e => e.Message.Contains("fixture registration restoration failed"));
            }
            else
                Assert.Contains(outcome == "bad pin" ? "trusted package pin" : "fixture switch failed",
                    (await Assert.ThrowsAsync<InvalidOperationException>(() => Migrate())).Message);
            Assert.False(Directory.Exists(target));
            Assert.Equal(outcome == "restore failure",File.Exists(installed));
            Assert.Equal(outcome == "restore failure" ? newRegistration : oldRegistration, File.ReadAllText(registrationPath));
            if(outcome == "restore failure")
            {
                Assert.NotNull(published);
                Assert.True(Directory.Exists(published!.Candidate));
            }
            if (outcome is "switch failure" or "cancel during switch")
            {
                Assert.NotNull(published);
                Assert.True(Directory.Exists(published!.Candidate));
                Assert.True(File.Exists(installed + ".quarantine"));
            }
        }
        if (outcome == "cancel before activation")
        {
            Assert.Null(published);
            Assert.Empty(Directory.EnumerateFileSystemEntries(stage));
        }
        Assert.Equal(outcome is "bad pin" or "recorder busy" ? 0 : 1, offers);
        Assert.Equal(before, Digest(db));
        Assert.Equal("fixture media", File.ReadAllText(recording));
        Assert.True(File.Exists(exe));
        if (published is { } activationReceipt)
            PersonalProfileMigration.Verify(activationReceipt.BackupStage);
    }

    private static string Digest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void RunFixtureExecutable(string path, params string[] arguments)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException("Generated migration fixture did not exit.");
        }
        Assert.Equal(0, process.ExitCode);
    }

    private async Task CompileLegacyFixtureAsync(string output, string title, string product, string version,
        string body = "return 0;")
    {
        string source = Path.Combine(_scratch, Guid.NewGuid().ToString("N") + ".cs");
        await File.WriteAllTextAsync(source, $$"""
            using System.Reflection;
            [assembly: AssemblyTitle("{{title}}")]
            [assembly: AssemblyProduct("{{product}}")]
            [assembly: AssemblyFileVersion("{{version}}")]
            public static class Fixture { public static int Main(string[] args) { {{body}} } }
            """);
        string compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
        var start = new ProcessStartInfo(compiler) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "/nologo", "/noconfig", "/target:exe", "/out:" + output, source })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    private async Task RunWorkerFixtureAsync(string fixture)
    {
        string worker = Path.Combine(_scratch, "worker.ps1");
        using (var resource = typeof(Updater).Assembly.GetManifestResourceStream("QuickClip.PersonalInstall.ps1")!)
        using (var output = File.Create(worker))
            await resource.CopyToAsync(output);

        string script = Path.Combine(_scratch, "fixture.ps1");
        await File.WriteAllTextAsync(script, """
            param($Scratch, $Application, $Version)
            $ErrorActionPreference = 'Stop'
            . (Join-Path $Scratch 'worker.ps1')

            """ + fixture);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
            _scratch, typeof(AppVersion).Assembly.Location, AppVersion.Current.ToString() })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        try
        {
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
            Assert.True(process.ExitCode == 0, await error);
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    public void Dispose() => Directory.Delete(_scratch, recursive: true);

    private sealed class ResponseHandler(byte[] bytes, long length) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentLength = length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class Sink : IProgress<double>
    {
        public void Report(double value) { }
    }
}
