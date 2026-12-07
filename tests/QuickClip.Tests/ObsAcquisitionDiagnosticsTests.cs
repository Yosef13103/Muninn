using System.Reflection;

namespace QuickClip.Tests;

public sealed class ObsAcquisitionDiagnosticsTests
{
    private static readonly MethodInfo Classify=Assembly.Load("Muninn.ObsHost")
        .GetType("QuickClip.ObsHost.Program",true)!
        .GetMethod("GameHookStageFromFormat",BindingFlags.NonPublic|BindingFlags.Static)!;

    [Theory]
    [InlineData("[game-capture: '%s'] existing hook found, signaling process: %s","existing-hook")]
    [InlineData("[game-capture: '%s'] using direct hook","direct-hook")]
    [InlineData("[game-capture: '%s'] using helper (%s hook)","helper-hook")]
    [InlineData("[game-capture: '%s'] failed to open texture mutexes: %lu","texture-mutex-failed")]
    [InlineData("load_graphics_offsets: Failed to start '%s'","offset-helper-start-failed")]
    [InlineData("load_graphics_offsets: Failed to read from '%s'","offset-helper-read-failed")]
    [InlineData("load_graphics_offsets: Failed to load string","offset-parse-failed")]
    [InlineData("[game-capture: '%s'] %s",null)]
    [InlineData("[game-capture: 'fixture-private-title'] existing hook found, signaling process: fixture.exe",null)]
    [InlineData("load_graphics_offsets: Failed to start 'F:/private/fixture.exe'",null)]
    public void Pinned_acquisition_formats_emit_only_fixed_codes(string format,string? expected)
        => Assert.Equal(expected,(string?)Classify.Invoke(null,[format]));

    private static readonly Type Host=Assembly.Load("Muninn.ObsHost").GetType("QuickClip.ObsHost.Program",true)!;
    private static readonly MethodInfo PipeCode=Host.GetMethod("GameHookPipeCode",BindingFlags.NonPublic|BindingFlags.Static)!;

    // Pinned 33.0.3 graphics-hook hlog bodies (after "[game-capture: 'name'] ").
    [Theory]
    [InlineData("graphics-hook.dll loaded against process: fixture.exe","dll-loaded")]
    [InlineData("Hooked DXGI","hooked-dxgi")]
    [InlineData("Hooked GL","hooked-gl")]
    [InlineData("Hooked wglSwapBuffers","hooked-gl")]
    [InlineData("Hooked SwapBuffers","hooked-gl")]
    [InlineData("Found D3D11 11.0 device on swap chain","swap-d3d11")]
    [InlineData("d3d12 shared texture capture successful","shtex-ok")]
    [InlineData("gl memory capture successful","shmem-ok")]
    [InlineData("d3d11_init_format: swap->GetDesc failed (0x887A0005): device removed","hook-error")]
    [InlineData("init_shared_info: Failed to create shared memory: 5","hook-error")]
    [InlineData("(half life scientist) everything..  seems to be in order",null)]
    [InlineData("DXGI_SWAP_CHAIN_DESC:",null)]
    [InlineData("",null)]
    public void Hook_pipe_lines_map_to_fixed_codes_only(string body,string? expected)
    {
        var code=(string?)PipeCode.Invoke(null,[body]);
        Assert.Equal(expected,code);
        if(code!=null)Assert.Contains(code,(string[])Host.GetField("GameHookPipeCodes",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!);
    }

    [Fact]
    public void Host_and_parent_pipe_code_lists_are_identical()
    {
        var host=(string[])Host.GetField("GameHookPipeCodes",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        var parent=(string[])typeof(QuickClip.Recording.Obs.ObsTrialSession)
            .GetField("HookPipeCodes",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        Assert.Equal(host,parent);
        Assert.True(host.Length<=31);
    }

    [Fact]
    public void Hook_offset_readback_uses_pinned_layout_and_reports_only_presence()
    {
        // Anonymous disposable mapping, never a running game's hook IPC.
        using var mapping=System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(null,648);
        using var data=mapping.CreateViewAccessor(0,144);
        var type=Assembly.Load("Muninn.ObsHost").GetType("QuickClip.ObsHost.ObsHookTarget",true)!;
        var read=type.GetMethod("ReadOffsetPresence",BindingFlags.NonPublic|BindingFlags.Static)!;
        string Code(System.IO.UnmanagedMemoryAccessor view)
        {
            object presence=read.Invoke(null,[view])!;
            return (string)presence.GetType().GetProperty("Code",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(presence)!;
        }
        Assert.Equal("dxgi=zero d3d9=zero",Code(data));
        data.Write(56,8333333L); // frame interval is not an offset
        data.Write(68,0x1234u);  // d3d8 present alone enables neither API
        Assert.Equal("dxgi=zero d3d9=zero",Code(data));
        data.Write(92,0x5000u);  // dxgi.present without resize is not hookable
        Assert.Equal("dxgi=zero d3d9=zero",Code(data));
        data.Write(96,0x5100u);
        Assert.Equal("dxgi=set d3d9=zero",Code(data));
        data.Write(72,1u);data.Write(76,2u);
        Assert.Equal("dxgi=set d3d9=zero",Code(data)); // present_swap still zero
        data.Write(80,3u);
        Assert.Equal("dxgi=set d3d9=set",Code(data));
        using var truncated=mapping.CreateViewAccessor(0,64);
        Assert.Equal("unavailable",Code(truncated));
    }

    // Runs the pinned bundled 33.0.3 offsets helper the way libobs does (CREATE_NO_WINDOW,
    // job-bound, stdout pipe) in the current session. It only creates a hidden 2x2 window
    // and throwaway D3D9/D3D10 devices; no game, hook, file or setting is touched. Zero
    // DXGI offsets here mean D3D10/11/12 game capture cannot hook in this session at all
    // (graphics-hook latches "not hookable"), independent of Muninn or stock OBS.
    [OptInFact("MUNINN_TEST_OBS_OFFSETS_HELPER")]
    public async Task Bundled_offsets_helper_reports_dxgi_and_d3d9_offsets_in_this_session()
    {
        string helper=Path.Combine(QuickClip.Recording.Obs.ObsStockModuleGate.BundledRuntime(AppContext.BaseDirectory),
            "core","win-capture","data","get-graphics-offsets64.exe");
        using var pin=File.Open(helper,FileMode.Open,FileAccess.Read,FileShare.Read);
        Assert.Equal("46AA1BD9B246D5165A27B597B791B3B6D5E8BF6A1B4008F510BC9995CCCEBDAC",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pin)));
        var info=new System.Diagnostics.ProcessStartInfo(helper){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(helper)!};
        using var scope=new QuickClip.Media.ExportProcessScope();
        using var process=System.Diagnostics.Process.Start(info)!;
        scope.Attach(process);
        var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        Assert.True(await Task.Run(()=>process.WaitForExit(20000)),"offsets helper did not exit");
        Assert.Equal(0,process.ExitCode);
        var values=ParseOffsets(await stdout);
        bool Set(string key)=>values.TryGetValue(key,out ulong v)&&v!=0;
        string summary=$"dxgi={(Set("dxgi.present")&&Set("dxgi.resize")?"set":"zero")} d3d9={(Set("d3d9.present")&&Set("d3d9.present_ex")&&Set("d3d9.present_swap")?"set":"zero")} stderr={(await stderr).Length}";
        Assert.True(Set("dxgi.present")&&Set("dxgi.resize"),"DXGI offsets unavailable in this session: "+summary);
        Assert.True(Set("d3d9.present")&&Set("d3d9.present_ex")&&Set("d3d9.present_swap"),"D3D9 offsets unavailable in this session: "+summary);
    }

    internal static Dictionary<string,ulong> ParseOffsets(string text)
    {
        var values=new Dictionary<string,ulong>(StringComparer.Ordinal);string section="";
        foreach(string raw in text.Split('\n'))
        {
            string line=raw.Trim();
            if(line.StartsWith('[')&&line.EndsWith(']')){section=line[1..^1];continue;}
            int eq=line.IndexOf('=');
            if(eq<=0||!line[(eq+1)..].StartsWith("0x",StringComparison.Ordinal))continue;
            if(ulong.TryParse(line[(eq+3)..],System.Globalization.NumberStyles.HexNumber,System.Globalization.CultureInfo.InvariantCulture,out ulong v))
                values[section+"."+line[..eq]]=v;
        }
        return values;
    }

    [Fact]
    public void Offsets_helper_output_parses_by_section()
    {
        var v=ParseOffsets("[d3d8]\r\npresent=0x0\r\n[d3d9]\r\npresent=0x1a2b\r\npresent_ex=0x0\r\n[dxgi]\r\npresent=0x5070\r\nresize=0x2a0\r\nbogus=12\r\n");
        Assert.Equal(0x1a2bUL,v["d3d9.present"]);Assert.Equal(0UL,v["d3d9.present_ex"]);Assert.Equal(0UL,v["d3d8.present"]);
        Assert.Equal(0x5070UL,v["dxgi.present"]);Assert.Equal(0x2a0UL,v["dxgi.resize"]);Assert.False(v.ContainsKey("dxgi.bogus"));
    }

    [Theory]
    [InlineData(new[]{"game-hook-offsets dxgi=zero d3d9=set","game-hook-pipe none"}," (Hook offsets: dxgi=zero d3d9=set.) (Hook pipe: none.)")]
    [InlineData(new[]{"game-hook-offsets unavailable","game-hook-pipe dll-loaded,hooked-dxgi,hook-error"}," (Hook offsets: unavailable.) (Hook pipe: dll-loaded,hooked-dxgi,hook-error.)")]
    [InlineData(new[]{"game-hook-offsets dxgi=0x5000","game-hook-pipe Hooked DXGI"},"")]
    [InlineData(new[]{"game-hook-pipe dll-loaded,dll-loaded","game-hook-pipe fixture.exe"},"")]
    [InlineData(new[]{"game-hook-pipe "},"")]
    [InlineData(new string[0],"")]
    public void Parent_echoes_only_exact_hook_acquisition_codes(string[] payloads,string expected)
    {
        var lines=payloads.Select(p=>QuickClip.Recording.Obs.ObsHostProcess.Prefix+p).ToArray();
        Assert.Equal(expected,QuickClip.Recording.Obs.ObsTrialSession.HookAcquisitionSuffix(lines));
    }
}
