using System.Net.Http;
using System.Security.Cryptography;

namespace Muninn.Updates;

internal static class PackageCache
{
    internal static bool Recoverable(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException;

    internal static async Task VerifyAsync(FileStream stream, ReleaseAsset asset, CancellationToken ct)
    {
        stream.Position = 0;
        if (stream.Length != asset.Size ||
            !Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Muninn package failed length or SHA-256 verification.");
        stream.Position = 0;
    }

    internal static FileStream Temporary(string target, bool deleteOnClose) =>
        new($"{target}.{Guid.NewGuid():N}.part", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
            FileOptions.Asynchronous | (deleteOnClose ? FileOptions.DeleteOnClose : FileOptions.None));

    // Only verified bytes are promoted. Cancellation and failed downloads leave the prior file intact.
    internal static async Task WriteAsync(string target, bool replace, Func<FileStream, Task> write, CancellationToken ct)
    {
        PersonalInstaller.RequireOrdinaryPath(target);
        var output = Temporary(target, deleteOnClose: false);
        string partial = output.Name;
        try
        {
            await using (output)
            {
                await write(output);
                output.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            PersonalInstaller.RequireOrdinaryPath(target);
            File.Move(partial, target, overwrite: replace);
        }
        catch
        {
            try { File.Delete(partial); }
            catch (Exception ex) when (Recoverable(ex)) { }
            throw;
        }
    }

    // A cached package is never trusted by name, including when it is reused for installation.
    internal static async Task<bool> TryReuseAsync(string source, string? destination, ReleaseAsset asset,
        CancellationToken ct)
    {
        try
        {
            PersonalInstaller.RequireOrdinaryPath(source);
            if (!File.Exists(source)) return false;
            await using var input = File.OpenRead(source);
            if (input.Length != asset.Size) return false;
            if (destination == null) await VerifyAsync(input, asset, ct);
            else
                await WriteAsync(destination, false, async output =>
                {
                    await input.CopyToAsync(output, ct);
                    await VerifyAsync(output, asset, ct);
                }, ct);
            return true;
        }
        catch (Exception ex) when (Recoverable(ex)) { return false; }
    }

    // Copy from the still-exclusive, verified staging handle. A cache write failure
    // should not block an otherwise valid manual update.
    internal static async Task<bool> TryRememberAsync(FileStream verified, string destination, CancellationToken ct)
    {
        try
        {
            PersonalInstaller.RequireOrdinaryPath(destination);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            verified.Position = 0;
            await WriteAsync(destination, true, output => verified.CopyToAsync(output, ct), ct);
            return true;
        }
        catch (Exception ex) when (Recoverable(ex)) { return false; }
    }

    internal static void Trim(string directory, AppVersion current, AppVersion latest, bool setup)
    {
        try
        {
            PersonalInstaller.RequireOrdinaryPath(directory);
            foreach (string path in Directory.EnumerateFiles(directory, "Muninn-*"))
            {
                string name = Path.GetFileName(path);
                int end = name.IndexOf('-', "Muninn-".Length);
                if (end <= "Muninn-".Length ||
                    !MuninnReleaseFeed.TryVersion("v" + name["Muninn-".Length..end], out var version) ||
                    name != MuninnReleaseFeed.Name(version, setup) || version == current || !(version < latest))
                    continue;
                PersonalInstaller.RequireOrdinaryPath(path);
                File.Delete(path);
            }
        }
        catch (Exception ex) when (Recoverable(ex)) { }
    }
}
