using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Diagnostics;
using Xunit.Abstractions;

namespace QuickClip.Tests;

[CollectionDefinition(nameof(ObsModuleLocalUpdaterTests), DisableParallelization = true)]
public sealed class ObsModuleLocalUpdaterCollection { }

[Collection(nameof(ObsModuleLocalUpdaterTests))]
public sealed class ObsModuleLocalUpdaterTests(ITestOutputHelper output)
{
    private static readonly Type Layout = Assembly.Load("Muninn.ObsHost")
        .GetType("QuickClip.ObsHost.ObsPrivateInitLayout", throwOnError: true)!;

    private static IDisposable Prepare(string scratch, string runtime)
    {
        try { return (IDisposable)Layout.GetMethod("PrepareModuleLocal", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [scratch, runtime])!; }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }

    private static string Scratch(string parent) =>
        Directory.CreateDirectory(Path.Combine(parent, "obs-init-" + Guid.NewGuid().ToString("N"), "host", "cwd")).FullName;

    private static string FakeRuntime(string parent)
    {
        string runtime = Path.Combine(parent, "runtime");
        foreach (string path in new[] { "bin/64bit", "core/win-capture/data", "data/libobs" })
            Directory.CreateDirectory(Path.Combine(runtime, path));
        return runtime;
    }

    private static string Cache(string scratch) => Path.Combine(scratch, "plugin_config", "win-capture");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string path, IntPtr security);

    [Fact]
    public void Module_local_cache_denies_updater_setup_and_restores_only_disposable_ACL()
    {
        string parent = Directory.CreateTempSubdirectory("obs-ml-").FullName;
        string scratch = Scratch(parent), runtime = FakeRuntime(parent), cache = Cache(scratch);
        string cwd = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = scratch;
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Assert.Throws<IOException>(() => Prepare(scratch, runtime));
                Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
                return;
            }
            using (var lease = Prepare(scratch, runtime))
            {
                // Model upstream os_mkdirs(config_dir): it creates the cache if missing.
                Directory.CreateDirectory(cache);
                bool created = CreateDirectoryW(Path.Combine(cache, ".temp"), IntPtr.Zero);
                int error = Marshal.GetLastPInvokeError();
                output.WriteLine($"CreateDirectoryW(.temp) created={created} error={error}");
                Assert.False(created);
                Assert.Equal(5, error);
                Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(cache, "compatibility.json"), "{}"));
                Assert.Empty(Directory.EnumerateFileSystemEntries(cache));
                Assert.ThrowsAny<IOException>(() => Directory.Move(cache, cache + ".moved"));
                Assert.True(Directory.Exists(cache));
                Assert.False(Directory.Exists(cache + ".moved"));
                Layout.GetMethod("RequireModuleLocal", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(lease, null);
            }
            Assert.True(Directory.CreateDirectory(Path.Combine(cache, ".temp")).Exists);
            File.WriteAllText(Path.Combine(cache, "after.txt"), "owned");
        }
        finally
        {
            Environment.CurrentDirectory = cwd;
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public void Preexisting_cache_is_not_adopted_or_restricted()
    {
        string parent = Directory.CreateTempSubdirectory("obs-ml-").FullName;
        string scratch = Scratch(parent), runtime = FakeRuntime(parent), cache = Cache(scratch);
        string cwd = Environment.CurrentDirectory;
        try
        {
            var existing = Directory.CreateDirectory(cache);
            File.WriteAllText(Path.Combine(cache, "keep.txt"), "fixture");
            var acl = existing.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm();
            Environment.CurrentDirectory = scratch;
            Assert.Throws<IOException>(() => Prepare(scratch, runtime));
            Assert.Equal(acl, existing.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorBinaryForm());
            Assert.Equal("fixture", File.ReadAllText(Path.Combine(cache, "keep.txt")));
            Assert.True(Directory.CreateDirectory(Path.Combine(cache, ".temp")).Exists);
        }
        finally { Environment.CurrentDirectory = cwd; Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public void Wrong_working_directory_refuses_without_writes()
    {
        string parent = Directory.CreateTempSubdirectory("obs-ml-").FullName;
        try
        {
            string scratch = Scratch(parent);
            Assert.Throws<IOException>(() => Prepare(scratch, FakeRuntime(parent)));
            Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
            Assert.False(File.Exists(Path.Combine(Directory.GetParent(scratch)!.Parent!.FullName, "data")));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Theory]
    [InlineData("--stock-module", "win-capture")]
    [InlineData("--target-control", "on")]
    [InlineData("--bundled-init-probe", "on")]
    [InlineData("--bundled-game", "on")]
    [InlineData("--trial-event", "fixture")]
    [InlineData("--layout-probe", "on")]
    public async Task Module_local_oracle_cannot_request_module_or_target(string flag, string value)
    {
        string parent = Directory.CreateTempSubdirectory("obs-ml-").FullName;
        try
        {
            string scratch = Scratch(parent);
            var (exit, lines) = await Run(scratch, parent, flag, value);
            Assert.Equal(flag == "--bundled-game" ? 13 : 2, exit);
            Assert.Contains("failed ", lines);
            Assert.DoesNotContain("waiting pid=", lines);
            Assert.DoesNotContain("module-loaded", lines);
            Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [OptInFact("QUICKCLIP_TEST_OBS_LAYOUT")]
    public async Task Pinned_libobs_denies_module_local_updater_setup_without_startup()
    {
        string? runtime = Environment.GetEnvironmentVariable("QUICKCLIP_OBS_RUNTIME");
        Assert.True(Path.IsPathFullyQualified(runtime ?? ""));
        string parent = Directory.CreateTempSubdirectory("obs-ml-").FullName;
        try
        {
            string scratch = Scratch(parent);
            var (exit, lines) = await Run(scratch, runtime!);
            output.WriteLine(lines);
            Assert.Equal(0, exit);
            Assert.Contains("module-local-layout-probe mkdir=-1 initialized=False module=none target=none", lines);
            Assert.DoesNotContain("module-loaded", lines);
            Assert.DoesNotContain("ready ", lines);
            Assert.DoesNotContain("texture-handle", lines);
            Assert.False(Path.Exists(Path.Combine(Cache(scratch), ".temp")));
            // Normal host exit restores the cache ACL, so the supervisor can
            // remove its private tree without administrator intervention.
            Assert.True(Directory.CreateDirectory(Path.Combine(Cache(scratch), ".temp")).Exists);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    private static async Task<(int Exit, string Lines)> Run(string scratch, string runtime, params string[] extra)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Muninn.ObsHost.exe"))
        {
            WorkingDirectory = scratch, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        foreach (string arg in new[] { "--runtime", runtime, "--scratch", scratch, "--layout-probe", "module-local" }.Concat(extra))
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        try { await process.StandardInput.WriteLineAsync("start"); process.StandardInput.Close(); }
        catch (IOException) { }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        return (process.ExitCode, await stdout);
    }
}
