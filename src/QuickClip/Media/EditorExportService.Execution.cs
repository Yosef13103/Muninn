using QuickClip.Gallery;

namespace QuickClip.Media;

internal static partial class EditorExportService
{
    internal static async Task<string> ProcessExportAsync(string destination, ExportRequest plan, ClipDetails? details,
        string? fallback, MediaJobContext job, CancellationToken ct)
    {
        long expected = plan.SizeCeilingBytes ?? plan.Media.Size;
        MediaProcessing.CheckFreeSpace(Path.GetDirectoryName(destination)!, expected);
        return await MediaProcessing.PublishAsync(destination, plan.Container.Extension, details,
            staging => EncodeExportAsync(plan with { OutputPath = staging }, expected, fallback, job, ct), ct);
    }

    internal static async Task EncodeExportAsync(ExportRequest plan, long ceiling, string? fallback, MediaJobContext job, CancellationToken ct)
    {
        Log.Event(DiagnosticCategory.Editor, $"Editor export video encoder: {(plan.VideoMode == VideoMode.Encode ? plan.EncoderId : "copy")}");
        if (plan.Quality == "size")
        {
            await TargetSizeExport.RunAsync(plan, ceiling, fallback,
                new ProgressCallback<(int Attempt, double Progress)>(p => job.Progress(p.Attempt, p.Progress)),
                job.Validating, ct, job);
            return;
        }
        await job.EncodeAsync(plan.VideoMode == VideoMode.Encode ? plan.EncoderId : "", async () =>
        {
            await ExportRunner.RunAsync(ExportBuilder.BuildArgs(plan), plan.OutputPath, plan.Duration,
                new ProgressCallback<double>(p => job.Progress(1, p)), ct);
            return true;
        }, ct);
        job.Validating();
        await TargetSizeExport.ValidateAsync(plan, ct);
    }
}
