using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace QuickClip.Media;

// No path supplied by a remote client is ever resolved on disk. Session admission
// pins the exact selected/prepared media identities for its entire lifetime.
internal sealed class LanShareSession : IAsyncDisposable
{
    internal sealed record Adapter(string Name, IPAddress Address, IPAddress Mask);
    internal sealed record Selection(MediaSource Source, string Name);
    private sealed record Entry(SafeFileHandle Handle, string Name, string Type, long Length);
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly List<Entry> entries = [];
    private readonly IDisposable reservation;
    private readonly Adapter adapter;
    private readonly bool loopbackFixture;
    private readonly string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly HashSet<TcpClient> clients = [];
    private readonly object gate = new();
    private readonly Task lifetime;
    private int revoked;
    internal DateTimeOffset ExpiresAt { get; }
    internal Uri Address { get; }
    internal bool Active => Volatile.Read(ref revoked) == 0 && !stop.IsCancellationRequested;

    internal static bool IsPrivate(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) ||
            (b[0] == 192 && b[1] == 168);
    }
    internal static IReadOnlyList<Adapter> Adapters() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses
                .Where(a => IsPrivate(a.Address) && a.IPv4Mask != null)
                .Select(a => new Adapter(n.Name, a.Address, a.IPv4Mask)))
            .ToArray();
    internal static bool SameSubnet(IPAddress address, Adapter adapter)
    {
        if (!IsPrivate(address) || !IsPrivate(adapter.Address) ||
            adapter.Mask.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] a = address.GetAddressBytes(), b = adapter.Address.GetAddressBytes(), m = adapter.Mask.GetAddressBytes();
        uint mask = ((uint)m[0] << 24) | ((uint)m[1] << 16) | ((uint)m[2] << 8) | m[3];
        if (mask == 0 || ((~mask & (~mask + 1)) != 0)) return false;
        return Enumerable.Range(0, 4).All(i => (a[i] & m[i]) == (b[i] & m[i]));
    }
    internal static LanShareSession Start(Adapter chosen, IReadOnlyList<Selection> selected,
        bool consent, TimeSpan? duration = null)
    {
        if (!consent || !Adapters().Contains(chosen))
            throw new ExportException("Choose an available private network adapter and confirm LAN sharing.");
        return new(chosen, selected, duration ?? TimeSpan.FromMinutes(10));
    }

    internal static async Task PrepareAndAdmitAsync(int clipCount, IReadOnlyList<Selection> images,
        Func<int, Task<MediaJobView>> prepare, Action<IReadOnlyList<Selection>> admit, CancellationToken ct)
    {
        var selected = new List<Selection>(clipCount + images.Count);
        var holds = new List<IDisposable>(2 * clipCount);
        try
        {
            for (int i = 0; i < clipCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                var result = await prepare(i);
                if (result.State != MediaJobState.Completed || result.VerifiedOutput is not { } source)
                    throw new ExportException("A clip could not be prepared.");
                holds.Add(MediaOwnership.Current.TryAcquire([source], []) ??
                    throw new ExportException("A prepared clip is busy."));
                holds.Add(source.OpenVerified());
                selected.Add(new(source, Path.GetFileName(source.Path)));
            }
            ct.ThrowIfCancellationRequested();
            selected.AddRange(images);
            admit(selected);
        }
        finally
        {
            for (int i = holds.Count - 1; i >= 0; i--) holds[i].Dispose();
        }
    }

    // CI must not open an inbound LAN listener or require a firewall exception.
    // This entry point is used only by generated-media tests; normal Start never permits loopback.
    internal static LanShareSession StartLoopbackFixture(IReadOnlyList<Selection> selected,
        bool consent, TimeSpan duration)
    {
        if (Environment.GetEnvironmentVariable("QUICKCLIP_CI") != "1" || !consent)
            throw new ExportException("Loopback fixture requires explicit CI consent.");
        return new(new Adapter("Loopback fixture", IPAddress.Loopback, IPAddress.Parse("255.0.0.0")),
            selected, duration, loopbackFixture: true);
    }

    private LanShareSession(Adapter adapter, IReadOnlyList<Selection> selected, TimeSpan duration, bool loopbackFixture = false)
    {
        if (selected.Count is < 1 or > 32 || duration <= TimeSpan.Zero || duration > TimeSpan.FromMinutes(10) ||
            selected.Select(s => s.Source).Distinct().Count() != selected.Count)
            throw new ExportException("Select 1 to 32 distinct files for a short LAN session.");
        this.adapter = adapter;
        this.loopbackFixture = loopbackFixture;
        reservation = MediaOwnership.Current.TryAcquire(selected.Select(x => x.Source), []) ??
            throw new ExportException("One of the selected files is busy.");
        listener = new TcpListener(adapter.Address, 0);
        try
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in selected)
            {
                string extension = Path.GetExtension(item.Source.Path).ToLowerInvariant();
                string type = extension switch { ".mp4" => "video/mp4", ".png" => "image/png", _ => throw new ExportException("Prepare an MP4 or PNG first.") };
                string stem = Path.GetFileNameWithoutExtension(item.Name);
                stem = string.Concat(stem.Where(c => !char.IsControl(c) && !Path.GetInvalidFileNameChars().Contains(c))).Trim().Trim('.');
                if (stem.Length > 100) stem = stem[..100];
                if (stem.Length == 0) stem = "Media";
                string name = stem + extension;
                for (int i = 2; !names.Add(name); i++) name = $"{stem} ({i}){extension}";
                var handle = item.Source.OpenVerified();
                try
                {
                    long length = RandomAccess.GetLength(handle);
                    if (length <= 0 || length != item.Source.Stamp.Bytes) throw new ExportException("Selected media changed.");
                    entries.Add(new(handle, name, type, length));
                }
                catch { handle.Dispose(); throw; }
            }
            listener.Start(8);
            Address = new Uri($"http://{adapter.Address}:{((IPEndPoint)listener.LocalEndpoint).Port}/{token}/");
            ExpiresAt = DateTimeOffset.UtcNow + duration;
            stop.CancelAfter(duration);
            lifetime = RunAsync();
        }
        catch
        {
            listener.Stop();
            foreach (var entry in entries) entry.Handle.Dispose();
            reservation.Dispose(); stop.Dispose();
            throw;
        }
    }

    private async Task RunAsync()
    {
        var running = new List<Task>();
        using var cancel = stop.Token.Register(Revoke);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                lock (gate)
                {
                    if (!Active || clients.Count >= 4 ||
                        client.Client.RemoteEndPoint is not IPEndPoint remote || !(loopbackFixture ? remote.Address.Equals(IPAddress.Loopback) : SameSubnet(remote.Address, adapter)))
                    { client.Dispose(); continue; }
                    clients.Add(client);
                }
                running.RemoveAll(t => t.IsCompleted);
                running.Add(ServeSafelyAsync(client));
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            Revoke();
            try { await Task.WhenAll(running).ConfigureAwait(false); } finally { foreach (var entry in entries) entry.Handle.Dispose(); reservation.Dispose(); }
        }
    }
    private void Revoke()
    {
        if (Interlocked.Exchange(ref revoked, 1) != 0) return;
        listener.Stop();
        lock (gate) foreach (var client in clients) client.Dispose();
    }
    public async ValueTask DisposeAsync()
    {
        Revoke();
        // Revoke also closes active sockets, so a blocked download cannot keep
        // the media handles or listener alive indefinitely.
        await lifetime.ConfigureAwait(false);
    }

    private async Task ServeSafelyAsync(TcpClient client)
    {
        try
        {
            client.SendTimeout = 5000;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            request.CancelAfter(TimeSpan.FromSeconds(5));
            using var stream = client.GetStream();
            var header = await ReadHeaderAsync(stream, request.Token).ConfigureAwait(false);
            if (header == null) return;
            // Transfer time is bounded by the session, not the header timeout.
            await ServeAsync(stream, header, stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
        finally
        {
            lock (gate) clients.Remove(client);
            client.Dispose();
        }
    }
    private static async Task<string?> ReadHeaderAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] buffer = new byte[8192];
        int count = 0;
        while (count < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(count), ct).ConfigureAwait(false);
            if (read == 0) return null;
            count += read;
            for (int i = Math.Max(0, count - read - 3); i <= count - 4; i++)
                if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                    return Encoding.ASCII.GetString(buffer, 0, i);
        }
        return null;
    }
    private const string Privacy = "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nContent-Security-Policy: default-src 'none'; media-src 'self'; img-src 'self'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'\r\n";
    private static Task Header(NetworkStream stream, string status, string headers, CancellationToken ct) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{Privacy}{headers}Connection: close\r\n\r\n"), ct).AsTask();
    private static Task Empty(NetworkStream stream, string status, CancellationToken ct) => Header(stream, status, "Content-Length: 0\r\n", ct);
    private async Task ServeAsync(NetworkStream stream, string header, CancellationToken ct)
    {
        string[] lines = header.Split("\r\n");
        string[] first = lines[0].Split(' ');
        if (first.Length != 3 || first[0] is not ("GET" or "HEAD") || first[2] != "HTTP/1.1")
        { await Empty(stream, "400 Bad Request", ct); return; }
        var hosts = lines.Skip(1).Where(l => l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (hosts.Length != 1 || !string.Equals(hosts[0][5..].Trim(), Address.Authority, StringComparison.OrdinalIgnoreCase))
        { await Empty(stream, "400 Bad Request", ct); return; }
        string prefix = "/" + token + "/";
        if (!first[1].StartsWith(prefix, StringComparison.Ordinal))
        { await Empty(stream, "404 Not Found", ct); return; }
        string route = first[1][prefix.Length..];
        bool head = first[0] == "HEAD";
        if (route == "")
        {
            byte[] page = Encoding.UTF8.GetBytes(Page());
            await Header(stream, "200 OK", $"Content-Type: text/html; charset=utf-8\r\nContent-Length: {page.Length}\r\n", ct);
            if (!head) await stream.WriteAsync(page, ct);
            return;
        }
        if (route == "all")
        {
            await Header(stream, "200 OK", "Content-Type: application/zip\r\nContent-Disposition: attachment; filename=\"Muninn-media.zip\"\r\n", ct);
            if (head) return;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                using var output = zip.CreateEntry(entry.Name, CompressionLevel.NoCompression).Open();
                await TransferAsync(entry, output, 0, entry.Length, ct);
            }
            return;
        }
        string[] parts = route.Split('/');
        if (parts.Length != 2 || parts[0] is not ("preview" or "download") ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
            index < 0 || index >= entries.Count || parts[1] != index.ToString(CultureInfo.InvariantCulture))
        { await Empty(stream, "404 Not Found", ct); return; }
        var file = entries[index];
        var ranges = lines.Skip(1).Where(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)).ToArray();
        var range = ranges.Length == 0 ? (0L, file.Length - 1) :
            ranges.Length == 1 ? ParseRange(ranges[0][6..].Trim(), file.Length) : null;
        if (range is not { } span)
        { await Header(stream, "416 Range Not Satisfiable", $"Content-Range: bytes */{file.Length}\r\nContent-Length: 0\r\n", ct); return; }
        long length = span.Item2 - span.Item1 + 1;
        string disposition = parts[0] == "download" ? $"Content-Disposition: attachment; filename*=UTF-8''{Uri.EscapeDataString(file.Name)}\r\n" : "";
        string rangeHeader = ranges.Length == 0 ? "" : $"Content-Range: bytes {span.Item1}-{span.Item2}/{file.Length}\r\n";
        await Header(stream, ranges.Length == 0 ? "200 OK" : "206 Partial Content",
            $"Content-Type: {file.Type}\r\nContent-Length: {length}\r\nAccept-Ranges: bytes\r\n{disposition}{rangeHeader}", ct);
        if (!head) await TransferAsync(file, stream, span.Item1, length, ct);
    }

    internal static (long, long)? ParseRange(string value, long size)
    {
        if (size <= 0 || !value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return null;
        var p = value[6..].Split('-');
        if (p.Length != 2) return null;
        bool Number(string s, out long n) => long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out n);
        if (p[0] == "") return Number(p[1], out long suffix) && suffix > 0 ? (Math.Max(0, size - suffix), size - 1) : null;
        if (!Number(p[0], out long from) || from >= size) return null;
        if (p[1] == "") return (from, size - 1);
        return Number(p[1], out long to) && to >= from ? (from, Math.Min(to, size - 1)) : null;
    }

    private static async Task TransferAsync(Entry entry, Stream output, long offset, long remaining, CancellationToken ct)
    {
        byte[] buffer = new byte[64 * 1024];
        while (remaining > 0)
        {
            ct.ThrowIfCancellationRequested();
            int read = RandomAccess.Read(entry.Handle, buffer.AsSpan(0, (int)Math.Min(buffer.Length, remaining)), offset);
            if (read == 0) throw new IOException("Media read ended unexpectedly.");
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            offset += read;
            remaining -= read;
        }
    }
    private string Page()
    {
        var page = new StringBuilder("<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Muninn</title><style>body{font:16px system-ui;background:#15151b;color:#eee;max-width:900px;margin:auto;padding:20px}article{margin:24px 0}video,img{max-width:100%;max-height:55vh;display:block}a{color:#bdabff;display:inline-block;padding:12px 0}</style></head><body><h1>Muninn · Send to phone</h1><p>Local trusted network only. HTTP is not encrypted. This session expires shortly.</p><a href=\"all\">Download all as ZIP</a>");
        for (int i = 0; i < entries.Count; i++)
        {
            var item = entries[i];
            page.Append("<article><h2>").Append(WebUtility.HtmlEncode(item.Name)).Append("</h2>");
            page.Append(item.Type == "image/png" ? $"<img src=\"preview/{i}\" alt=\"Selected screenshot\">" : $"<video src=\"preview/{i}\" controls playsinline preload=\"metadata\"></video>");
            page.Append($"<a href=\"download/{i}\" download>Download</a></article>");
        }
        return page.Append("</body></html>").ToString();
    }
}
