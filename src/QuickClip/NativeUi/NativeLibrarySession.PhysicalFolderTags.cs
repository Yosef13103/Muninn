using QuickClip.Gallery;
using QuickClip.Library;

namespace QuickClip.NativeUi;

internal sealed partial class NativeLibrarySession
{
    internal sealed record PhysicalFolderPreview(ClipAnnotationTarget[] Targets, string? Folder, PhysicalFolderTagPlan[] Plans, bool Undo);

    internal Task<PhysicalFolderPreview> PreviewPhysicalFolderAsync(string[] ids, string? folder, CancellationToken ct, bool undo = false) =>
        ReadAsync(async () =>
        {
            var targets = await ResolveAnnotationTargetsAsync(ids, ct);
            var plans = await PersonalLibrary.Current.PlanPhysicalFolderTagsAsync(targets, folder, ct, undo);
            return new PhysicalFolderPreview(targets, folder, plans, undo);
        }, ct);

    internal async Task<int> MovePhysicalFolderAsync(PhysicalFolderPreview preview, CancellationToken ct)
    {
        try
        {
            return await RunMutationAsync(async () =>
            {
                int count = await PersonalLibrary.Current.ApplyPhysicalFolderTagsAsync(preview.Targets, preview.Folder, preview.Plans, ct, preview.Undo);
                foreach (var plan in preview.Plans) registry.Retire(plan.Source);
                return count;
            }, ct);
        }
        finally
        {
            // A committed move may still need recovery of the secondary catalog.
            // Always discard stale path tokens and force a real Gallery refresh.
            Library.Invalidate();
            Published?.Invoke();
        }
    }
}
