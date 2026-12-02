using System.Runtime.InteropServices;

namespace QuickClip.Media;

/// <summary>Resolve a shell item identity instead of Explorer command-line syntax.</summary>
internal static class MediaJobReveal
{
    internal static void Open(string path) =>
        WithItem(path, item => Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0)));

    internal static void WithItem(string path, Action<IntPtr> use)
    {
        Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero,
            Thread.CurrentThread.GetApartmentState() == ApartmentState.STA ? 2u : 0u));
        IntPtr item = IntPtr.Zero, name = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out item, 0, out _));
            if (item == IntPtr.Zero) throw new IOException("The shell could not resolve the job output.");
            const uint FileSystemPath = 0x80058000;
            Marshal.ThrowExceptionForHR(SHGetNameFromIDList(item, FileSystemPath, out name));
            if (!string.Equals(Marshal.PtrToStringUni(name), path, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The shell resolved a different job output.");
            use(item);
        }
        finally
        {
            if (name != IntPtr.Zero) Marshal.FreeCoTaskMem(name);
            if (item != IntPtr.Zero) Marshal.FreeCoTaskMem(item);
            CoUninitialize();
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(IntPtr reserved, uint model);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr item,
        uint requestedAttributes, out uint attributes);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetNameFromIDList(IntPtr item, uint displayName, out IntPtr name);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(IntPtr item, uint childCount, IntPtr children, uint flags);
}
