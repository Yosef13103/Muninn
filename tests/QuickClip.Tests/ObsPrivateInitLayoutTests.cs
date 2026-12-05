using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Principal;
using QuickClip.Recording.Obs;
using Xunit.Abstractions;

namespace QuickClip.Tests;

public sealed class ObsPrivateInitLayoutTests(ITestOutputHelper output)
{
    private static readonly string HostPath = Path.Combine(AppContext.BaseDirectory, "Muninn.ObsHost.exe");
    private static readonly Type Layout = Assembly.Load("Muninn.ObsHost")
        .GetType("QuickClip.ObsHost.ObsPrivateInitLayout", throwOnError: true)!;

    private static IDisposable Prepare(string scratch)
    {
        try
        {
            return (IDisposable)Layout.GetMethod("Prepare", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [scratch])!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static string Scratch(string parent) =>
        Path.Combine(parent, "obs-trial-" + Guid.NewGuid().ToString("N"), "host", "cwd");

    [Fact]
    public void Actual_private_layout_blocks_installer_input_and_updater_directory_creation()
    {
        string parent = Directory.CreateTempSubdirectory("obs-layout-").FullName;
        string scratch = Directory.CreateDirectory(Scratch(parent)).FullName;
        string root = Directory.GetParent(scratch)!.Parent!.FullName;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Assert.Throws<IOException>(() => Prepare(scratch));
                Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
                return;
            }
            string cache = Path.Combine(scratch, "plugin_config", "win-capture");
            string installer = Path.Combine(root, "data");
            string cwdData = Path.Combine(scratch, "data");
            string installerCore = Path.Combine(root, "core");
            using (var lease = Prepare(scratch))
            {
                Assert.True(File.Exists(installer));
                Assert.True(File.Exists(installerCore));
                Assert.False(Directory.Exists(installerCore));
                Assert.ThrowsAny<IOException>(() => File.Move(installerCore, installerCore + ".moved"));
                Assert.True(File.Exists(cwdData));
                Assert.False(Directory.Exists(installer));
                Assert.False(Directory.Exists(cwdData));
                Assert.ThrowsAny<IOException>(() => File.Move(installer, installer + ".moved"));
                Assert.ThrowsAny<IOException>(() => File.Move(cwdData, cwdData + ".moved"));
                Assert.ThrowsAny<IOException>(() => Directory.Move(root, root + ".moved"));
                Assert.False(Directory.Exists(root + ".moved"));
                Assert.Throws<UnauthorizedAccessException>(() => Directory.CreateDirectory(Path.Combine(cache, ".temp")));
                Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(cache, "unwanted.json"), "{}"));
                Assert.Empty(Directory.EnumerateFileSystemEntries(cache));
                Layout.GetMethod("RequireSealed", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(lease, null);
            }
            // Only the owned cache ACL was changed and is restored on disposal.
            Assert.True(Directory.CreateDirectory(Path.Combine(cache, "after-dispose")).Exists);
            File.Move(installer, installer + ".moved");
            Assert.True(File.Exists(installer + ".moved"));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public void Existing_installer_layout_is_not_modified()
    {
        string parent = Directory.CreateTempSubdirectory("obs-layout-").FullName;
        string scratch = Directory.CreateDirectory(Scratch(parent)).FullName;
        string root = Directory.GetParent(scratch)!.Parent!.FullName;
        try
        {
            string existing = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
            File.WriteAllText(Path.Combine(existing, "keep.txt"), "fixture");
            Assert.Throws<IOException>(() => Prepare(scratch));
            Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
            Assert.Equal("fixture", File.ReadAllText(Path.Combine(existing, "keep.txt")));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public void Layout_diagnostic_cannot_request_a_stock_module_or_target()
    {
        string parent = Directory.CreateTempSubdirectory("obs-layout-").FullName;
        try
        {
            string scratch = Scratch(parent);
            Assert.Throws<ArgumentException>(() => ObsHostProcess.Start(HostPath, parent, scratch,
                TimeSpan.FromSeconds(5), targetControl: true, layoutProbe: true));
            Assert.Throws<ArgumentException>(() => ObsHostProcess.Start(HostPath, parent, scratch,
                TimeSpan.FromSeconds(5), stockModule: "win-capture", layoutProbe: true));
            Assert.False(Directory.Exists(scratch));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    // Source-free diagnostic: actual hash-pinned libobs os_mkdir, never
    // obs_startup, module open/init, graphics session or target protocol.
    [OptInFact("QUICKCLIP_TEST_OBS_LAYOUT")]
    public void Pinned_libobs_reports_mkdir_error_for_sealed_updater_cache()
    {
        string? runtime = Environment.GetEnvironmentVariable("QUICKCLIP_OBS_RUNTIME");
        Assert.True(Path.IsPathFullyQualified(runtime ?? ""));
        string parent = Directory.CreateTempSubdirectory("obs-layout-").FullName;
        try
        {
            string scratch = Scratch(parent);
            var (host, outcome) = ObsHostProcess.Start(HostPath, runtime!, scratch,
                TimeSpan.FromSeconds(20), layoutProbe: true);
            using (host)
            {
                output.WriteLine(string.Join(Environment.NewLine, host.Lines));
                Assert.Equal(ObsHostOutcome.Exited, outcome);
                Assert.Equal(0, host.ExitCode);
                Assert.Contains(ObsHostProcess.Prefix + "layout-probe mkdir=-1 initialized=False module=none target=none", host.Lines);
                Assert.DoesNotContain(host.Lines, line => line.StartsWith(ObsHostProcess.Prefix + "ready"));
                Assert.DoesNotContain(host.Lines, line => line.StartsWith(ObsHostProcess.Prefix + "texture-handle"));
                Assert.False(Directory.Exists(Path.Combine(scratch, "plugin_config", "win-capture", ".temp")));
            }
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Bundled_init_probe_refuses_target_control_and_mixed_probe_modes(bool targets, bool legacyProbe)
    {
        string scratch = Directory.CreateTempSubdirectory("obs-init-scope-").FullName;
        ProcessStartInfo info = InitProbe(HostPath, scratch, runtime: scratch);
        if (targets) { info.ArgumentList.Add("--target-control"); info.ArgumentList.Add("on"); }
        if (legacyProbe) { info.ArgumentList.Add("--layout-probe"); info.ArgumentList.Add("on"); }

        var (exit, lines) = await RunInitProbe(info);
        Assert.Equal(2, exit);
        Assert.Contains("failed bundled-init-probe-scope", lines);
        Assert.DoesNotContain("module-loaded", lines);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
    }

    // Staged exact host/runtime and an isolated graphical Windows fixture are required.
    [OptInFact("QUICKCLIP_TEST_OBS_MODULE_LOCAL_INIT")]
    public async Task Bundled_init_resolves_pinned_module_local_files_and_shuts_down_without_a_target()
    {
        string? host = Environment.GetEnvironmentVariable("QUICKCLIP_OBS_FIXTURE_HOST");
        Assert.True(host != null && Path.IsPathFullyQualified(host) && File.Exists(host));
        string? fixture = Environment.GetEnvironmentVariable("QUICKCLIP_OBS_FIXTURE_ROOT");
        Assert.True(fixture != null && Path.IsPathFullyQualified(fixture) && Directory.Exists(fixture));
        string scratch = Directory.CreateDirectory(Path.Combine(fixture!, "obs-init-" + Guid.NewGuid().ToString("N"),
            "host", "cwd")).FullName;
        ProcessStartInfo info = InitProbe(host!, scratch);
        using var proxy = new ObsTrialSession.LocalRefusingProxy();
        info.Environment["HTTPS_PROXY"] = proxy.Address;
        info.Environment["HTTP_PROXY"] = proxy.Address;
        info.Environment["ALL_PROXY"] = proxy.Address;
        info.Environment["NO_PROXY"] = "";

        var (exit, lines) = await RunInitProbe(info);
        output.WriteLine(lines);
        Assert.Equal(0, exit);
        Assert.Contains("bundled-init-probe module-local target=none", lines);
        Assert.Contains("stopped initialized=False", lines);
        Assert.DoesNotContain("target-held", lines);
        Assert.True(Directory.Exists(Path.Combine(scratch, "plugin_config", "win-capture")));
    }

    private static ProcessStartInfo InitProbe(string host, string scratch, string? runtime = null)
    {
        runtime ??= ObsStockModuleGate.BundledRuntime(Path.Combine(Path.GetDirectoryName(host)!, "..", ".."));
        var info = new ProcessStartInfo(host)
        {
            WorkingDirectory = scratch,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        foreach (string argument in new[] { "--runtime", runtime, "--scratch", scratch,
            "--stock-module", "win-capture", "--bundled-init-probe", "on" })
            info.ArgumentList.Add(argument);
        return info;
    }

    private static async Task<(int Exit, string Lines)> RunInitProbe(ProcessStartInfo info)
    {
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        // EOF is harmless after the start command. The rejected cases can exit before we write.
        try { await process.StandardInput.WriteLineAsync("start"); process.StandardInput.Close(); }
        catch (IOException) { }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }
        return (process.ExitCode, await stdout);
    }
}
