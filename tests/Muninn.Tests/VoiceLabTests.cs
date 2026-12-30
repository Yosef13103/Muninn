using Muninn.NativeUi;
using Muninn.Recording.Voice;

namespace Muninn.Tests;

public sealed class VoiceLabTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "muninn-voice-lab-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Preview_missing_and_wrong_models_never_request_a_microphone()
    {
        bool admitted = false;
        using var lab = new VoiceLab(_dir, () => admitted, _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException());
        await lab.CheckAsync(_dir);
        Assert.Null(lab.Models);
        Assert.False(lab.Available);
        admitted = true;
        await lab.CheckAsync(_dir);
        Assert.Equal(VoiceModelState.Missing, lab.Models?.State);
        Assert.False(lab.Start(VoiceAction.Enroll, true, VoiceSensitivity.Normal));
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(Path.Combine(_dir, SpeechModels.Pins[0].File), [42]);
        await lab.CheckAsync(_dir);
        Assert.Equal(VoiceModelState.Tampered, lab.Models?.State);
        Assert.False(lab.Start(VoiceAction.Arm, true, VoiceSensitivity.Normal));
        await lab.CheckAsync(@"\\server\share");
        Assert.Equal(VoiceModelState.Unreadable, lab.Models?.State);
        Assert.Null(lab.Activity);
        Assert.Null(lab.Status);
    }

    [Fact]
    public void A_network_profile_is_refused_before_reading_any_voice_data()
    {
        using var lab = new VoiceLab(@"\\server\share", () => true, _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException());
        Assert.False(lab.LocalProfile);
        Assert.False(lab.Available);
        Assert.False(lab.Forget());
    }

    [Fact]
    public async Task Templates_are_local_and_can_be_forgotten_even_without_models()
    {
        var templates = Enumerable.Range(0, VoicePhraseProfile.TemplateCount)
            .Select(_ => new[] { new float[SpeechModels.EmbeddingSize] }).ToList();
        VoicePhraseProfile.Save(_dir, VoicePhrase.FromTemplates(templates, 0.05, 0, 1));
        using var lab = new VoiceLab(_dir, () => true, _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException());
        await lab.CheckAsync(_dir);
        Assert.Equal(VoiceProfileState.Ready, lab.Phrase);
        using var trigger = VoiceTrigger.ForLab(_dir, _dir);
        Assert.True(trigger.Status().HasPhrase);
        Assert.False(trigger.StartTest());
        Assert.False(trigger.Listening);
        Assert.Equal(VoicePhraseProfile.PathIn(_dir), Assert.Single(Directory.GetFiles(_dir)));
        Assert.True(lab.Forget());
        Assert.Empty(Directory.GetFiles(_dir));
        Assert.Equal(VoiceProfileState.Missing, lab.Phrase);
    }

    [Fact]
    public void Raw_fixtures_cannot_arm_labs_and_load_failure_stops_audio()
    {
        VoicePhrase.SaveSamples(_dir, [new float[8000], new float[8000], new float[8000]]);
        using var trigger = VoiceTrigger.ForLab(_dir, _dir);
        trigger.Configure(true, VoiceSensitivity.Normal);
        trigger.SetMicAuthorized(true);
        Assert.False(trigger.Status().HasPhrase);
        Assert.False(trigger.StartTest());
        Assert.False(trigger.Listening);
        Assert.True(trigger.StartEnroll());
        trigger.Feed(new float[4800]);
        Assert.True(VoiceWait.For(() => trigger.Status().ModelProblem != null && !trigger.WorkerRunning));
        Assert.False(trigger.Listening);
        Assert.False(trigger.ModelsLoaded);
        Assert.False(VoicePhraseProfile.Exists(_dir));
        Assert.True(VoicePhrase.HasSamples(_dir));
    }

    [Fact]
    public void Voice_resources_are_in_the_native_settings_assembly()
    {
        Assert.Equal("Clip with voice", NativeSettingsView.VoiceText("title"));
        Assert.Contains("{0}", NativeSettingsView.VoiceText("progress"));
    }

    [VoiceFixtureFact]
    public async Task Pinned_synthetic_phrase_enrolls_as_templates_tests_then_arms_explicitly()
    {
        var mic = new FakeVoiceMic();
        int saves = 0;
        VoiceClipping? current = null;
        using var lab = new VoiceLab(_dir, () => true, trigger => new VoiceClipping(trigger, mic,
            () => { Interlocked.Increment(ref saves); return Task.CompletedTask; }, ownsTrigger: true),
            clipping => { current = clipping; clipping?.Connect(); });
        await lab.CheckAsync(VoiceFixtures.ModelsDir!);
        Assert.Equal(VoiceModelState.Ready, lab.Models?.State);
        Assert.False(lab.Start(VoiceAction.Enroll, false, VoiceSensitivity.Normal));
        Assert.False(lab.Start(VoiceAction.Arm, true, VoiceSensitivity.Normal));
        mic.HasMic = false;
        Assert.False(lab.Start(VoiceAction.Enroll, true, VoiceSensitivity.Normal));
        Assert.Null(current);
        Assert.Equal(0, mic.Opens);
        mic.HasMic = true;
        Assert.True(lab.Start(VoiceAction.Enroll, true, VoiceSensitivity.Normal));
        for (int i = 1; i <= 3; i++)
        {
            Say(i);
            Assert.True(VoiceWait.For(() => lab.Status!.Samples >= i || lab.Status.HasPhrase, 15000));
        }
        Assert.True(VoiceWait.For(() => lab.Status!.HasPhrase, 15000));
        lab.Stop();
        Assert.Equal(VoicePhraseProfile.PathIn(_dir), Assert.Single(Directory.GetFiles(_dir)));
        Assert.True(lab.Start(VoiceAction.Test, true, VoiceSensitivity.Normal));
        Say(0);
        Assert.True(VoiceWait.For(() => lab.Status!.LastMatch, 15000));
        lab.Stop();
        Assert.Equal(0, saves);
        Assert.True(lab.Start(VoiceAction.Arm, true, VoiceSensitivity.Normal));
        Say(0);
        Assert.True(VoiceWait.For(() => Volatile.Read(ref saves) == 1, 15000));
        lab.Stop();
        Assert.False(mic.IsOpen);
        Assert.Null(current);

        void Say(int index)
        {
            Assert.True(VoiceWait.For(() => mic.IsOpen));
            float[] input = VoiceFixtures.Load($"pos_en_v1_r{index}");
            float[] samples = new float[(input.Length + 12800) * 3];
            for (int i = 0; i < input.Length; i++)
                samples.AsSpan(3 * i, 3).Fill(input[i]);
            Assert.True(mic.Push(samples));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }
}
