using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using QuickClip.Updates;

namespace QuickClip.Tests;

public sealed class MuninnReleaseFeedTests : IDisposable
{
    private readonly string dir=Directory.CreateTempSubdirectory("muninn-feed-").FullName;
    private static readonly AppVersion Current=new(0,0,1,null), Next=new(0,0,2,null);
    private static readonly byte[] Bytes=[1,2,3,4];
    private const string Token="fixture-only-token";
    private static string Digest=>Convert.ToHexString(SHA256.HashData(Bytes));
    private static string Metadata(string repo="Yosef13103/Muninn",string tag="v0.0.2",string name="Muninn-0.0.2-setup.exe",
        string? hash=null,bool draft=false,bool pre=false,bool duplicate=false)
    {
        var asset=new {id=123L,name,state="uploaded",size=Bytes.LongLength,digest=hash??"sha256:"+Digest,
            url=$"https://api.github.com/repos/{repo}/releases/assets/123",
            browser_download_url=$"https://github.com/{repo}/releases/download/{tag}/{name}"};
        return JsonSerializer.Serialize(new[]{new {tag_name=tag,html_url=$"https://github.com/{repo}/releases/tag/{tag}",
            draft,prerelease=pre,assets=duplicate?new[]{asset,asset}:new[]{asset}}});
    }

    [Fact]
    public void Exact_muninn_release_contract_is_separate_from_legacy()
    {
        var found=Assert.IsType<ReleaseInfo>(MuninnReleaseFeed.Pick(Metadata(),Current));
        Assert.Equal(Next,found.Version);
        Assert.True(MuninnReleaseFeed.Pinned(found,true));
        Assert.Null(found.Portable);
        Assert.Null(MuninnReleaseFeed.Pick(Metadata(),Next));
        Assert.Null(Updater.PickPersonalUpdate(Metadata(),Current));
        Assert.Throws<InvalidDataException>(()=>MuninnReleaseFeed.Pick(Metadata(duplicate:true),Current));
        Assert.False(Updater.IsEnabled&&AppProfile.IsPersonal);
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("bad tag")]
    [InlineData("bad name")]
    [InlineData("no digest")]
    [InlineData("draft")]
    [InlineData("prerelease")]
    public void Rejects_other_products_and_unqualified_releases(string fault)
    {
        string json=fault switch
        {
            "legacy"=>Metadata(repo:"Yosef13103/QuickClip"),
            "bad tag"=>Metadata(tag:"personal-v0.0.2"),
            "bad name"=>Metadata(name:"QuickClip-Personal-0.0.2-setup.exe"),
            "no digest"=>Metadata(hash:""),
            "draft"=>Metadata(draft:true),
            _=>Metadata(pre:true)
        };
        Assert.Null(MuninnReleaseFeed.Pick(json,Current));
    }

    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> send):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            =>Task.FromResult(send(request));
    }
    private sealed class Sink:IProgress<double>{public void Report(double value){}}

    [Theory]
    [InlineData("direct")]
    [InlineData("redirect")]
    [InlineData("foreign host")]
    [InlineData("second redirect")]
    [InlineData("bad hash")]
    [InlineData("unauthorized")]
    public async Task Authenticated_metadata_and_download_are_origin_bound_and_pinned(string scenario)
    {
        int calls=0;
        using var feed=new MuninnReleaseFeed(new Handler(request=>
        {
            calls++;
            if(calls==1)
            {
                Assert.Equal(MuninnReleaseFeed.Api+"/releases?per_page=30",request.RequestUri!.AbsoluteUri);
                Assert.Equal(Token,request.Headers.Authorization?.Parameter);
                return new(HttpStatusCode.OK){Content=new StringContent(Metadata())};
            }
            if(calls==2)
            {
                Assert.Equal(MuninnReleaseFeed.Api+"/releases/assets/123",request.RequestUri!.AbsoluteUri);
                Assert.Equal(Token,request.Headers.Authorization?.Parameter);
                Assert.Contains(request.Headers.Accept,a=>a.MediaType=="application/octet-stream");
                if(scenario=="unauthorized")return new(HttpStatusCode.Unauthorized);
                if(scenario is "redirect" or "foreign host" or "second redirect")
                {
                    var response=new HttpResponseMessage(HttpStatusCode.Found);
                    response.Headers.Location=new Uri(scenario=="foreign host"?"https://example.test/asset":"https://release-assets.githubusercontent.com/asset?signature=fixture");
                    return response;
                }
                return new(HttpStatusCode.OK){Content=new ByteArrayContent(scenario=="bad hash"?[4,3,2,1]:Bytes)};
            }
            Assert.Equal(3,calls);
            Assert.Equal("release-assets.githubusercontent.com",request.RequestUri!.Host);
            Assert.Null(request.Headers.Authorization);
            if(scenario=="second redirect")
            {
                var response=new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location=new Uri("https://example.test/next");
                return response;
            }
            return new(HttpStatusCode.OK){Content=new ByteArrayContent(Bytes)};
        }));
        var release=Assert.IsType<ReleaseInfo>(await feed.CheckAsync(Current,Token,default));
        string path=Path.Combine(dir,MuninnReleaseFeed.Name(Next,true));
        if(scenario is "direct" or "redirect")
        {
            Assert.Equal(path,await feed.StageAsync(release,Current,true,Token,path,new Sink(),default));
            Assert.Equal(Bytes,File.ReadAllBytes(path));
            Assert.False(File.Exists(path+".part"));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(()=>feed.StageAsync(release,Current,true,Token,path,new Sink(),default));
            Assert.Empty(Directory.EnumerateFileSystemEntries(dir));
        }
        Assert.Equal(scenario is "redirect" or "second redirect"?3:2,calls);
    }

    [Fact]
    public async Task Does_not_follow_metadata_redirect_or_send_missing_authorization()
    {
        int calls=0;
        using var feed=new MuninnReleaseFeed(new Handler(_=>
        {
            calls++;var response=new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location=new Uri("https://example.test/releases");
            return response;
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>feed.CheckAsync(Current,"",default));
        Assert.Equal(0,calls);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>feed.CheckAsync(Current,Token,default));
        Assert.Equal(1,calls);
    }

    public void Dispose()=>Directory.Delete(dir,true);
}
