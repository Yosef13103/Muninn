using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Muninn.Recording;

internal static class CaptureNativeLoader
{
    private const string Engine = "MuninnCapture.dll";
    private const uint SearchDllDirectoryAndSystem32 = 0x100 | 0x800;
    private static readonly Lazy<nint> Module = new(() => Load(AppContext.BaseDirectory));

    // Settings, replay union and Labs can all be the first native call. Do not change
    // the process search path or load the engine until an import actually needs it.
    [ModuleInitializer]
    internal static void Register() =>
        NativeLibrary.SetDllImportResolver(typeof(CaptureNativeLoader).Assembly, (name, _, _) =>
            name.Equals(Engine, StringComparison.OrdinalIgnoreCase) ? Module.Value : 0);

    internal static nint Load(string root)
    {
        // The pinned FFmpeg build's filter library imports every codec, format,
        // resampler and scaler used by the engine. Keep it loaded across engine load.
        nint filters = Open(Path.Combine(root, "ffmpeg", "avfilter-12.dll"));
        try { return Open(Path.Combine(root, Engine)); }
        finally { NativeLibrary.Free(filters); }
    }

    private static nint Open(string path)
    {
        nint module = LoadLibraryExW(path, 0, SearchDllDirectoryAndSystem32);
        if (module == 0)
            throw new DllNotFoundException(Path.GetFileName(path), new Win32Exception(Marshal.GetLastWin32Error()));
        return module;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);
}
