using System.Net.Http;
using Muninn.Recording.Voice;

namespace Muninn.Tests;

public sealed class VoiceModelDownloadTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "voice-download-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private sealed class FakeModels(int delta) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var pin = SpeechModels.Pins.Single(p => VoiceModelDownload.Source + p.File == request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(new byte[pin.Bytes + delta]) });
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(0)]
    public async Task Invalid_length_or_hash_leaves_no_partial_install(int delta)
    {
        using var client = new HttpClient(new FakeModels(delta));
        await Assert.ThrowsAsync<InvalidDataException>(() => VoiceModelDownload.FetchAsync(root,client,default));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root,"models")));
    }

    [Fact]
    public async Task Cancellation_keeps_preexisting_files()
    {
        var target = Directory.CreateDirectory(VoiceModelDownload.DirectoryFor(root));
        string marker = Path.Combine(target.FullName, "unrelated");
        File.WriteAllText(marker,"keep");
        using var client = new HttpClient(new FakeModels(0));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            VoiceModelDownload.FetchAsync(root,client,new CancellationToken(true)));
        Assert.Equal("keep",File.ReadAllText(marker));
        Assert.Single(Directory.EnumerateFileSystemEntries(Path.Combine(root,"models")));
    }

    private sealed class UpstreamFactAttribute : FactAttribute
    {
        public UpstreamFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("MUNINN_TEST_VOICE_DOWNLOAD")!="1") Skip="Opt-in public model download";
        }
    }

    [UpstreamFact]
    public async Task Public_models_verified_and_reused_offline_without_microphone()
    {
        VoiceLab Lab() => new(root,()=>true,_=>throw new InvalidOperationException(),_=>throw new InvalidOperationException());
        using (var lab=Lab()) Assert.True(await lab.DownloadAsync());
        using var restarted=Lab();
        await restarted.CheckDefaultAsync();
        Assert.Equal(VoiceModelState.Ready,restarted.Models?.State);
        Assert.Null(restarted.Activity);
        using var offline=new HttpClient(new FakeModels(-1));
        string path=await VoiceModelDownload.FetchAsync(root,offline,default);
        using var models=new SpeechModels(path);
        var marker = Path.Combine(path,"unrelated");
        File.WriteAllText(marker,"keep");
        File.WriteAllText(Path.Combine(path,SpeechModels.Pins[0].File),"corrupt");
        using var repair=Lab();
        await repair.CheckDefaultAsync();
        Assert.Equal(VoiceModelState.Tampered,repair.Models?.State);
        Assert.True(await repair.DownloadAsync());
        Assert.True(SpeechModels.Available(path));
        Assert.Equal("keep",File.ReadAllText(marker));
    }
}
