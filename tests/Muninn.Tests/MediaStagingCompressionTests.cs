using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Muninn.Gallery;

namespace Muninn.Tests;

public sealed class MediaStagingCompressionTests
{
    [Fact]
    public void New_video_reservations_opt_out_of_inherited_compression_without_changing_the_folder()
    {
        using var fixture = new CompressedFixture();
        if (!fixture.TryEnableCompression()) return;

        string directory = fixture.Directory;
        foreach (string extension in new[] { ".mkv", ".MP4" })
        {
            string path = ClipNaming.ReserveStagingPath(directory, extension);
            Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.Compressed));
            Assert.Equal(0, new FileInfo(path).Length);
        }

        string manifest = ClipNaming.ReserveStagingPath(directory, ".qclip");
        Assert.True(File.GetAttributes(manifest).HasFlag(FileAttributes.Compressed));
        Assert.True(File.GetAttributes(directory).HasFlag(FileAttributes.Compressed));
    }

    [Fact]
    public void Only_new_empty_synchronous_handles_are_eligible()
    {
        using var fixture = new CompressedFixture();
        if (!fixture.TryEnableCompression()) return;

        var (_, asyncStream) = ClipNaming.OpenStagingFile(fixture.Directory, ".mp4");
        using (asyncStream)
        {
            Assert.True(asyncStream.IsAsync);
            MediaStagingCompression.PrepareNewFile(asyncStream);
            Assert.True(File.GetAttributes(asyncStream.SafeFileHandle).HasFlag(FileAttributes.Compressed));
        }

        foreach (bool empty in new[] { false, true })
        {
            string path = Path.Combine(fixture.Directory, empty ? "new.partial" : "existing.partial");
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            if (!empty) stream.WriteByte(42);
            Assert.True(File.GetAttributes(stream.SafeFileHandle).HasFlag(FileAttributes.Compressed));
            MediaStagingCompression.PrepareNewFile(stream);
            Assert.Equal(!empty, File.GetAttributes(stream.SafeFileHandle).HasFlag(FileAttributes.Compressed));
            if (empty) stream.WriteByte(42);
            stream.Flush(flushToDisk: true);
            stream.Position = 0;
            Assert.Equal(42, stream.ReadByte());
            Assert.Equal(-1, stream.ReadByte());
        }
    }

    private sealed class CompressedFixture : IDisposable
    {
        public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("muninn-compression-").FullName;
        public bool TryEnableCompression()
        {
            if (!OperatingSystem.IsWindows() || new DriveInfo(Directory).DriveFormat != "NTFS") return false;
            // Only this new disposable fixture directory gets compression enabled.
            using var handle = CreateFileW(Directory, 0xC0000000, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            ushort defaultCompression = 1;
            if (DeviceIoControl(handle, 0x0009C040, ref defaultCompression, sizeof(ushort),
                IntPtr.Zero, 0, out _, IntPtr.Zero)) return true;
            int error = Marshal.GetLastWin32Error();
            if (error is 1 or 50 or 769) return false; // Unsupported or disabled by policy.
            throw new Win32Exception(error);
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);

        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, ref ushort input, int inputSize,
            IntPtr output, int outputSize, out int returned, IntPtr overlapped);
    }
}
