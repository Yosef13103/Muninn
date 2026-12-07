using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using QuickClip.Recording.Obs;

namespace QuickClip.ObsHost;

// Hosts libobs 33.0.3 in its own process. Bundled game capture uses one guarded
// win-capture module. The host also supports source-free and module-free diagnostics.
// The GPU scheduling priority that libobs-d3d11 raises during device creation is returned to normal.
// The libobs signatures, structure layouts, constants and destroy-queue drain are adapted from
// Kairos 1.1.2 (2df7237c) src/Kairos/Native/Obs.cs, Engine/ObsHost.cs and Engine/ObsLog.cs,
// GPL-2.0-or-later, used here under GPL-3.0. Kairos's working-directory change and priority raises are
// deliberately not carried over. Its module path layout and open/init/post-load sequence (ObsHost.ModulePaths,
// ObsHost.LoadModule, ObsHost.Start; Native/Obs.cs obs_open_module, obs_init_module, obs_post_load_modules,
// obs_log_loaded_modules, ObsConst.ModuleSuccess) are ported for one stock module, win-capture, requested only with
// "--stock-module win-capture". The bundled path verifies module-local initialization in a private layout.
// Requests for ordinary machine-wide module initialization still use ObsStockModuleGate.
//
// Protocol: stdout lines start with "qc-obs-host: ". The host prints "waiting", loads nothing
// until it reads "start", prints "ready" after video and audio reset, and shuts down on "stop"
// or end of input. Only with "--target-control on" does it consider "target seq=N ..." and "untarget seq=N" lines
// (ObsGameTarget.cs): every reply repeats the request's sequence number; one exact window is admitted under a destroy
// watch and re-checked on a schedule that commands cannot postpone. In bundled game mode the source must
// publish an admitted GPU frame before "target-held". The owner correlates that reply to its request.
internal static unsafe partial class Program
{
    private const string Prefix = "qc-obs-host: ";
    private const string ExpectedVersion = ObsStockModuleGate.BundledVersion;
    private const int Ok = 0, BadArguments = 2, PayloadMismatch = 3, LoadFailed = 4, WrongVersion = 5,
        StartupFailed = 6, AudioFailed = 7, VideoFailed = 8, ProtocolTimeout = 9, Unexpected = 10,
        PriorityFailed = 11, SourceFailed = 12, ModuleRefused = 13;

    // Machine-wide win-capture initialization effects the owner has approved for this host: none.
    private static readonly string[] ApprovedInitEffects = [];

    // The same archive's win-capture module and the data files its initialization and capture use by name
    // (locale\en-US.ini for the host's locale). The other locales, PDBs and schemas are not read by a load.
    private static readonly (string Name, string Sha256)[] PinnedWinCapture =
    [
        ("core/win-capture/win-capture.dll", "CE219A2E991E4273563F20E3E3061F84C9692D65689FD71E4B8DF1A5D5C2A49D"),
        ("core/win-capture/data/compatibility.json", "67EA59EE82B8F8BBCEEB5B06EAF247DC8E36BB74123407B53AA44A10247C34C6"),
        ("core/win-capture/data/package.json", "AEA3DAAAAFD45271EC4AC12BA20E7416ED6120B47807662CF6AF32FA67F37D78"),
        ("core/win-capture/data/obs-vulkan64.json", "7B6B0813FB58B276847A8583EB5C3F94AEE7D7AD0AE3A1EF6133D5D8771F20F4"),
        ("core/win-capture/data/obs-vulkan32.json", "C16E0707AE66AD71E8A0720AEB6E6997A1017F19762333452AEF692115A9AB41"),
        ("core/win-capture/data/graphics-hook64.dll", "1261CF476829354A3831E97BC77B9AF6A1340832E3ED4E079DC2B98B79857D2A"),
        ("core/win-capture/data/graphics-hook32.dll", "E51B81645DF3B06458547D9433EAA6B679B1E8FEB214EC14ECDFEB23E2A34B66"),
        ("core/win-capture/data/inject-helper64.exe", "4ECC338F9232817F19A3F0228BD3DE4FB8BDDABFFA65A94B9227C02A1545BB0D"),
        ("core/win-capture/data/inject-helper32.exe", "2BCD432D538EF4A9999FF9BE5BE1CD9079DFF94EB60C7E1AD0886BF6A822D122"),
        ("core/win-capture/data/get-graphics-offsets64.exe", "46AA1BD9B246D5165A27B597B791B3B6D5E8BF6A1B4008F510BC9995CCCEBDAC"),
        ("core/win-capture/data/get-graphics-offsets32.exe", "D761A8ABFC2AFB8392D561766A06A7D44D072558C49996DC78952CA221B6AD13"),
        ("core/win-capture/data/locale/en-US.ini", "1926AA49F72B7C99BD69C0FF67A8F15A20384156591554357E2D58B7F645F368"),
    ];

    // Official OBS-Studio-33.0.3-Windows-x64.zip, bin\64bit: obs.dll, its complete non-system import closure, and
    // libobs-winrt.dll, which the libobs graphics thread loads by name (its own imports are obs.dll and System32).
    private static readonly (string Name, string Sha256)[] Pinned =
    [
        ("obs.dll", "4AA1EFD403D8C61A54C2E72D04C9B94DAD9D53F0D96CD5D6E61B2FC218B67F0F"),
        ("libobs-d3d11.dll", "7A7BC8E5B34FA025C39FB371C3F14B2A10EA40D146BB40D220AFECE685421AFF"),
        ("w32-pthreads.dll", "02D181FDE6BEDAF9E740F10CD6D89EE9E5758844E7F3AF19E6C203112E92A3F2"),
        ("zlib.dll", "394B5996DC19E78FD10FA1B47D131C5791FAD3E455DA2CDE8A2A3360A17AE71C"),
        ("avcodec-62.dll", "F33398FCCFC88C3CE6C1432282C696CE3DC53DD37AB67D94664E36D90881A959"),
        ("avformat-62.dll", "7F4880D095C17676E31BEBBC741C66291799C011E2E417B98078E05359E792EE"),
        ("avutil-60.dll", "5FE631BD6B7D1031B58C10CDA3453EFAC2C19BF2D504D7296011AF9B3161897B"),
        ("swresample-6.dll", "8C08FEB5FBA01D9F2EE3A105DF5ED771811C72629AD68A6CFF0301ED3AA186AA"),
        ("swscale-9.dll", "80A4E580B67FD2C4367458691049DEA21B684BB45BB7475D9D7F6A0FBF79447E"),
        ("libx264-164.dll", "2ECE01D406A7349A73B14F14F8107893A4BF146856C7A715DD365B6360970D45"),
        ("librist.dll", "577B49C650D6D81242C444AC0BA39073D23AA74EB3BEA9BE18DB3D37E6856F8B"),
        ("srt.dll", "A5687046579D3246145E4A13248B7C98FC1D407E7ACD2ABB20FD40998BEB6097"),
        ("libobs-winrt.dll", "11D66A6D7C45069C8F0A148FB9EFF0DDFEF3E766F82496CCB62AA83DF22AB63D"),
    ];

    // The complete data\libobs directory of the same archive. libobs compiles these effects on demand, so the
    // exact set is verified and locked rather than the files reset happens to read.
    private static readonly (string Name, string Sha256)[] PinnedData =
    [
        ("area.effect", "3BF632F2AB2056CCAF74C1F56A34CADD5B29812CDB7CF967BF3E53757540CAA8"),
        ("bicubic_scale.effect", "A962B315CD03C3149DEDBFD128F5563CB6DF669DDE198A7632DE76C86E93C055"),
        ("bilinear_lowres_scale.effect", "EEBFD026DE29E8ECF62D90AE9646ECDD55FF2731CBCC366B47B5353C85965FA0"),
        ("color.effect", "5FE89AF99F707429BAE0985B65B93473547513EDC5F83C43738CA09CE3D0EEBE"),
        ("default_rect.effect", "45325B60C89C13FAEFD0533F34EEA048AD7EFB07C68EC5104F6B1F2EA44B615B"),
        ("default.effect", "707EF4C3B382BF55A250BCDF5B3A3A6E02979BD6E39B7F6DB9DD85FD06CB0CAF"),
        ("deinterlace_base.effect", "9C1735216BC3268791F711F821C935A8DE3FDEA0559D4031658050F6EE38221F"),
        ("deinterlace_blend_2x.effect", "A3D8C06245411E3E7A9F1BF0E185848DE8A542A16E42B7EECBF6CCDC4986445A"),
        ("deinterlace_blend.effect", "7CDD736089D0034B62FACFE17EC71DF6C347AEDD729E75C80F3842D50FACAB9C"),
        ("deinterlace_discard_2x.effect", "A67FA144B413473506C05EA923ADF62216D0CA9BCF2457861ED6987A58DE8283"),
        ("deinterlace_discard.effect", "E3F8E4F257CB18815F4E25493D3E385C2A7CB3D940556DD9C5D662561F7D08E9"),
        ("deinterlace_linear_2x.effect", "3F8565706207A1BB0CA672444DC47525C6B7ADC55C5A90A0BCB4044322D56A10"),
        ("deinterlace_linear.effect", "555E40CB29F9DC7CAB478D55A1717468835DFDEA7236D297F829C50AD366BD8D"),
        ("deinterlace_yadif_2x.effect", "AB376F38A814ED99C92133AABF430D9D7B52675BC5439813007A7C2AEAC960AC"),
        ("deinterlace_yadif.effect", "E627A3007DA2A896EFDC38D6FA7BE98A49446CC6B109D6AE0BB0F8F8A55E280D"),
        ("format_conversion.effect", "A11DD9A6D6924BFFE8EAAF52B31354F5714418332A046C8A1A922BC6BA5D5A07"),
        ("lanczos_scale.effect", "1219F404147DE1E0D97E489F7E05477B9CE08E0705B53DBBC3DEF036FACE9EC9"),
        ("opaque.effect", "CA56AFB3EF6D174DF1D5C7286EB5CEB98063D792B377285B6BE0D9421C312BF8"),
        ("premultiplied_alpha.effect", "3E299B84421F31B1E088E1BDC2325A69917A85BF3EB3D8D0D8EC7FAE93EC5600"),
        ("repeat.effect", "CF0A3D164891BC27DD525C3D1530721697892CADD8773D7067DFCC40B1F53194"),
        ("solid.effect", "8785767DDD87A2BE6F7F29FB7C3C2FD71816B0CD120CE2535CEB0C3E575A49AB"),
    ];

    private static int _warnings, _errors, _forwarded, _missingInstallerHooks;

    // Only fixed format strings from the pinned win-capture module. Never
    // format or export informational log arguments (target names/paths).
    private static int _gameHookStages;
    private static readonly (string Format, string Code)[] GameHookFormats =
    [
        ("[game-capture: '%s'] attempting to hook process: %s", "attempt"),
        ("[game-capture: '%s'] attempting to hook fullscreen process: %s", "unexpected-fullscreen-attempt"),
        ("[game-capture: '%s'] Game capture %s not found.  This is most likely due to security software. Please make sure that the OBS installation folder is excluded/ignored in the settings of the security software you are using.", "helper-missing"),
        ("[game-capture: '%s'] Game capture file '%s' not found.  This is most likely due to security software. Please make sure that the OBS installation folder is excluded/ignored in the settings of the security software you are using.", "hook-file-missing"),
        ("[game-capture: '%s'] Failed to create keepalive mutex: %lu", "keepalive-failed"),
        ("[game-capture: '%s'] hook not loaded yet, retrying..", "hook-not-loaded"),
        ("[game-capture: '%s'] init_hook_info: get_hook_info failed: %lu", "hook-info-missing"),
        ("[game-capture: '%s'] init_hook_info: failed to map data view: %lu", "hook-info-map-failed"),
        ("[game-capture: '%s'] init_hook_info: shared texture capture unavailable", "shared-texture-unavailable"),
        ("[game-capture: '%s'] init_pipe: failed to start pipe", "pipe-failed"),
        ("[game-capture: '%s'] hook_direct: inject failed: %d", "hook-attach-failed"),
        ("[game-capture: '%s'] Failed to create inject helper process: %lu", "helper-start-failed"),
        ("[game-capture: '%s'] cannot capture %s due to being blacklisted", "target-refused"),
        ("[game-capture: '%s'] inject process failed: %ld", "helper-failed"),
        ("[game-capture: '%s'] Starting capture", "capture-start"),
        ("[game-capture: '%s'] capture initializing!", "capture-initializing"),
        ("[game-capture: '%s'] cannot initialize hook, DLL hook version is %u.%u, current plugin hook major version is %d.%d", "hook-version-mismatch"),
        ("[game-capture: '%s'] memory capture successful", "memory-capture"),
        ("[game-capture: '%s'] shared texture capture successful", "shared-texture"),
        ("[game-capture: '%s'] init_capture_data failed", "capture-data-failed"),
        ("[game-capture: '%s'] init_shtex_capture: failed to open shared handle", "shared-handle-failed"),
        ("[game-capture: '%s'] capture stopped", "capture-stopped"),
        ("[game-capture: '%s'] existing hook found, signaling process: %s", "existing-hook"),
        ("[game-capture: '%s'] using direct hook", "direct-hook"),
        ("[game-capture: '%s'] using helper (%s hook)", "helper-hook"),
        ("[game-capture: '%s'] failed to open texture mutexes: %lu", "texture-mutex-failed"),
        ("load_graphics_offsets: Failed to start '%s'", "offset-helper-start-failed"),
        ("load_graphics_offsets: Failed to read from '%s'", "offset-helper-read-failed"),
        ("load_graphics_offsets: Failed to load string", "offset-parse-failed"),
    ];

    internal static string? GameHookStageFromFormat(string format)
    {
        foreach (var entry in GameHookFormats)
            if (string.Equals(entry.Format, format, StringComparison.Ordinal)) return entry.Code;
        return null;
    }

    // game-capture.c pipe_log: info("%s", data) relays the target hook's own
    // log lines. Classified privately into fixed codes; the formatted text
    // (which can name the target process) never leaves this process.
    private const string GameHookPipeFormat = "[game-capture: '%s'] %s";
    internal static readonly string[] GameHookPipeCodes =
    [
        "dll-loaded", "hooked-dxgi", "hooked-d3d12", "hooked-d3d9", "hooked-gl", "hooked-vulkan", "hooked-other",
        "swap-d3d10", "swap-d3d11", "swap-d3d12", "swap-other", "shtex-ok", "shmem-ok", "hook-error",
    ];
    private static int _gameHookPipe;

    internal static string? GameHookPipeCode(string message)
    {
        if (message.StartsWith("graphics-hook.dll loaded", StringComparison.Ordinal)) return "dll-loaded";
        if (message.StartsWith("Hooked ", StringComparison.Ordinal))
        {
            if (message.Contains("DXGI", StringComparison.Ordinal)) return "hooked-dxgi";
            if (message.Contains("D3D12", StringComparison.Ordinal)) return "hooked-d3d12";
            if (message.Contains("D3D9", StringComparison.Ordinal)) return "hooked-d3d9";
            if (message == "Hooked GL" || message.Contains("wgl", StringComparison.Ordinal) ||
                message.Contains("SwapBuffers", StringComparison.Ordinal)) return "hooked-gl";
            if (message.Contains("ulkan", StringComparison.Ordinal)) return "hooked-vulkan";
            return "hooked-other";
        }
        if (message.StartsWith("Found D3D10", StringComparison.Ordinal)) return "swap-d3d10";
        if (message.StartsWith("Found D3D11", StringComparison.Ordinal)) return "swap-d3d11";
        if (message.StartsWith("Found D3D12", StringComparison.Ordinal)) return "swap-d3d12";
        if (message.StartsWith("Found ", StringComparison.Ordinal)) return "swap-other";
        if (message.EndsWith("shared texture capture successful", StringComparison.Ordinal)) return "shtex-ok";
        if (message.EndsWith("memory capture successful", StringComparison.Ordinal)) return "shmem-ok";
        if (message.Contains("failed", StringComparison.OrdinalIgnoreCase)) return "hook-error";
        return null;
    }

    // "none" when the target hook never relayed a classified line (its pipe
    // connects only once a hooked present reaches capture initialization).
    internal static string GameHookPipeSummary()
    {
        int seen = Volatile.Read(ref _gameHookPipe);
        var codes = GameHookPipeCodes.Where((_, i) => (seen & (1 << i)) != 0).ToArray();
        return codes.Length == 0 ? "none" : string.Join(",", codes);
    }

    private static void ObserveGameHookPipe(IntPtr args)
    {
        byte* buffer = stackalloc byte[1024];
        int n = __stdio_common_vsprintf(StandardSnprintfBehavior, buffer, 1024, GameHookPipeFormatUtf8, IntPtr.Zero, args);
        if (n <= 0) return;
        string text = Encoding.UTF8.GetString(buffer, Math.Min(n, 1023));
        int body = text.IndexOf("'] ", StringComparison.Ordinal);
        if (body < 0 || GameHookPipeCode(text[(body + 3)..]) is not { } code) return;
        int flag = 1 << Array.IndexOf(GameHookPipeCodes, code);
        Interlocked.Or(ref _gameHookPipe, flag);
    }

    private static readonly IntPtr GameHookPipeFormatUtf8 = Marshal.StringToCoTaskMemUTF8(GameHookPipeFormat);

    private static void ObserveGameHookStage(IntPtr format, IntPtr args)
    {
        // OBS uses a static C format for these messages. Ignore all other
        // messages, and emit each code at most once for the one-target host.
        var value = Marshal.PtrToStringUTF8(format);
        if (value is null ||
            (!value.StartsWith("[game-capture: '%s'] ", StringComparison.Ordinal) &&
             !value.StartsWith("load_graphics_offsets: ", StringComparison.Ordinal))) return;
        if (string.Equals(value, GameHookPipeFormat, StringComparison.Ordinal))
        {
            ObserveGameHookPipe(args);
            return;
        }
        for (int i = 0; i < GameHookFormats.Length; i++)
        {
            if (!string.Equals(GameHookFormats[i].Format, value, StringComparison.Ordinal)) continue;
            int flag = 1 << i;
            if ((Interlocked.Or(ref _gameHookStages, flag) & flag) == 0)
                Emit("game-hook-stage " + GameHookFormats[i].Code);
            return;
        }
    }

    private static int Main(string[] args)
    {
        // UTF-8 protocol output without changing the console code page.
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
        try
        {
            return args switch
            {
                ["--installed-obs-preflight"] => InstalledObsPreflight(),
                ["--bundled-obs-preflight"] => BundledObsPreflight(),
                _ => Run(args),
            };
        }
        catch (Exception ex)
        {
            Emit("failed unexpected " + ex.GetType().Name);
            return Unexpected;
        }
    }

    private static int BundledObsPreflight()
    {
        string appDirectory = Path.Combine(AppContext.BaseDirectory, "..", "..");
        var locks = new List<FileStream>();
        try
        {
            if (VerifyTrialPayload(ObsStockModuleGate.BundledRuntime(appDirectory), locks) is { } failure)
            {
                Emit(failure);
                return PayloadMismatch;
            }
            Emit($"bundled-obs-preflight payload-matched version={ExpectedVersion} module=none");
            return Ok;
        }
        finally
        {
            foreach (var stream in locks) stream.Dispose();
        }
    }

    private static int InstalledObsPreflight()
    {
        // OBS is commonly installed from the Windows installer under 64-bit Program Files.
        // Keep this diagnostic source-free and separate from every libobs startup path.
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!Path.IsPathFullyQualified(programFiles) || !Path.IsPathFullyQualified(programData))
        {
            Emit("installed-obs-preflight refused folders-unavailable");
            return PayloadMismatch;
        }

        string installed = Path.Combine(programFiles, "obs-studio");
        string shared = Path.Combine(programData, "obs-studio-hook");
        var refusals = ObsStockModuleGate.InstalledLayoutRefusals(
            path => ReadHash(Path.Combine(installed, path)), path => ReadHash(Path.Combine(shared, path)));
        foreach (string refusal in refusals) Emit("installed-obs-preflight refused " + refusal);
        if (refusals.Count != 0) return PayloadMismatch;
        Emit($"installed-obs-preflight layout-matched version={ObsStockModuleGate.InstalledVersion} module=none");
        return Ok;

        static string? ReadHash(string path)
        {
            try
            {
                using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return Convert.ToHexString(SHA256.HashData(stream));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    private static int Run(string[] args)
    {
        if (!TryParse(args, out string runtime, out string scratch, out int startTimeoutMs, out bool targetControl, out string? stockModule,
            out uint trialWidth, out uint trialHeight, out uint trialFps, out string? trialEvent, out bool layoutProbe,
            out bool bundledGame, out bool bundledInitProbe, out uint adapter, out bool cursor, out bool limitHookFramerate,
            out bool moduleLocalProbe))
        {
            Emit("failed arguments");
            return BadArguments;
        }
        // libobs looks for data/libobs/ and ../../data/libobs/ in the working directory before the
        // pinned runtime, so the launcher starts the host in a fresh empty directory with neither.
        string cwd = Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory);
        if (!string.Equals(cwd, scratch, StringComparison.OrdinalIgnoreCase)
            || Directory.EnumerateFileSystemEntries(scratch).Any()
            || (!bundledGame && !bundledInitProbe && Directory.Exists(Path.Combine(scratch, "..", "..", "data", "libobs"))))
        {
            Emit("failed working-directory");
            return BadArguments;
        }

        bool gameTrial = trialEvent is not null;
        if (bundledInitProbe && (gameTrial || bundledGame || layoutProbe || targetControl ||
            stockModule != ObsStockModuleGate.WinCapture ||
            !string.Equals(runtime, ObsStockModuleGate.BundledRuntime(Path.Combine(AppContext.BaseDirectory, "..", "..")),
                StringComparison.OrdinalIgnoreCase)))
        {
            Emit("failed bundled-init-probe-scope");
            return BadArguments;
        }

        // The positive layout diagnostic is source-free and cannot be combined
        // with any module, target protocol or trial.
        if (layoutProbe && (gameTrial || targetControl || stockModule != null))
        {
            Emit("failed layout-probe-scope");
            return BadArguments;
        }
        // Independently refuse direct invocation before loading any OBS DLL,
        // creating a capture lease or starting the module's updater/helpers.
        if (!bundledGame && gameTrial && ObsStockModuleGate.PrivateTrialRefusal is { } refusal)
        {
            Emit("private-trial-refused " + refusal);
            return ModuleRefused;
        }
        if (!bundledGame && gameTrial && (stockModule != ObsStockModuleGate.WinCapture ||
            !ObsPrivateGameTrial.Allowed(runtime,scratch,targetControl,trialWidth,trialHeight,trialFps,trialEvent)))
        {
            Emit("failed private-game-trial-scope");
            return BadArguments;
        }
        string bin = Path.Combine(runtime, "bin", "64bit");
        string data = Path.Combine(runtime, "data", "libobs");
        // Use the app-local bundle with the same guarded layout as the initialization probe.
        if (bundledGame)
        {
            if (!gameTrial || layoutProbe || !targetControl || stockModule != ObsStockModuleGate.WinCapture ||
                !string.Equals(runtime, ObsStockModuleGate.BundledRuntime(Path.Combine(AppContext.BaseDirectory, "..", "..")), StringComparison.OrdinalIgnoreCase) ||
                !ObsPrivateGameTrial.ValidTargetScope(targetControl, trialWidth, trialHeight, trialFps, trialEvent))
            {
                Emit("failed bundled-game-scope");
                return ModuleRefused;
            }
        }
        // Held without write or delete sharing until exit, so a verified file cannot be replaced before the loader maps it.
        var locks = new List<FileStream>();
        using var localLayout = bundledInitProbe || bundledGame || moduleLocalProbe ? ObsPrivateInitLayout.PrepareModuleLocal(scratch, runtime) : null;
        try
        {
            if (VerifyPins(bin, "", Pinned, locks) is string binFailure)
            {
                Emit(binFailure);
                return PayloadMismatch;
            }
            // Data is verified after the libraries; an extra entry could be picked up by a by-name lookup.
            if (VerifyPins(data, "data/", PinnedData, locks) is string dataFailure)
            {
                Emit(dataFailure);
                return PayloadMismatch;
            }
            try
            {
                var expected = PinnedData.Select(pin => pin.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (Directory.EnumerateFileSystemEntries(data).Select(Path.GetFileName).FirstOrDefault(n => !expected.Contains(n!)) is string extra)
                {
                    Emit("failed payload-extra data/" + (extra.Length <= 64 ? extra : "?"));
                    return PayloadMismatch;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Emit("failed payload-missing data");
                return PayloadMismatch;
            }
            // Only a requested module is verified (and locked); a module-free host never touches its files.
            if (stockModule is not null && VerifyPins(runtime, "module/", PinnedWinCapture, locks) is string moduleFailure)
            {
                Emit(moduleFailure);
                return PayloadMismatch;
            }

            if ((gameTrial || layoutProbe || bundledInitProbe) && (VerifyTrialPayload(runtime, locks) is string trialFailure))
            {
                Emit(trialFailure);
                return PayloadMismatch;
            }
            Emit("waiting pid=" + Environment.ProcessId);
            var command = Task.Run(Console.In.ReadLine);
            if (!command.Wait(startTimeoutMs) || command.Result?.Trim() != "start")
            {
                Emit("failed no-start");
                return ProtocolTimeout;
            }
            using var layout = gameTrial && !bundledGame || layoutProbe && !moduleLocalProbe ? ObsPrivateInitLayout.Prepare(scratch) : null;
            using var trial = gameTrial ? new ObsPrivateGameTrial(trialWidth, trialHeight, trialFps, trialEvent!, adapter, cursor, limitHookFramerate) : null;
            return Host(runtime, bin, data, scratch, targetControl, stockModule, trial, layout, layoutProbe, localLayout: localLayout);
        }
        finally
        {
            foreach (FileStream stream in locks) stream.Dispose();
        }
    }

    private static int Host(string runtime, string bin, string data, string scratch, bool targetControl,
        string? stockModule, ObsPrivateGameTrial? trial, ObsPrivateInitLayout? layout, bool layoutProbe, ObsPrivateInitLayout? localLayout = null)
    {
        IntPtr self = GetCurrentProcess();
        int gpuBefore = GpuPriority(self);
        uint cpuBefore = GetPriorityClass(self);

        // Only the application directory, the pinned runtime and System32: never PATH, the working
        // directory or an installed OBS.
        if (!SetDefaultDllDirectories(LoadLibrarySearchDefaultDirs) || AddDllDirectory(bin) == IntPtr.Zero)
        {
            Emit("failed load-policy");
            return LoadFailed;
        }
        IntPtr obs = LoadLibraryExW(Path.Combine(bin, "obs.dll"), IntPtr.Zero, LoadLibrarySearchDllLoadDir | LoadLibrarySearchDefaultDirs);
        if (obs == IntPtr.Zero)
        {
            Emit("failed load 0x" + Marshal.GetLastPInvokeError().ToString("X8"));
            return LoadFailed;
        }
        Libobs api;
        try { api = new Libobs(obs); }
        catch (EntryPointNotFoundException)
        {
            Emit("failed exports");
            return LoadFailed;
        }

        api.SetLogHandler(&OnLog, IntPtr.Zero);
        string version = Marshal.PtrToStringUTF8((IntPtr)api.GetVersionString()) ?? "";
        if (version != ExpectedVersion)
        {
            Emit("failed version " + (version.Length <= 32 ? version : "?"));
            return WrongVersion;
        }

        if (layoutProbe)
        {
            // Real pinned libobs filesystem function; no obs_startup,
            // no module load, no graphics session or target command.
            var probeLayout = layout ?? localLayout!;
            if (localLayout != null) localLayout.RequireModuleLocal();
            else probeLayout.RequireSealed();
            var mkdir = (delegate* unmanaged[Cdecl]<IntPtr, int>)NativeLibrary.GetExport(obs, "os_mkdir");
            // Exercise both branches used by update_info_create: the existing
            // cache is allowed, but creating its .temp child must fail.
            int cacheResult = 0;
            WithUtf8(probeLayout.CachePath.Replace('\\', '/'), path => { cacheResult = mkdir(path); return true; });
            int mkdirResult = 0;
            WithUtf8(probeLayout.TempPath.Replace('\\', '/'), path => { mkdirResult = mkdir(path); return true; });
            if (cacheResult != 1 || mkdirResult != -1 || Path.Exists(probeLayout.TempPath) || api.Initialized() ||
                GetModuleHandleW("win-capture.dll") != IntPtr.Zero ||
                ForeignPinnedModule(bin) is not null)
            {
                Emit("failed layout-probe");
                return SourceFailed;
            }
            if (localLayout != null) localLayout.RequireModuleLocal();
            else probeLayout.RequireSealed();
            Emit($"{(localLayout != null ? "module-local-layout-probe" : "layout-probe")} mkdir={mkdirResult} initialized=False module=none target=none");
            return Ok;
        }

        // A requested module is decided before libobs starts: a refusal leaves nothing initialized.
        ModuleApi modules = default;
        if (stockModule is not null)
        {
            try { modules = new ModuleApi(obs); }
            catch (EntryPointNotFoundException)
            {
                Emit("failed module-exports");
                return LoadFailed;
            }
            if (localLayout is null)
            {
                StockModuleEnvironment environment = ProbeStockModuleEnvironment();
                // Private layout must never discard the ordinary stock-module
                // verdict. Any future contained initialization needs a separately
                // reviewed admission protocol, not a trial argument exception.
                var refusals = ObsStockModuleGate.Refusals(stockModule, environment, ApprovedInitEffects);
                if (refusals.Count > 0)
                {
                    Emit($"module-refused {stockModule} abi=ok hook-directory={environment.HookDirectoryPresent} " +
                         $"vulkan-layer={environment.VulkanLayerRegistered} installed-obs={environment.InstalledObsPresent} " +
                         "reasons=" + string.Join(',', refusals));
                    return ModuleRefused;
                }
            }
        }

        string moduleConfig = scratch.Replace('\\', '/') + "/plugin_config/";
        if (!WithUtf8("en-US", locale => WithUtf8(moduleConfig, config => api.Startup(locale, config, IntPtr.Zero))))
        {
            Emit("failed startup");
            return StartupFailed;
        }
        int result = Ok;
        IntPtr graphics = Marshal.StringToCoTaskMemUTF8("libobs-d3d11");
        try
        {
            WithUtf8(data.Replace('\\', '/') + "/", path => { api.AddDataPath(path); return true; });
            var audio = new ObsAudioInfo { SamplesPerSec = 48000, Speakers = SpeakersStereo };
            var video = new ObsVideoInfo
            {
                GraphicsModule = graphics, FpsNum = trial?.Fps ?? 30, FpsDen = 1,
                BaseWidth = trial?.Width ?? 640, BaseHeight = trial?.Height ?? 360,
                OutputWidth = trial?.Width ?? 640, OutputHeight = trial?.Height ?? 360,
                OutputFormat = VideoFormatNv12, Adapter = trial?.Adapter ?? 0, GpuConversion = 1,
                Colorspace = VideoCs709, Range = VideoRangePartial, ScaleType = ScaleBicubic,
            };
            int videoResult;
            if (api.ResetAudio(&audio) == 0)
            {
                Emit("failed audio-reset");
                result = AudioFailed;
            }
            else if ((videoResult = api.ResetVideo(&video)) != VideoSuccess)
            {
                Emit("failed video-reset " + videoResult);
                result = VideoFailed;
            }
            else
            {
                // libobs-d3d11 raises this process to REALTIME (HIGH with hardware scheduling) and the device's
                // GPU thread priority while it creates the device. The host must not compete with the game it
                // records, so both are returned to normal and checked again after a source has rendered.
                string raised = Priorities(api, self);
                bool lowered = LowerPriorities(api, self);
                string afterReset = Priorities(api, self);
                uint frames = 0;
                if (!lowered || afterReset != NormalPriorities)
                {
                    Emit($"failed gpu-priority {gpuBefore}->{raised}->{afterReset}");
                    result = PriorityFailed;
                }
                else if (trial == null && !SceneLifecycle(api, out frames))
                {
                    Emit("failed scene-lifecycle frames=" + frames);
                    result = SourceFailed;
                }
                else if (Priorities(api, self) is var afterScene && afterScene != NormalPriorities)
                {
                    Emit($"failed gpu-priority-after-scene {afterScene}");
                    result = PriorityFailed;
                }
                else if (ForeignPinnedModule(bin) is string foreign)
                {
                    Emit("failed module-origin " + foreign);
                    result = LoadFailed;
                }
                else if (stockModule is not null && !LoadStockModuleChecked(modules, runtime, stockModule, layout, localLayout))
                {
                    result = LoadFailed;
                }
                else
                {
                    localLayout?.RequireModuleLocal();
                    if (localLayout == null || trial != null)
                    {
                        Emit($"ready gpu-priority={gpuBefore}->{raised}->{afterReset} scene-frames={frames} " +
                             $"priority-class=0x{cpuBefore:X}->0x{GetPriorityClass(self):X}");
                        var targets = new ObsTargetControl(targetControl, Win32TargetProbe.Instance, WinEventLifetimeWatcher.Instance,
                            (uint)Environment.ProcessId, trial is null ? null : (target, admitted) =>
                                trial.Capture(obs, target, admitted,
                                    handle => Emit(FormattableString.Invariant($"texture-handle {handle}")), Emit));
                        bool endOfInput = ObsTargetLoop.Run(targets, new ConsoleLineSource(Console.In), Emit, ObsTargetLoop.MonotonicMs);
                        Emit((endOfInput ? "stopping end-of-input" : "stopping") + " gpu-priority=" + Priorities(api, self));
                    }
                }
            }
        }
        finally
        {
            for (int i = 0; i < 10 && api.WaitForDestroyQueue() != 0; i++) { }
            api.Shutdown();
            Marshal.FreeCoTaskMem(graphics);
        }
        string after = Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory);
        if (localLayout != null && result == Ok)
        {
            localLayout.RequireModuleLocal();
            if (api.Initialized()) return StartupFailed;
            if (trial == null) Emit("bundled-init-probe module-local target=none");
        }
        Emit($"stopped initialized={api.Initialized()} allocs={api.Allocations()} warnings={_warnings} errors={_errors} " +
             $"cwd={(string.Equals(after, scratch, StringComparison.OrdinalIgnoreCase) ? "unchanged" : "changed")}");
        return result;
    }

    private static bool LoadStockModuleChecked(in ModuleApi modules, string runtime, string name, ObsPrivateInitLayout? layout, ObsPrivateInitLayout? localLayout)
    {
        // A future separately authorized private trial must retain the
        // filesystem guard through the entire module lifetime.
        layout?.RequireSealed();
        localLayout?.RequireModuleLocal();
        Interlocked.Exchange(ref _missingInstallerHooks, 0);
        return LoadStockModule(modules, runtime, name, localLayout != null);
    }

    private static bool TryParse(string[] args, out string runtime, out string scratch, out int startTimeoutMs, out bool targetControl,
        out string? stockModule, out uint trialWidth, out uint trialHeight, out uint trialFps, out string? trialEvent,
        out bool layoutProbe, out bool bundledGame, out bool bundledInitProbe, out uint adapter, out bool cursor, out bool limitHookFramerate,
        out bool moduleLocalProbe)
    {
        runtime = scratch = "";
        startTimeoutMs = 10_000;
        targetControl = false;
        stockModule = null;
        trialWidth = trialHeight = trialFps = 0;
        trialEvent = null;
        layoutProbe = false;
        moduleLocalProbe = false;
        bundledGame = false;
        bundledInitProbe = false;
        adapter = 0;
        cursor = false;
        limitHookFramerate = false;
        bool limiterSpecified = false;
        for (int i = 0; i + 1 < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--runtime": runtime = args[i + 1]; break;
                case "--scratch": scratch = args[i + 1]; break;
                case "--start-timeout-ms" when int.TryParse(args[i + 1], out int ms) && ms is > 0 and <= 600_000: startTimeoutMs = ms; break;
                case "--target-control" when args[i + 1] is "on" or "off": targetControl = args[i + 1] == "on"; break;
                case "--stock-module" when args[i + 1] == ObsStockModuleGate.WinCapture: stockModule = args[i + 1]; break;
                case "--trial-width" when uint.TryParse(args[i+1],out uint w): trialWidth=w; break;
                case "--trial-height" when uint.TryParse(args[i+1],out uint h): trialHeight=h; break;
                case "--trial-fps" when uint.TryParse(args[i+1],out uint f): trialFps=f; break;
                case "--trial-event" when trialEvent is null: trialEvent=args[i+1]; break;
                case "--trial-adapter" when uint.TryParse(args[i + 1], out uint index): adapter = index; break;
                case "--trial-cursor" when args[i + 1] == "on": cursor = true; break;
                case "--trial-limit-framerate" when !limiterSpecified && args[i + 1] is "on" or "off":
                    limiterSpecified = true; limitHookFramerate = args[i + 1] == "on"; break;
                case "--bundled-game" when !bundledGame && args[i+1] == "on": bundledGame=true; break;
                case "--bundled-init-probe" when !bundledInitProbe && args[i+1] == "on": bundledInitProbe=true; break;
                case "--layout-probe" when !layoutProbe && args[i+1] is "on" or "module-local":
                    layoutProbe = true; moduleLocalProbe = args[i+1] == "module-local"; break;
                default: return false;
            }
        }
        if (limiterSpecified && (!bundledGame || trialEvent is null)) return false;
        if (trialEvent is null && (trialWidth != 0 || trialHeight != 0 || trialFps != 0 || adapter != 0 || cursor)) return false;
        if (args.Length % 2 != 0 || !Path.IsPathFullyQualified(runtime) || !Path.IsPathFullyQualified(scratch)
            || !Directory.Exists(runtime) || !Directory.Exists(scratch))
            return false;
        runtime = Path.TrimEndingDirectorySeparator(Path.GetFullPath(runtime));
        scratch = Path.TrimEndingDirectorySeparator(Path.GetFullPath(scratch));
        return true;
    }

    /// <summary>The first pinned library that libobs mapped from anywhere other than the verified runtime.</summary>
    private static string? ForeignPinnedModule(string bin)
    {
        var buffer = new char[1024];
        foreach ((string name, _) in Pinned)
        {
            IntPtr module = GetModuleHandleW(name);
            if (module == IntPtr.Zero) continue; // Not every closure library is mapped by a module-free start.
            uint length = GetModuleFileNameW(module, buffer, (uint)buffer.Length);
            string path = new(buffer, 0, (int)length);
            if (!string.Equals(path, Path.Combine(bin, name), StringComparison.OrdinalIgnoreCase)) return name;
        }
        return null;
    }

    /// <summary>Hashes and share-locks each pinned file in <paramref name="directory"/>; the first failure, or null.</summary>
    private static string? VerifyPins(string directory, string label, (string Name, string Sha256)[] pins, List<FileStream> locks)
    {
        foreach ((string name, string sha) in pins)
        {
            string path = Path.Combine(directory, name);
            FileStream stream;
            try
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "failed payload-missing " + label + name;
            }
            locks.Add(stream);
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(sha, StringComparison.Ordinal))
                return "failed payload-mismatch " + label + name;
        }
        return null;
    }

    private const int GpuSchedulingNormal = 2;
    private const string NormalPriorities = "2/0";

    /// <summary>"process/device": the D3DKMT scheduling class of this process and the libobs device's GPU thread priority.</summary>
    private static string Priorities(Libobs api, IntPtr self)
    {
        int device = int.MinValue;
        WithDxgiDevice(api, dxgi =>
        {
            int value;
            if (((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)VTable(dxgi, 11))(dxgi, &value) >= 0) device = value;
            return true;
        });
        return GpuPriority(self) + "/" + (device == int.MinValue ? "?" : device.ToString());
    }

    private static bool LowerPriorities(Libobs api, IntPtr self) =>
        D3DKMTSetProcessSchedulingPriorityClass(self, GpuSchedulingNormal) == 0
        && WithDxgiDevice(api, dxgi => ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)VTable(dxgi, 10))(dxgi, 0) >= 0);

    /// <summary>Runs <paramref name="use"/> on the libobs device's IDXGIDevice inside the graphics context.</summary>
    private static bool WithDxgiDevice(Libobs api, Func<IntPtr, bool> use)
    {
        api.EnterGraphics();
        try
        {
            IntPtr device = api.GetDeviceObject(); // ID3D11Device*, owned by libobs; not released here.
            if (device == IntPtr.Zero) return false;
            Guid iid = IidDxgiDevice;
            IntPtr dxgi;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)VTable(device, 0))(device, &iid, &dxgi) < 0 || dxgi == IntPtr.Zero)
                return false;
            try { return use(dxgi); }
            finally { ((delegate* unmanaged[Stdcall]<IntPtr, uint>)VTable(dxgi, 2))(dxgi); }
        }
        finally
        {
            api.LeaveGraphics();
        }
    }

    private static IntPtr VTable(IntPtr instance, int slot) => (*(IntPtr**)instance)[slot];

    // IDXGIDevice; vtable 0 QueryInterface, 2 Release, 10 SetGPUThreadPriority, 11 GetGPUThreadPriority.
    private static readonly Guid IidDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");

    /// <summary>
    /// Shows an empty private libobs scene on output channel 0 until the graphics thread has rendered a few
    /// frames, then clears the channel and releases it. A scene is built into libobs, so no module is loaded.
    /// </summary>
    private static bool SceneLifecycle(Libobs api, out uint frames)
    {
        frames = 0;
        IntPtr name = Marshal.StringToCoTaskMemUTF8("qc-probe-scene");
        IntPtr scene = api.CreatePrivateScene(name);
        Marshal.FreeCoTaskMem(name);
        if (scene == IntPtr.Zero) return false;
        try
        {
            IntPtr source = api.SceneSource(scene);
            if (source == IntPtr.Zero) return false;
            uint start = api.TotalFrames();
            api.SetOutputSource(0, source);
            long deadline = Environment.TickCount64 + 3000;
            while ((frames = api.TotalFrames() - start) < 5 && Environment.TickCount64 < deadline) Thread.Sleep(15);
            api.SetOutputSource(0, IntPtr.Zero);
            return frames >= 5;
        }
        finally
        {
            api.SetOutputSource(0, IntPtr.Zero);
            api.ReleaseScene(scene);
            for (int i = 0; i < 10 && api.WaitForDestroyQueue() != 0; i++) { }
        }
    }

    private static int GpuPriority(IntPtr process) =>
        D3DKMTGetProcessSchedulingPriorityClass(process, out int value) == 0 ? value : -1;

    private static bool WithUtf8(string value, Func<IntPtr, bool> use)
    {
        IntPtr text = Marshal.StringToCoTaskMemUTF8(value);
        try { return use(text); }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    private static void Emit(string message) => Console.Out.WriteLine(Prefix + message);

    // Forwards only libobs warnings and errors, bounded and without the user's folder name. Information lines
    // describe the hardware and system and never leave this process.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnLog(int level, IntPtr format, IntPtr args, IntPtr param)
    {
        try
        {
            ObserveGameHookStage(format, args);
            if (level > LogWarning) return;
            if (level <= LogError) Interlocked.Increment(ref _errors);
            else Interlocked.Increment(ref _warnings);

            byte* buffer = stackalloc byte[1024];
            int n = __stdio_common_vsprintf(StandardSnprintfBehavior, buffer, 1024, format, IntPtr.Zero, args);
            string text = n < 0 ? "?" : Encoding.UTF8.GetString(buffer, Math.Min(n, 1023));
            if (text == "update_hook_file: source graphics-hook32.dll missing")
                Interlocked.Or(ref _missingInstallerHooks, 1);
            if (text == "update_hook_file: source graphics-hook64.dll missing")
                Interlocked.Or(ref _missingInstallerHooks, 2);
            if (Interlocked.Increment(ref _forwarded) > 50) return;
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (profile.Length >= 4)
                text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
                    .Replace(profile.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            text = text.ReplaceLineEndings(" ");
            Emit((level <= LogError ? "log error " : "log warning ") + (text.Length <= 240 ? text : text[..240]));
        }
        catch
        {
            // Never let an exception cross back into libobs.
        }
    }

    private const int LogError = 100, LogWarning = 200;
    private const ulong StandardSnprintfBehavior = 0x2;
    private const int VideoFormatNv12 = 2, VideoCs709 = 2, VideoRangePartial = 1, ScaleBicubic = 2, SpeakersStereo = 2, VideoSuccess = 0;
    private const uint LoadLibrarySearchDllLoadDir = 0x100, LoadLibrarySearchDefaultDirs = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct ObsVideoInfo
    {
        public IntPtr GraphicsModule;
        public uint FpsNum, FpsDen, BaseWidth, BaseHeight, OutputWidth, OutputHeight;
        public int OutputFormat;
        public uint Adapter;
        public byte GpuConversion;
        public int Colorspace, Range, ScaleType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObsAudioInfo
    {
        public uint SamplesPerSec;
        public int Speakers;
    }

    /// <summary>
    /// Ported from Kairos ObsHost.ModulePaths and ObsHost.LoadModule (and the post-load/log-loaded tail of
    /// ObsHost.Start), GPL-2.0-or-later: opens and initializes one stock module from the pinned runtime's
    /// core\&lt;name&gt;\ and core\&lt;name&gt;\data\, then finishes loading. Kairos records a failed module and
    /// carries on; here any failure ends the host. Reached only when <see cref="ObsStockModuleGate"/> raised nothing.
    /// </summary>
    private static bool LoadStockModule(in ModuleApi modules, string runtime, string name, bool verifyModuleLocal)
    {
        string binary = Path.Combine(runtime, "core", name, name + ".dll");
        string moduleData = Path.Combine(runtime, "core", name, "data") + Path.DirectorySeparatorChar;
        IntPtr module = IntPtr.Zero;
        // libobs derives the module name (and its config subdirectory) using a forward slash.
        IntPtr path = Marshal.StringToCoTaskMemUTF8(binary.Replace('\\', '/')),
            dataPath = Marshal.StringToCoTaskMemUTF8(moduleData.Replace('\\', '/'));
        int opened;
        try { opened = modules.Open(&module, path, dataPath); }
        finally
        {
            Marshal.FreeCoTaskMem(path);
            Marshal.FreeCoTaskMem(dataPath);
        }
        if (opened != ModuleSuccess || module == IntPtr.Zero)
        {
            Emit($"failed module-open {name} {opened}");
            return false;
        }
        if (verifyModuleLocal && !modules.UsesPinnedData(module, moduleData))
        {
            Emit("failed module-data-origin");
            return false;
        }
        if (!modules.Init(module))
        {
            Emit($"failed module-init {name}");
            return false;
        }
        if (verifyModuleLocal && Volatile.Read(ref _missingInstallerHooks) != 3)
        {
            Emit("failed module-local-init-evidence");
            return false;
        }
        modules.PostLoad();
        modules.LogLoaded();
        Emit($"module-loaded {name}");
        return true;
    }

    /// <summary>Read-only: what an installed OBS already owns that win-capture's initialization would replace or shadow.</summary>
    private static StockModuleEnvironment ProbeStockModuleEnvironment()
    {
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        bool hook = programData.Length > 0 && Directory.Exists(Path.Combine(programData, "obs-studio-hook"));
        bool layer = HasObsVulkanLayer(Microsoft.Win32.Registry.LocalMachine) || HasObsVulkanLayer(Microsoft.Win32.Registry.CurrentUser);
        bool installed;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"Software\OBS Studio", writable: false);
            installed = key is not null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            installed = true; // Unreadable is treated as present.
        }
        installed |= programFiles.Length > 0 && Directory.Exists(Path.Combine(programFiles, "obs-studio"));
        return new StockModuleEnvironment(hook, layer, installed);
    }

    private static bool HasObsVulkanLayer(Microsoft.Win32.RegistryKey hive)
    {
        try
        {
            using var key = hive.OpenSubKey(@"Software\Khronos\Vulkan\ImplicitLayers", writable: false);
            return key?.GetValueNames().Any(n => n.Contains("obs-vulkan", StringComparison.OrdinalIgnoreCase)) == true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true; // Unreadable is treated as present.
        }
    }

    private const int ModuleSuccess = 0;

    // The module ABI Kairos Native/Obs.cs declares for libobs 33.0.3, resolved from the same obs.dll handle.
    private readonly struct ModuleApi(IntPtr module)
    {
        private readonly delegate* unmanaged[Cdecl]<IntPtr*, IntPtr, IntPtr, int> _open = (delegate* unmanaged[Cdecl]<IntPtr*, IntPtr, IntPtr, int>)NativeLibrary.GetExport(module, "obs_open_module");
        private readonly delegate* unmanaged[Cdecl]<IntPtr, byte> _init = (delegate* unmanaged[Cdecl]<IntPtr, byte>)NativeLibrary.GetExport(module, "obs_init_module");
        private readonly delegate* unmanaged[Cdecl]<void> _postLoad = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(module, "obs_post_load_modules");
        private readonly delegate* unmanaged[Cdecl]<void> _logLoaded = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(module, "obs_log_loaded_modules");
        private readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr> _findFile =
            (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr>)NativeLibrary.GetExport(module, "obs_find_module_file");
        private readonly delegate* unmanaged[Cdecl]<IntPtr, void> _free =
            (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(module, "bfree");

        public bool UsesPinnedData(IntPtr handle, string directory)
        {
            var findFile = _findFile;
            var free = _free;
            foreach (string name in new[] { "graphics-hook32.dll", "graphics-hook64.dll",
                "inject-helper32.exe", "inject-helper64.exe", "get-graphics-offsets32.exe", "get-graphics-offsets64.exe" })
            {
                if (!WithUtf8(name, file =>
                {
                    IntPtr resolved = findFile(handle, file);
                    try
                    {
                        string? path = Marshal.PtrToStringUTF8(resolved);
                        return path != null && Path.IsPathFullyQualified(path) &&
                            string.Equals(Path.GetFullPath(path), Path.Combine(directory, name), StringComparison.OrdinalIgnoreCase);
                    }
                    finally { if (resolved != IntPtr.Zero) free(resolved); }
                })) return false;
            }
            return true;
        }

        public int Open(IntPtr* result, IntPtr path, IntPtr dataPath) => _open(result, path, dataPath);
        public bool Init(IntPtr handle) => _init(handle) != 0;
        public void PostLoad() => _postLoad();
        public void LogLoaded() => _logLoaded();
    }

    // Resolved from the explicitly loaded obs.dll handle, never by name search.
    private readonly struct Libobs(IntPtr module)
    {
        private readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, byte> _startup = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, byte>)NativeLibrary.GetExport(module, "obs_startup");
        private readonly delegate* unmanaged[Cdecl]<void> _shutdown = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(module, "obs_shutdown");
        private readonly delegate* unmanaged[Cdecl]<byte> _initialized = (delegate* unmanaged[Cdecl]<byte>)NativeLibrary.GetExport(module, "obs_initialized");
        private readonly delegate* unmanaged[Cdecl]<byte> _waitForDestroyQueue = (delegate* unmanaged[Cdecl]<byte>)NativeLibrary.GetExport(module, "obs_wait_for_destroy_queue");
        private readonly delegate* unmanaged[Cdecl]<ObsVideoInfo*, int> _resetVideo = (delegate* unmanaged[Cdecl]<ObsVideoInfo*, int>)NativeLibrary.GetExport(module, "obs_reset_video");
        private readonly delegate* unmanaged[Cdecl]<ObsAudioInfo*, byte> _resetAudio = (delegate* unmanaged[Cdecl]<ObsAudioInfo*, byte>)NativeLibrary.GetExport(module, "obs_reset_audio");
        private readonly delegate* unmanaged[Cdecl]<IntPtr, void> _addDataPath = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(module, "obs_add_data_path");
        private readonly delegate* unmanaged[Cdecl]<byte*> _versionString = (delegate* unmanaged[Cdecl]<byte*>)NativeLibrary.GetExport(module, "obs_get_version_string");
        private readonly delegate* unmanaged[Cdecl]<long> _allocations = (delegate* unmanaged[Cdecl]<long>)NativeLibrary.GetExport(module, "bnum_allocs");
        private readonly delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<int, IntPtr, IntPtr, IntPtr, void>, IntPtr, void> _setLogHandler =
            (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<int, IntPtr, IntPtr, IntPtr, void>, IntPtr, void>)NativeLibrary.GetExport(module, "base_set_log_handler");

        private readonly delegate* unmanaged[Cdecl]<void> _enterGraphics = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(module, "obs_enter_graphics");
        private readonly delegate* unmanaged[Cdecl]<void> _leaveGraphics = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(module, "obs_leave_graphics");
        private readonly delegate* unmanaged[Cdecl]<IntPtr> _deviceObject = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(module, "gs_get_device_obj");
        private readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _createPrivateScene = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)NativeLibrary.GetExport(module, "obs_scene_create_private");
        private readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _sceneSource = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)NativeLibrary.GetExport(module, "obs_scene_get_source");
        private readonly delegate* unmanaged[Cdecl]<IntPtr, void> _releaseScene = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(module, "obs_scene_release");
        private readonly delegate* unmanaged[Cdecl]<uint, IntPtr, void> _setOutputSource = (delegate* unmanaged[Cdecl]<uint, IntPtr, void>)NativeLibrary.GetExport(module, "obs_set_output_source");
        private readonly delegate* unmanaged[Cdecl]<uint> _totalFrames = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(module, "obs_get_total_frames");

        public void EnterGraphics() => _enterGraphics();
        public void LeaveGraphics() => _leaveGraphics();
        public IntPtr GetDeviceObject() => _deviceObject();
        public IntPtr CreatePrivateScene(IntPtr name) => _createPrivateScene(name);
        public IntPtr SceneSource(IntPtr scene) => _sceneSource(scene);
        public void ReleaseScene(IntPtr scene) => _releaseScene(scene);
        public void SetOutputSource(uint channel, IntPtr source) => _setOutputSource(channel, source);
        public uint TotalFrames() => _totalFrames();
        public bool Startup(IntPtr locale, IntPtr moduleConfig, IntPtr store) => _startup(locale, moduleConfig, store) != 0;
        public void Shutdown() => _shutdown();
        public bool Initialized() => _initialized() != 0;
        public byte WaitForDestroyQueue() => _waitForDestroyQueue();
        public int ResetVideo(ObsVideoInfo* info) => _resetVideo(info);
        public byte ResetAudio(ObsAudioInfo* info) => _resetAudio(info);
        public void AddDataPath(IntPtr path) => _addDataPath(path);
        public byte* GetVersionString() => _versionString();
        public long Allocations() => _allocations();
        public void SetLogHandler(delegate* unmanaged[Cdecl]<int, IntPtr, IntPtr, IntPtr, void> handler, IntPtr param) => _setLogHandler(handler, param);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDefaultDllDirectories(uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr AddDllDirectory(string directory);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetModuleFileNameW(IntPtr module, [Out] char[] path, uint size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern uint GetPriorityClass(IntPtr process);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTGetProcessSchedulingPriorityClass(IntPtr process, out int priority);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr process, int priority);

    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int __stdio_common_vsprintf(ulong options, byte* buffer, nuint count, IntPtr format, IntPtr locale, IntPtr args);
}
