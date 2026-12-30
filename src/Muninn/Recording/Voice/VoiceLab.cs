using Muninn.Discovery;
using System.Net.Http;

namespace Muninn.Recording.Voice;

internal enum VoiceAction { Enroll, Test, Arm }

/// <summary>One host session. Only Arm enables saves, even after an enrollment or a test ends.</summary>
internal sealed class VoiceLab(string dataDir, Func<bool> admitted, Func<VoiceTrigger, VoiceClipping> create,
    Action<VoiceClipping?> attach) : IDisposable
{
    private VoiceClipping? _clipping;
    private bool _disposed;
    internal VoiceModelCheck? Models { get; private set; }
    internal VoiceProfileState Phrase { get; private set; } = VoiceProfileState.Missing;
    internal VoiceAction? Activity { get; private set; }
    internal VoiceStatus? Status => _clipping?.Trigger.Status();
    internal bool Receiving => _clipping is { Token: not 0, Trigger.ModelsLoaded: true };
    internal bool LocalProfile { get; } = LocalFolder(dataDir) != null;
    internal bool Available => !_disposed && LocalProfile && admitted();
    internal bool Checking { get; private set; }
    private CancellationTokenSource? download;
    internal bool Downloading => download != null;
    internal void CancelDownload() => download?.Cancel();

    internal Task CheckDefaultAsync() => CheckAsync(VoiceModelDownload.DirectoryFor(dataDir), allowBundled: true);

    internal async Task<bool> DownloadAsync()
    {
        if (!Available || Checking || Activity != null) return false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        download = timeout;
        Checking = true;
        try
        {
            using var client = new HttpClient();
            var path = await Task.Run(() => VoiceModelDownload.FetchAsync(dataDir, client, timeout.Token));
            if (!Available) return false;
            Models = new(VoiceModelState.Ready, path, null);
            Phrase = VoicePhraseProfile.Load(dataDir).State;
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
            or HttpRequestException or OperationCanceledException or ArgumentException)
        {
            return false;
        }
        finally { download = null; Checking = false; }
    }

    private static string? LocalFolder(string directory)
    {
        var path = CatalogPaths.LocalPath(directory);
        return path != null && new DriveInfo(path).DriveType is DriveType.Fixed or DriveType.Removable ? path : null;
    }

    // On demand, from the visible Labs page. The worker verifies the bytes again when loading.
    internal async Task CheckAsync(string directory, bool allowBundled = false)
    {
        if (!Available || Checking || Activity != null) return;
        Checking = true;
        try
        {
            (Models, Phrase) = await Task.Run(() =>
            {
                var path = LocalFolder(directory);
                var check = path != null
                    ? VoiceModelLocation.Check(path)
                    : new VoiceModelCheck(VoiceModelState.Unreadable, directory, null);
                if (allowBundled && check.State == VoiceModelState.Missing)
                    check = VoiceModelLocation.CheckBundled();
                return (check, VoicePhraseProfile.Load(dataDir).State);
            });
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Models = new(VoiceModelState.Unreadable, directory, null);
        }
        finally { Checking = false; }
    }

    internal bool Start(VoiceAction action, bool micConsent, VoiceSensitivity sensitivity)
    {
        if (!micConsent || !Available || Checking || Activity != null || Models is not { State: VoiceModelState.Ready } models)
            return false;
        var trigger = VoiceTrigger.ForLab(models.Directory, dataDir);
        try
        {
            if (action != VoiceAction.Enroll && !trigger.Status().HasPhrase) return false;
            _clipping = create(trigger);
            _clipping.Configure(action == VoiceAction.Arm, VoiceClipSettings.Normalize(sensitivity));
            _clipping.OptIn(true);
            attach(_clipping);
            if (!_clipping.Connected) return false;
            bool started = action switch
            {
                VoiceAction.Enroll => trigger.StartEnroll(),
                VoiceAction.Test => trigger.StartTest(),
                VoiceAction.Arm => true,
                _ => false,
            };
            if (started) Activity = action;
            return started;
        }
        finally
        {
            if (Activity == null)
            {
                if (_clipping == null) trigger.Dispose();
                else Stop();
            }
        }
    }

    internal void Stop()
    {
        if (_clipping == null) return;
        _clipping.OptIn(false);
        attach(null);
        _clipping.Dispose();
        _clipping = null;
        if (Activity == VoiceAction.Enroll) Phrase = VoicePhraseProfile.Load(dataDir).State;
        Activity = null;
    }

    internal bool Forget()
    {
        if (!Available || Checking || Activity != null) return false;
        try
        {
            VoicePhraseProfile.Delete(dataDir);
            Phrase = VoiceProfileState.Missing;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        _disposed = true;
        CancelDownload();
        Stop();
    }
}
