using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Muninn.Library;
using Muninn.Updates;

namespace Muninn.Tests;

public sealed class PersonalUpdaterTests : IDisposable
{
    private readonly string _scratch = Directory.CreateTempSubdirectory("muninn-personal-update-").FullName;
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
                    $null = Wait-ForMuninnExit $child.Id ($start - 1) $exe $ready 100
                    throw 'Wrong process start was accepted'
                } catch {
                    if ($_.Exception.Message -notlike '*process changed*') { throw }
                }
                if ([IO.File]::Exists($ready)) { throw 'Invalid parent signaled ready' }
                try {
                    $null = Wait-ForMuninnExit $child.Id $start (Join-Path $Scratch 'wrong.exe') $ready 100
                    throw 'Wrong process executable was accepted'
                } catch {
                    if ($_.Exception.Message -notlike '*process changed*') { throw }
                }
                if ([IO.File]::Exists($ready)) { throw 'Invalid executable signaled ready' }
                try {
                    $null = Wait-ForMuninnExit $child.Id $start $exe (Join-Path $Scratch 'ready-timeout') 10
                    throw 'Process was treated as exited while running'
                } catch {
                    if ($_.Exception.Message -notlike '*did not exit*') { throw }
                }
                $exitCode = Wait-ForMuninnExit $child.Id $start $exe $ready 30000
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
    public async Task Legacy_payload_requires_exact_path_and_digest_and_retires_only_after_success()
    {
        if (!AppProfile.IsPersonal) return;
        await RunWorkerFixtureAsync("""
            $root = Join-Path $Scratch 'install'
            $backup = Join-Path $Scratch 'backup'
            $pending = Join-Path $Scratch 'pending'
            $null = [IO.Directory]::CreateDirectory($root)
            [IO.File]::Copy($Application, (Join-Path $root 'Muninn.exe'))
            [IO.File]::WriteAllText((Join-Path $root 'unins000.exe'), 'fixture')
            [IO.File]::WriteAllLines((Join-Path $root 'quickclip-install-files.txt'), @('Muninn.exe'))
            $legacy = Join-Path $root 'QuickClipCapture.dll'
            [IO.File]::WriteAllText($legacy, 'modified')
            try {
                $null = Read-OwnedFiles $root
                throw 'Modified legacy file accepted'
            } catch {
                if ($_.Exception.Message -notlike '*outside the installer inventory*') { throw }
            }

            # Simulate the archived DLL digest without bundling the retired binary.
            function Get-OwnedFileDigest([string]$Path) {
                return '331F05FDC197C91F6B16A58AF05E443913FE0037BC615BE441FB4EF74E19624F'
            }
            if (Test-LegacyPayload 'other.dll' $legacy) { throw 'Wrong filename accepted' }
            Invoke-InstallTransaction $root $backup $pending 'test' $Version $Version {
                if (![IO.File]::Exists($legacy)) { throw 'Removed before setup' }
            } {}
            if ([IO.File]::Exists($legacy) -or ![IO.File]::Exists((Join-Path $backup 'QuickClipCapture.dll'))) {
                throw 'Expected obsolete file only in the rollback backup'
            }
            """);
    }

    [Fact]
    public async Task Manual_repair_after_optional_payload_rollback_keeps_backup_and_rejects_partial_or_changed_files()
    {
        if (!AppProfile.IsPersonal) return;
        await RunWorkerFixtureAsync("""
            $root = Join-Path $Scratch 'app'
            $backup = Join-Path $Scratch 'backup'
            $pending = Join-Path $Scratch 'pending'
            $null = [IO.Directory]::CreateDirectory($root)
            # The managed DLL embeds the worker, including its optional package name.
            # Use a real standard launcher with the affected release's version resource.
            $source = Join-Path $Scratch 'launcher.cs'
            [IO.File]::WriteAllText($source, 'using System.Reflection; [assembly:AssemblyProduct("Muninn")][assembly:AssemblyFileVersion("0.5.2.0")] class Fixture { public static void Main() {} }')
            & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/out:$root\Muninn.exe" $source
            if ($LASTEXITCODE) { throw 'Could not compile the standard launcher fixture.' }
            $Version = '0.5.2'
            [IO.File]::WriteAllText("$root\unins000.exe", 'fixture')
            [IO.File]::WriteAllText("$root\old.dll", 'old')
            $inventory = "$root\quickclip-install-files.txt"
            [IO.File]::WriteAllLines($inventory, @('Muninn.exe','old.dll'))
            Copy-OwnedFiles $root $backup @(Read-OwnedFiles $root) $false
            [IO.File]::WriteAllText($pending, 'test')
            [IO.File]::WriteAllText("$root\new.dll", 'new')
            $null = [IO.Directory]::CreateDirectory("$root\Hrimthur")
            [IO.File]::WriteAllLines($inventory, @('Muninn.exe','new.dll','Hrimthur\app-48.png','Hrimthur\app-64.png',
                'Hrimthur\Muninn.Hrimthur.exe','Hrimthur\Muninn.Hrimthur.Cleanup.exe','Hrimthur\Muninn.Hrimthur.msix'))
            [IO.File]::WriteAllText("$root\Hrimthur\app-48.png", 'partial')
            Repair-052Inventory $root
            try {
                Complete-ManualRepair $root $backup $pending 'test' $Version
                throw 'Partial add-on accepted'
            } catch { if ($_.Exception.Message -notlike '*missing file*') { throw } }
            [IO.File]::Delete("$root\Hrimthur\app-48.png")
            Repair-052Inventory $root
            [IO.File]::WriteAllText("$root\old.dll", 'user change')
            try {
                Complete-ManualRepair $root $backup $pending 'test' $Version
                throw 'Modified file accepted'
            } catch { if ($_.Exception.Message -notlike '*modified*') { throw } }
            if (![IO.File]::Exists($pending) -or [IO.File]::ReadAllText("$root\old.dll") -ne 'user change') { throw 'Unsafe repair' }
            [IO.File]::WriteAllText("$root\old.dll", 'old')
            Complete-ManualRepair $root $backup $pending 'test' $Version
            if ([IO.File]::Exists($pending) -or [IO.File]::Exists("$root\old.dll") -or
                [IO.File]::ReadAllText("$backup\old.dll") -ne 'old') { throw 'Repair did not finish cleanly' }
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
    public async Task Exit_install_requires_approval_and_does_not_reopen_the_app() =>
        await RunWorkerFixtureAsync("""
            $fixtureExe = Join-Path $Scratch 'Muninn.exe'
            $fixtureWork = Join-Path $Scratch 'updates\fixture'
            [void][IO.Directory]::CreateDirectory($fixtureWork)
            Copy-Item -LiteralPath (Join-Path $Scratch 'worker.ps1') -Destination $fixtureWork
            . (Join-Path $fixtureWork 'worker.ps1')
            # Keep registry, executable launch, and installer writes outside this worker test.
            function Get-ItemProperty { return @{Executable=$fixtureExe} }
            function Assert-Version {}
            function Read-OwnedFiles { return @() }
            function Save-UninstallRegistration {}
            function Wait-ForMuninnExit { return 0 }
            function Invoke-InstallTransaction { $script:applied++ }
            function Start-Process {
                $script:started++
                $stub = [pscustomobject]@{}
                $stub | Add-Member ScriptMethod WaitForExit { return $false }
                $stub | Add-Member ScriptMethod Dispose {}
                return $stub
            }
            $script:applied = $script:started = 0
            $package = 'Muninn-2.0.0-setup.exe'
            $file = Join-Path $fixtureWork $package
            $plan = @{ Package=$package; Version='2.0.0'; CurrentVersion='1.0.0'; Executable=$fixtureExe;
                       ParentId=1; ParentStart='100'; OnExit=$true; Size=3 }
            foreach ($mode in 'cancel','automatic','legacy') {
                [IO.File]::WriteAllBytes($file, [byte[]](1,2,3))
                $plan.Sha256 = '039058C6F2C0CB492C533B0A4D14EF77CC0F78ABCCCED5287D84A1A2011CFB81'
                if ($mode -eq 'legacy') { $plan.Remove('OnExit') }
                $plan | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $fixtureWork 'plan.json')
                if ($mode -ne 'cancel') { [IO.File]::WriteAllText((Join-Path $fixtureWork 'commit'), '') }
                Invoke-PersonalInstall
                $errorFile = Join-Path $fixtureWork 'error.txt'
                if ([IO.File]::Exists($errorFile)) {
                    $failure = [IO.File]::ReadAllText($errorFile)
                    if ($mode -ne 'cancel' -or $failure -notlike '*approved shutdown*') { throw $failure }
                    [IO.File]::Delete($errorFile)
                }
                if ($mode -eq 'cancel' -and ($script:applied -or $script:started)) { throw 'Unapproved exit applied an update' }
                if ($mode -eq 'automatic' -and ($script:applied -ne 1 -or $script:started)) { throw 'Automatic install did not stay closed' }
                if ($mode -eq 'legacy' -and ($script:applied -ne 2 -or $script:started -ne 1)) { throw 'Manual restart changed' }
            }
            """);

    // A capture hook loaded in a game once broke an update and then blocked its repair.
    [Fact]
    public Task A_loaded_binary_neither_blocks_restore_nor_the_manual_repair_check() => RunWorkerFixtureAsync("""
            $root = Join-Path $Scratch 'app'; $backup = Join-Path $Scratch 'work\backup'
            New-Item -ItemType Directory -Force $root, $backup | Out-Null
            foreach ($dir in $root, $backup) {
                [IO.File]::WriteAllLines((Join-Path $dir 'quickclip-install-files.txt'), [string[]]@('Muninn.exe', 'hook.dll', 'same.dll'))
                foreach ($name in 'Muninn.exe', 'unins000.exe') { Set-Content (Join-Path $dir $name) $name }
            }
            $system = [Environment]::SystemDirectory
            Copy-Item (Join-Path $system 'version.dll') (Join-Path $root 'hook.dll')
            Copy-Item (Join-Path $system 'winmm.dll') (Join-Path $backup 'hook.dll')
            foreach ($dir in $root, $backup) { Copy-Item (Join-Path $system 'version.dll') (Join-Path $dir 'same.dll') }
            Add-Type -Name Loader -Namespace Fixture -MemberDefinition '[DllImport("kernel32", CharSet = CharSet.Unicode)] public static extern IntPtr LoadLibrary(string path);'
            foreach ($name in 'hook.dll', 'same.dll') {
                if ([Fixture.Loader]::LoadLibrary((Join-Path $root $name)) -eq [IntPtr]::Zero) { throw "Could not load $name" }
            }

            Copy-OwnedFiles $backup $root @('hook.dll', 'same.dll') $true
            if ((Get-OwnedFileDigest (Join-Path $root 'hook.dll')) -ne (Get-OwnedFileDigest (Join-Path $backup 'hook.dll'))) { throw 'Not restored' }

            Set-Content (Join-Path $root 'hook.dll~RF1A2B3C.TMP') 'leftover'
            $null = Read-OwnedFiles $root
            Set-Content (Join-Path $root 'other.dll~RF1A2B3C.TMP') 'unknown'
            $rejected = $false
            try { $null = Read-OwnedFiles $root } catch { $rejected = $true }
            if (!$rejected) { throw 'An unknown file was accepted' }
            """);

    private async Task RunWorkerFixtureAsync(string fixture)
    {
        string worker = Path.Combine(_scratch, "worker.ps1");
        using (var resource = typeof(Updater).Assembly.GetManifestResourceStream("Muninn.PersonalInstall.ps1")!)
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
