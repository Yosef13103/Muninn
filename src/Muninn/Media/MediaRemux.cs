using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Muninn.Gallery;
using Muninn.Library;
using Muninn.NativeUi;
using Muninn.Recording;

namespace Muninn.Media;

/// <summary>
/// Lossless, full-source Matroska-to-MP4 copy. No decoding, resize, crop or
/// video/audio re-encode. Explicitly preserves named AAC tracks as MP4 handler
/// names; ordinary editor Export handles actual trims, mixes and transformations.
/// </summary>
internal static class MediaRemux
{
    internal const string CaptureUtcTag = "muninn_capture_utc";
    private const string Matroska = "matroska,webm";

    internal sealed record Candidate(MediaSource Source, string Destination, MediaInfo Info);
    internal sealed record Rejected(string Path, string Reason);
    internal sealed record Plan(Candidate[] Eligible, Rejected[] Rejected);
    internal sealed record StageResult(Candidate Candidate, MediaJobState State, StagedRemux? Stage, string? Message);

    // The caller owns this private copy until it disposes it. A Library
    // replacement must reacquire visibility/mutation ownership and verify both
    // identities before locking in its own durable transaction.
    internal sealed class StagedRemux(Candidate candidate, MediaStaging staging, FileStamp stamp, string sha256) : IDisposable
    {
        internal Candidate Candidate { get; } = candidate;
        internal MediaSource Output { get; } = new(staging.Path, stamp);
        // Bound to the bytes that passed verification, not to a later occupant.
        // LIB must hash its flushed durable copy and compare to this receipt.
        internal string Sha256 { get; } = sha256;

        // Started while the stage was being verified; the commit takes ownership of it.
        private RemuxTransfer? _transfer;
        internal void Attach(RemuxTransfer? transfer) => _transfer = transfer;
        internal RemuxTransfer? TakeTransfer() => Interlocked.Exchange(ref _transfer, null);
        // Runs once everything is verified, just before the library moves the original.
        internal Func<CancellationToken, Task>? BeforeSwap { get; set; }

        internal FileStream OpenVerifiedOutput()
        {
            var handle = Output.OpenVerified();
            try
            {
                if (!LibraryFiles.HasSingleLink(handle))
                    throw new ExportException("The staged media has another link.");
                return new FileStream(handle, FileAccess.Read);
            }
            catch { handle.Dispose(); throw; }
        }

        public void Dispose()
        {
            TakeTransfer()?.Dispose();
            staging.Dispose();
        }
    }

    internal static string[] Args(MediaInfo source, string destination) => Args(source, destination, verify: false);

    private static string[] Args(MediaInfo source, string destination, bool verify, int reservedMoovBytes = 0,
        int movieOffsetMs = 0)
    {
        if (Path.GetExtension(source.Path).ToLowerInvariant() != ".mkv" ||
            Path.GetExtension(destination).ToLowerInvariant() != ".mp4" ||
            source.Video is not { Codec: "h264" or "hevc" or "av1" } ||
            source.Audio.Count > 16 ||
            source.Audio.Any(a => a.Codec != "aac"))
            throw new ExportException("Fast remux requires MKV with compatible H.264/HEVC/AV1 video and AAC audio.");
        var args = new List<string>
        {
            // MediaStaging already reserves this unique output. Overwrite only
            // that staged file, never an existing user destination.
            "-hide_banner", "-nostdin", "-loglevel", "error", "-y",
            "-protocol_whitelist", "file"
        };
        if (verify)
            args.AddRange(["-format_whitelist", Matroska, "-xerror", "-copyts", "-start_at_zero", "-progress", "pipe:1", "-nostats"]);
        args.AddRange(["-i", source.Path, "-map", "0:v:0", "-map", "0:a?", "-c", "copy", "-movflags",
            verify ? reservedMoovBytes > 0 ? "+use_metadata_tags+write_colr" : "+faststart+use_metadata_tags+write_colr" : "+faststart"]);
        if (verify)
        {
            args.AddRange(["-avoid_negative_ts", "disabled", "-use_editlist", "1", "-movie_timescale", "1000000"]);
            if (movieOffsetMs != 0)
                args.AddRange(["-output_ts_offset", (movieOffsetMs / 1000m).ToString(CultureInfo.InvariantCulture)]);
            if (reservedMoovBytes > 0)
                args.AddRange(["-moov_size", reservedMoovBytes.ToString(CultureInfo.InvariantCulture)]);
            if (source.EmbeddedCreationTime is { } captured)
                args.AddRange(["-metadata", "creation_time=" + captured.ToString("yyyy-MM-dd'T'HH:mm:ss.000000'Z'", CultureInfo.InvariantCulture),
                    "-metadata", $"{CaptureUtcTag}={captured:O}"]);
            else
                args.AddRange(["-metadata", CaptureUtcTag + "="]);
        }
        for (int i = 0; i < source.Audio.Count; i++)
        {
            var audio = source.Audio[i];
            string? name = audio.Title ?? (verify ? null : audio.DisplayName);
            if (name is { Length: > 0 and <= 128 } && !name.Any(char.IsControl))
                args.AddRange(["-metadata:s:a:" + i, "handler_name=" + name]);
            if (verify)
                args.AddRange(["-disposition:a:" + i, audio.IsDefault ? "+default" : "-default"]);
        }
        args.Add(destination);
        return args.ToArray();
    }

    // Keep the entire source stem. Truncation or sanitization could give two
    // different MKVs the same set of siblings or change an Undo binding.
    internal static IEnumerable<string> SiblingPaths(string source)
    {
        string canonical = Path.ChangeExtension(source, ".mp4");
        yield return canonical;
        for (int ordinal = 2; ordinal <= 32; ordinal++)
            yield return canonical[..^4] + " (" + ordinal.ToString(CultureInfo.InvariantCulture) + ").mp4";
    }

    internal static bool IsSibling(string source, string destination) =>
        Path.GetExtension(source).Equals(".mkv", StringComparison.OrdinalIgnoreCase) &&
        SiblingPaths(source).Contains(destination, SavedRecordingFolders.Paths);

    // Both Gallery commands pass the current, authorized indexed paths here.
    // The media service never walks storage or admits an arbitrary library root.
    internal static async Task<Plan> PlanAsync(IEnumerable<string> paths, CancellationToken ct,
        string? plannedDestination = null)
    {
        var eligible = new List<Candidate>();
        var rejected = new List<Rejected>();
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            // Ordinary browsing can include MP4, unavailable rows and internal backing.
            if (!Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (!Path.IsPathFullyQualified(path) || !LibraryFiles.EligibleFile(path) ||
                    ClipLibrary.IsMomentsPath(path) || ClipLibrary.IsSharedCopyPath(path) ||
                    !NativePreviewGate.PermitsPath(path, false))
                    throw new ExportException("Choose an available library MKV.");
                var source = MediaSource.Capture(path);
                if (source.Stamp.Identity == null)
                    throw new ExportException("The source has no verifiable file identity.");
                using var read = source.OpenVerified();
                string destination = plannedDestination ?? Path.ChangeExtension(source.Path, ".mp4");
                if (plannedDestination != null && !IsSibling(source.Path, destination))
                    throw new ExportException("The planned MP4 is not a sibling of this MKV.");
                RequireAvailableDestination(destination);
                var info = await MediaInfo.ProbeAsync(source.Path, ct, localOnly: true, formatWhitelist: Matroska, verifyCodecData: true,
                    background: true).ConfigureAwait(false);
                if (info.Video is not { Codec: "h264" or "hevc" or "av1", Width: > 0, Height: > 0 } ||
                    info.StreamCount != 1 + info.Audio.Count || info.Audio.Count > 16 ||
                    info.Audio.Any(a => a.Codec != "aac" || a.Title is { } title &&
                        (title.Length > 128 || title.Any(char.IsControl))) ||
                    !(double.IsFinite(info.Duration) && info.Duration > 0))
                    throw new ExportException("Remux requires one H.264, HEVC or AV1 video and compatible AAC tracks.");
                eligible.Add(new(source, destination, info));
            }
            catch (Exception ex) when (ex is ExportException or InvalidOperationException || LibraryFiles.IsAccessError(ex))
            {
                rejected.Add(new(path, ex is ExportException ? ex.Message : "The MKV could not be read or verified."));
            }
        }
        ct.ThrowIfCancellationRequested();
        return new(eligible.ToArray(), rejected.ToArray());
    }

    // Queue one conversion at a time so Remux All is usable beyond the queue
    // limit. The caller consumes each result (including disposal) before
    // requesting the next. A stage-only job never has a reveal target.
    internal static async IAsyncEnumerable<StageResult> StageBatchAsync(Plan plan, MediaJobs jobs,
        [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var candidate in plan.Eligible)
        {
            ct.ThrowIfCancellationRequested();
            yield return await StageOneAsync(candidate, jobs, ct).ConfigureAwait(false);
        }
    }

    private static async Task<StageResult> StageOneAsync(Candidate candidate, MediaJobs jobs, CancellationToken ct)
    {
        StagedRemux? staged = null;
        (Guid Id, Task<MediaJobView> Completion) submission;
        try
        {
            submission = jobs.Submit(new MediaJobRequest("Stage MP4 for " + Path.GetFileName(candidate.Source.Path), false,
                [candidate.Source], candidate.Destination, async (job, token) =>
                {
                    staged = await ProduceStageAsync(candidate, job, token).ConfigureAwait(false);
                    return "";
                }) { ActivityName = "Remuxing clip", AllowRetry = false, PublishesOutput = false });
        }
        catch (Exception ex) when (ex is ExportException || LibraryFiles.IsAccessError(ex))
        {
            return new(candidate, MediaJobState.Failed, null,
                ex is ExportException ? ex.Message : "The source or destination is unavailable.");
        }
        using var cancellation = ct.Register(() => jobs.Cancel(submission.Id));
        var completed = await submission.Completion.ConfigureAwait(false);
        if (ct.IsCancellationRequested || completed.State != MediaJobState.Completed)
            staged?.Dispose();
        ct.ThrowIfCancellationRequested();
        return new(candidate, completed.State, completed.State == MediaJobState.Completed ? staged : null, completed.Message);
    }

    // A library remux is one observable media job. Completion is the durable
    // replacement, not the intermediate staged file. The callback owns the
    // exclusive library/journal reservation after queue read handles are released.
    internal static async Task<MediaJobView> ReplaceOneAsync(Candidate candidate,string sourceSha256,MediaJobs jobs,
        Func<StagedRemux,MediaJobContext,CancellationToken,Task<string>> commit,CancellationToken ct,bool automatic=false,
        Action<MediaSource>? dismissFailure=null,Func<string,long,CancellationToken,RemuxTransfer>? transfer=null,
        Action? clipStillOpen=null)
    {
        StagedRemux? staged=null;
        ClipProcessing.Claim? claim=null;
        MediaJobContext? publication=null;
        string sourceDirectory = Path.GetDirectoryName(candidate.Source.Path)!;
        try
        {
            var submission=jobs.Submit(new MediaJobRequest("Remux "+Path.GetFileName(candidate.Source.Path),false,
                [candidate.Source],candidate.Destination,async (job,token)=>
                {
                    publication=job;
                    await ReplayDiskAdmission.Current.WaitForBackgroundAsync(sourceDirectory, "remux", token, deferUntilIdle:automatic).ConfigureAwait(false);
                    using var source=candidate.Source.OpenVerified(sequential: true);
                    if(!LibraryFiles.HasSingleLink(source) || LibraryFiles.HashMedia(source,token)!=sourceSha256)
                        throw new ExportException("The original bytes changed since remux planning.");
                    staged=await ProduceStageAsync(candidate,job,token,transfer).ConfigureAwait(false);
                    return staged.Output.Path;
                })
                {
                    ActivityName="Remuxing clip",AllowRetry=false,CommitWithOwnReservation=true,
                    DismissFailure=dismissFailure,
                    Replace=async (_,token)=>
                    {
                        await ReplayDiskAdmission.Current.WaitForBackgroundAsync(sourceDirectory, "remux commit", token, deferUntilIdle:automatic).ConfigureAwait(false);
                    // The clip stays open and usable while it converts. Only the swap needs it to itself:
                    // shares finish first, then viewers let go.
                    var verified=staged??throw new ExportException("Verified remux staging failed.");
                    var context=publication??throw new ExportException("Remux publication context is unavailable.");
                    verified.BeforeSwap=async swapping=>
                    {
                        await context.WaitForReadersAsync(candidate.Source,swapping).ConfigureAwait(false);
                        claim??=await ClipProcessing.ClaimAsync(candidate.Source.Path,swapping).ConfigureAwait(false);
                        // A share clicked while the viewers were letting go finishes too.
                        await context.WaitForReadersAsync(candidate.Source,swapping).ConfigureAwait(false);
                    };
                    try
                    {
                        string output=await commit(verified,context,token).ConfigureAwait(false);
                        if(claim!=null) claim.Replacement=output;
                        return output;
                    }
                    catch(ClipProcessing.StillOpenException) when(automatic)
                    {
                        clipStillOpen?.Invoke();
                        throw new AutomaticRemuxDeferredException();
                    }
                    catch(ClipProcessing.StillOpenException ex){throw new ExportException(ex.Message);}
                    catch(LibraryConflictException ex){throw new ExportException(ex.Message);}
                    },
                    Cleanup=()=>{staged?.Dispose();claim?.Dispose();}
                });
            using var cancellation=ct.Register(()=>jobs.Cancel(submission.Id, defer: automatic));
            var completed=await submission.Completion.ConfigureAwait(false);
            return completed;
        }
        finally { staged?.Dispose(); claim?.Dispose(); }
    }

    private static Task<StagedRemux> ProduceStageAsync(Candidate candidate, MediaJobContext job, CancellationToken ct,
        Func<string, long, CancellationToken, RemuxTransfer>? transfer = null) =>
        job.RetryBusyFileAsync(attempt => ProduceStageAttemptAsync(candidate, job, attempt, ct, transfer), ct);

    private static async Task<StagedRemux> ProduceStageAttemptAsync(Candidate candidate, MediaJobContext job, int attempt,
        CancellationToken ct, Func<string, long, CancellationToken, RemuxTransfer>? transfer)
    {
        RequireAvailableDestination(candidate.Destination);
        string directory = Path.Combine(AppProfile.LocalDirectory, "media-staging", "remux");
        using var verification = await MediaRemuxVerification.ReadSourceAsync(candidate.Info, ct).ConfigureAwait(false);
        MediaProcessing.CheckFreeSpace(directory, checked(candidate.Source.Stamp.Bytes + verification.ReservedMoovBytes));
        if (!NativePreviewGate.PermitsPath(directory, directory: true, allowMissing: true))
            throw new ExportException("Preview staging must remain in its disposable profile.");
        SharedReplaySourceProtection.RequireMutableDirectory(directory);
        Directory.CreateDirectory(directory);
        var staging = MediaStaging.Reserve(directory, ".mp4");
        RemuxTransfer? copy = null;
        try
        {
            using var pin = staging.HoldForExternalWrite();
            await ExportRunner.RunAsync(Args(candidate.Info, staging.Path, verify: true, verification.ReservedMoovBytes,
                verification.MovieOffsetMs), staging.Path,
                candidate.Info.Duration, new ProgressCallback<double>(p => job.Progress(attempt, p)), ct, deletePartial: false)
                .ConfigureAwait(false);
            job.Validating();
            MediaRemuxAacEdits.Apply(staging.Path, verification.PrimingEdits, ct);
            MediaRemuxAacEdits.RestoreUntrimmedTails(staging.Path, verification.UntrimmedTails, ct);
            using (var writer = new FileStream(staging.Path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                writer.Flush(flushToDisk: true);
            // Deny writes while validating the identity and its media.
            using var read = LibraryFiles.OpenMedia(staging.Path);
            if (!LibraryFiles.HasSingleLink(read))
                throw new ExportException("The staged media has another link.");
            var stamp = staging.ReadCompletedStamp();
            // The bytes are final: copy them to the destination drive while they are verified.
            copy = transfer?.Invoke(staging.Path, stamp.Bytes, ct);
            // Keep the same verified read handle open while binding the exact bytes
            // to the handoff. Library may not substitute an unverified stage copy.
            // Writers are already denied, so the bytes are hashed beside their verification.
            using var bytes = new FileStream(read, FileAccess.Read);
            using var unneeded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var hashing = SHA256.HashDataAsync(bytes, unneeded.Token).AsTask();
            try { await verification.VerifyAsync(staging.Path, ct).ConfigureAwait(false); }
            catch
            {
                unneeded.Cancel();
                await Task.WhenAny(hashing).ConfigureAwait(false);
                throw;
            }
            string sha256 = Convert.ToHexString(await hashing.ConfigureAwait(false));
            if (LibraryFiles.ReadStamp(read) != stamp || !LibraryFiles.HasSingleLink(read))
                throw new ExportException("The staged media changed during verification.");
            RequireAvailableDestination(candidate.Destination);
            ct.ThrowIfCancellationRequested();
            var verified = new StagedRemux(candidate, staging, stamp, sha256);
            verified.Attach(copy);
            return verified;
        }
        catch
        {
            copy?.Dispose();
            staging.Dispose();
            throw;
        }
    }

    private static void RequireAvailableDestination(string path)
    {
        if (LibraryFiles.InspectPath(path, directory: false) != ClipAvailability.Missing)
            throw new ExportException("The sibling MP4 path already exists or is unavailable.");
    }

    internal static (Guid Id, Task<MediaJobView> Completion) Submit(
        string source, string destination, ClipDetails? details = null)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        var media = MediaSource.Capture(source);
        return MediaJobs.Current.Submit(new MediaJobRequest(
            Path.GetFileName(source), false, [media], destination,
            async (job, ct) =>
            {
                if (Deps.FFmpeg == null || Deps.FFprobe == null)
                    throw new ExportException("FFmpeg and FFprobe are required for MP4 remuxing.");
                var original = await MediaInfo.ProbeAsync(source, ct, localOnly: true, background: true);
                MediaProcessing.CheckFreeSpace(Path.GetDirectoryName(destination)!, media.Stamp.Bytes);
                return await MediaProcessing.PublishAsync(destination, ".mp4", details,
                    async staged =>
                    {
                        var (code, _, error) = await Proc.RunAsync(Deps.FFmpeg,
                            Args(original, staged), ct, background: true);
                        if (code != 0)
                            throw new ExportException("Remux failed: " +
                                (string.IsNullOrWhiteSpace(error) ? "FFmpeg rejected the source." :
                                error.Trim()[..Math.Min(error.Trim().Length, 800)]));
                        job.Validating();
                        var result = await MediaInfo.ProbeAsync(staged, ct, localOnly: true, background: true);
                        if (original.Video?.Codec != result.Video?.Codec ||
                            result.Video?.Width != original.Video?.Width ||
                            result.Video?.Height != original.Video?.Height ||
                            result.Audio.Count != original.Audio.Count ||
                            original.Audio.Where((t, i) => t.Codec != result.Audio[i].Codec).Any() ||
                            original.Audio.Where((t, i) => t.Title != null &&
                                t.Title != result.Audio[i].Title).Any() ||
                            !double.IsFinite(result.Duration) || result.Duration <= 0 ||
                            Math.Abs(original.Duration - result.Duration) > 0.2)
                            throw new ExportException("Remux validation failed: media streams or duration changed.");
                    }, ct);
            }));
    }
}
