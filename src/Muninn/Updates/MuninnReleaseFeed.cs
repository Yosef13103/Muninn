using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Muninn.Updates;

/// <summary>Origin-bound public Muninn releases and SHA-256-pinned assets.
/// Optional ephemeral authentication is supported without storing credentials.</summary>
internal sealed class MuninnReleaseFeed : IDisposable
{
    internal const string Repository = "Yosef13103/Muninn";
    internal const string Api = "https://api.github.com/repos/" + Repository;
    private const int MetadataLimit = 4 * 1024 * 1024;
    private readonly HttpClient http;

    internal MuninnReleaseFeed(HttpMessageHandler? fixture = null)
    {
        http = new HttpClient(fixture ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false
        }) { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Muninn/" + AppVersion.Current);
    }

    internal static bool TryVersion(string tag, out AppVersion version)
    {
        version = new(0,0,0,null);
        return tag.StartsWith("v",StringComparison.Ordinal) &&
            AppVersion.TryParse(tag[1..],out version) && !version.IsPrerelease && tag == $"v{version}";
    }

    internal static string Page(string tag) => $"https://github.com/{Repository}/releases/tag/{tag}";
    internal static string Name(AppVersion version,bool setup) =>
        $"Muninn-{version}" + (setup ? "-setup.exe" : "-win-x64.zip");

    private static string? String(JsonElement obj,string name) =>
        obj.TryGetProperty(name,out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static bool False(JsonElement obj,string name) =>
        obj.TryGetProperty(name,out var property) && property.ValueKind == JsonValueKind.False;

    internal static bool Pinned(ReleaseInfo release, bool setup)
    {
        var asset=setup?release.Setup:release.Portable;
        if (!TryVersion(release.Tag,out var v) || v!=release.Version || release.PageUrl!=Page(release.Tag) ||
            asset==null || !Updater.HasPersonalPackagePin(asset.Size,asset.Sha256) ||
            asset.Url!=$"https://github.com/{Repository}/releases/download/{release.Tag}/{Name(v,setup)}" ||
            asset.ApiUrl is not { } api || !api.StartsWith(Api+"/releases/assets/",StringComparison.Ordinal)) return false;
        string id=api[(Api.Length+"/releases/assets/".Length)..];
        return long.TryParse(id,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out long value)
            && value>0 && id==value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <param name="reject">Called once for each newer stable release that cannot be offered (no verifiable packages yet).</param>
    internal static ReleaseInfo? Pick(string json,AppVersion current,Action<string>? reject=null)
    {
        using var doc=JsonDocument.Parse(json);
        if(doc.RootElement.ValueKind!=JsonValueKind.Array) throw new InvalidDataException("Invalid Muninn release metadata.");
        ReleaseInfo? best=null;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var release in doc.RootElement.EnumerateArray())
        {
            if(release.ValueKind!=JsonValueKind.Object || !False(release,"draft") || !False(release,"prerelease") ||
                String(release,"tag_name") is not { } tag || !TryVersion(tag,out var version) || !(version>current)) continue;
            if(String(release,"html_url")!=Page(tag) || !release.TryGetProperty("assets",out var assets) ||
                assets.ValueKind!=JsonValueKind.Array) { reject?.Invoke(tag); continue; }
            if(!seen.Add(tag)) throw new InvalidDataException("Duplicate Muninn release tag.");
            ReleaseAsset? setup=null,portable=null;
            foreach(var asset in assets.EnumerateArray())
            {
                if(asset.ValueKind!=JsonValueKind.Object)continue;
                string? name=String(asset,"name");
                bool installer=name==Name(version,true);
                if(!installer && name!=Name(version,false))continue;
                if(String(asset,"state")!="uploaded" || !asset.TryGetProperty("id",out var idField) ||
                    idField.ValueKind!=JsonValueKind.Number || !idField.TryGetInt64(out long id) || id<=0 ||
                    !asset.TryGetProperty("size",out var sizeField) || sizeField.ValueKind!=JsonValueKind.Number ||
                    !sizeField.TryGetInt64(out long size) || String(asset,"digest") is not { } digest ||
                    !digest.StartsWith("sha256:",StringComparison.Ordinal) ||
                    !Updater.HasPersonalPackagePin(size,digest[7..]) ||
                    String(asset,"url")!=$"{Api}/releases/assets/{id}" ||
                    String(asset,"browser_download_url")!=$"https://github.com/{Repository}/releases/download/{tag}/{name}")
                    continue;
                var found=new ReleaseAsset(String(asset,"browser_download_url")!,size,digest[7..]) { ApiUrl=String(asset,"url") };
                if(installer)
                {
                    if(setup!=null)throw new InvalidDataException("Duplicate Muninn setup asset.");
                    setup=found;
                }
                else
                {
                    if(portable!=null)throw new InvalidDataException("Duplicate Muninn portable asset.");
                    portable=found;
                }
            }
            if(setup==null && portable==null){reject?.Invoke(tag);continue;}
            var candidate=new ReleaseInfo(version,tag,$"Muninn {version}",Page(tag),setup,portable);
            if(best==null || version>best.Version)best=candidate;
        }
        return best;
    }

    private static AuthenticationHeaderValue Authorization(string token)
    {
        if(string.IsNullOrWhiteSpace(token) || token.Length>4096 || token.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)))
            throw new InvalidOperationException("Muninn release authorization is unavailable.");
        return new("Bearer",token);
    }

    private async Task<HttpResponseMessage> SendApiAsync(string url,string accept,string? token,CancellationToken ct,string? etag=null)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        if(token != null)request.Headers.Authorization=Authorization(token);
        if(etag != null)request.Headers.TryAddWithoutValidation("If-None-Match",etag);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version","2022-11-28");
        return await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
    }

    internal async Task<string> FetchAsync(string? token,CancellationToken ct)
    {
        var response=await FetchConditionalAsync(null,token,ct);
        return response.Status==HttpStatusCode.OK && response.Json is { } json ? json
            : throw new InvalidOperationException("Muninn release metadata is unavailable.");
    }

    /// <summary>Non-success answers are returned (with any server retry hint), not thrown, so callers can back off correctly.</summary>
    internal async Task<FeedResponse> FetchConditionalAsync(string? etag,string? token,CancellationToken ct)
    {
        using var response=await SendApiAsync(Api+"/releases?per_page=30","application/vnd.github+json",token,ct,etag);
        if(response.StatusCode==HttpStatusCode.NotModified)return new(response.StatusCode,ETag:etag);
        if(response.StatusCode!=HttpStatusCode.OK)return new(response.StatusCode,RetryAtUtc:RetryAt(response));
        if(response.Content.Headers.ContentLength>MetadataLimit)throw new InvalidDataException("Muninn release metadata is too large.");
        await using var stream=await response.Content.ReadAsStreamAsync(ct);
        using var bytes=new MemoryStream();
        byte[] buffer=new byte[32768];int count;
        while((count=await stream.ReadAsync(buffer,ct))!=0)
        {
            if(bytes.Length+count>MetadataLimit)throw new InvalidDataException("Muninn release metadata is too large.");
            bytes.Write(buffer,0,count);
        }
        string json;
        try{json=new UTF8Encoding(false,true).GetString(bytes.ToArray());}
        catch(ArgumentException){throw new InvalidDataException("Invalid Muninn release metadata.");}
        return new(response.StatusCode,json,response.Headers.ETag?.ToString());
    }

    private static DateTime? RetryAt(HttpResponseMessage response)
    {
        if(response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))return null;
        var retry=response.Headers.RetryAfter;
        if(retry?.Delta is { } delta)return DateTime.UtcNow+delta;
        if(retry?.Date is { } date)return date.UtcDateTime;
        return response.Headers.TryGetValues("X-RateLimit-Remaining",out var left) && left.FirstOrDefault()=="0" &&
            response.Headers.TryGetValues("X-RateLimit-Reset",out var reset) &&
            long.TryParse(reset.FirstOrDefault(),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out long seconds) &&
            seconds is > 0 and < 253402300799L ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;
    }

    internal async Task<ReleaseInfo?> CheckAsync(AppVersion current,string? token,CancellationToken ct) =>
        Pick(await FetchAsync(token,ct),current);

    private static bool AssetRedirect(Uri? uri) => uri is { IsAbsoluteUri:true, IsDefaultPort:true, UserInfo:"", Fragment:"" } &&
        uri.Scheme==Uri.UriSchemeHttps &&
        uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com";

    internal async Task<string> StageAsync(ReleaseInfo release,AppVersion current,bool setup,string? token,string complete,
        IProgress<double> progress,CancellationToken ct)
    {
        if(!(release.Version>current) || !Pinned(release,setup) || Path.GetFileName(complete)!=Name(release.Version,setup))
            throw new InvalidOperationException("No verified Muninn package is available.");
        PersonalInstaller.RequireOrdinaryPath(complete);
        var asset=(setup?release.Setup:release.Portable)!;
        using var api=await SendApiAsync(token == null ? asset.Url : asset.ApiUrl!,"application/octet-stream",token,ct);
        HttpResponseMessage? redirected=null;
        string partial=complete+".part";
        bool created=false;
        try
        {
            var response=api;
            if(api.StatusCode is HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect)
            {
                if(!AssetRedirect(api.Headers.Location))throw new InvalidOperationException("Unexpected Muninn asset redirect.");
                // A signed asset URL grants access to its bytes. Never send the
                // GitHub token to the storage host or follow another redirect.
                using var request=new HttpRequestMessage(HttpMethod.Get,api.Headers.Location);
                request.Headers.Accept.ParseAdd("application/octet-stream");
                redirected=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
                response=redirected;
            }
            if(response.StatusCode!=HttpStatusCode.OK)throw new InvalidOperationException("Muninn asset download was refused.");
            if(response.Content.Headers.ContentLength is long length && length!=asset.Size)
                throw new InvalidOperationException("Unexpected Muninn package length.");
            await using(var input=await response.Content.ReadAsStreamAsync(ct))
            await using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer=new byte[65536];long done=0;int n;
                while((n=await input.ReadAsync(buffer,ct))!=0)
                {
                    if(done+n>asset.Size)throw new InvalidOperationException("Muninn package exceeds expected size.");
                    hash.AppendData(buffer,0,n);
                    await output.WriteAsync(buffer.AsMemory(0,n),ct);
                    done+=n;progress.Report(done/(double)asset.Size);
                }
                if(done!=asset.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(asset.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Muninn package failed length or SHA-256 verification.");
                await output.FlushAsync(ct);output.Flush(flushToDisk:true);
            }
            File.Move(partial,complete);created=false;
            return complete;
        }
        finally
        {
            redirected?.Dispose();
            if(created)try{File.Delete(partial);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    public void Dispose()=>http.Dispose();
}
