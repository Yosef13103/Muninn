using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Muninn.Library;

namespace Muninn.Gallery;

internal static class MediaStagingCompression
{
    // Only for exclusive CreateNew handles. NTFS compression inherited from a parent
    // fragments writes of already-encoded video. Never change a directory or resumed file.
    internal static void PrepareNewFile(FileStream stream)
    {
        // A synchronous DeviceIoControl requires a non-overlapped handle.
        if (!OperatingSystem.IsWindows() || stream.IsAsync || !stream.CanRead || !stream.CanWrite) return;
        try
        {
            var handle = stream.SafeFileHandle;
            if (!File.GetAttributes(handle).HasFlag(FileAttributes.Compressed) ||
                stream.Length != 0 || !LibraryFiles.HasSingleLink(handle)) return;

            const uint FsctlSetCompression = 0x0009C040;
            ushort none = 0; // COMPRESSION_FORMAT_NONE
            _ = DeviceIoControl(handle, FsctlSetCompression, ref none, sizeof(ushort),
                IntPtr.Zero, 0, out _, IntPtr.Zero);
        }
        // Compression is an optimization. Use the inherited setting if unsupported or denied.
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, ref ushort input, int inputSize,
        IntPtr output, int outputSize, out int returned, IntPtr overlapped);
}
