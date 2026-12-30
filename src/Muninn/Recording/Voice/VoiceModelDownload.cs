using System.Net.Http;

namespace Muninn.Recording.Voice;

internal static class VoiceModelDownload
{
    internal const string Source = "https://github.com/dscripka/openWakeWord/releases/download/v0.5.1/";

    internal static string DirectoryFor(string dataDir) => Path.Combine(dataDir, "models", "openWakeWord-0.5.1");

    internal static async Task<string> FetchAsync(string dataDir, HttpClient client, CancellationToken ct)
    {
        var target = DirectoryFor(dataDir);
        if (SpeechModels.Available(target)) return target;
        var staging = target + "." + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var pin in SpeechModels.Pins)
            {
                using var response = await client.GetAsync(Source + pin.File, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is long size && size != pin.Bytes)
                    throw new InvalidDataException(pin.File);
                using var input = await response.Content.ReadAsStreamAsync(ct);
                var bytes = new byte[checked((int)pin.Bytes)];
                await input.ReadExactlyAsync(bytes, ct);
                if (await input.ReadAsync(new byte[1], ct) != 0) throw new InvalidDataException(pin.File);
                await File.WriteAllBytesAsync(Path.Combine(staging, pin.File), bytes, ct);
            }
            if (SpeechModels.Verify(staging) is { } problem) throw new InvalidDataException(problem);
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(target)) Directory.Move(staging, target);
            else
            {
                // Repair only known files in this version's cache. A partial repair can
                // never activate a model set because the reader verifies every file.
                if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Invalid model directory.");
                foreach (var pin in SpeechModels.Pins)
                    File.Move(Path.Combine(staging, pin.File), Path.Combine(target, pin.File), overwrite: true);
            }
            return target;
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                foreach (var pin in SpeechModels.Pins) File.Delete(Path.Combine(staging, pin.File));
                Directory.Delete(staging);
            }
        }
    }
}
