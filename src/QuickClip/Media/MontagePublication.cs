using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Recording;

namespace QuickClip.Media;

// Both native montage routes share the same commit boundary. Before publication,
// cancellation means no output. Afterwards the validated file is kept and index
// recovery uses its own bounded deadline, not the cancelled encode token.
internal static class MontagePublication
{
    internal const string IndexIncomplete = "Montage saved, but indexing did not complete. Reveal the saved file or refresh Clips to recover it; do not export it again.";
    internal const string NotificationIncomplete = "Montage saved, but the Gallery refresh notification failed. Refresh Clips to find it.";

    internal static async Task<string> PublishAsync(string destination,ClipDetails details,Func<string,Task> produce,
        MediaJobContext job,Func<string,CancellationToken,Task>? indexPublished,Action? published,CancellationToken ct)
    {
        var directory=Path.GetDirectoryName(destination)!;
        SharedReplaySourceProtection.RequireMutable(destination);
        using var pin=LibraryFiles.OpenSafeDirectory(directory);
        string stable=LibraryFiles.StablePath(pin);
        if(!stable.StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase))
            throw new ExportException("Choose a stable local montage destination.");
        // Keep the authorized DOS directory in the journal (including contained
        // previews); the open directory and stage are checked against the physical path.
        using var stage=MediaStaging.Reserve(directory,".mp4");
        // Pin the exact stage while FFmpeg writes it. The journal alone cleans up
        // cancelled/failed stages, and will not delete a substituted occupant.
        using(var writePin=stage.HoldForExternalWrite())
        {
            if(!string.Equals(LibraryFiles.StablePath(writePin),Path.Combine(stable,Path.GetFileName(stage.Path)),StringComparison.OrdinalIgnoreCase))
                throw new ExportException("The montage staging directory changed.");
            await produce(stage.Path);
        }
        var stamp=stage.ReadCompletedStamp();
        ct.ThrowIfCancellationRequested();
        SharedReplaySourceProtection.RequireMutable(destination);
        using var current=LibraryFiles.OpenSafeDirectory(directory);
        if(LibraryFiles.StablePath(current)!=stable||
            !LibraryFiles.TryRenameVerifiedSibling(stage.Path,stamp,destination))
            throw new ExportException("The montage destination changed or became occupied.");
        job.Published(new MediaSource(destination,stamp));
        // The commit is irreversible from here. Never report cancelled or make
        // encoding retryable merely because metadata/index/notification failed.
        try
        {
            using var read=new MediaSource(destination,stamp).OpenVerified();
            ClipDetailsStore.Write(destination,details);
            if(indexPublished!=null)
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await indexPublished(destination,deadline.Token);
            }
        }
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library,"Montage saved; metadata or index refresh incomplete",ex);
            job.WarnAfterPublication(IndexIncomplete);
        }
        try{published?.Invoke();}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Library,"Montage saved; notification failed",ex);
            if(job.PublicationWarning==null)job.WarnAfterPublication(NotificationIncomplete);
        }
        return destination;
    }
}
