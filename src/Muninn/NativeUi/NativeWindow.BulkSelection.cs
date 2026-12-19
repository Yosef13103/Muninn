namespace Muninn.NativeUi;

/// <summary>What multi-select should hold once a bulk Gallery action has finished.</summary>
internal static class NativeBulkSelection
{
    /// <summary>
    /// A bulk action that succeeded, or that was accepted into the job queue, releases its clips. Anything
    /// that failed stays selected so it can be retried. A cancelled or never-started action changes nothing.
    /// Only an action that covered the whole selection settles it; a single-clip menu action, or a selection that
    /// changed while the action ran, leaves selection and mode untouched.
    /// </summary>
    /// <param name="failed">Attempted clips that did not succeed; <c>null</c> when every attempted clip succeeded.</param>
    internal static (string[] Remaining, bool ExitMode) Settle(IReadOnlyCollection<string> current,
        IReadOnlyCollection<string> attempted, IReadOnlyCollection<string>? failed, bool accepted)
    {
        bool whole = current.Count == attempted.Count && attempted.All(current.Contains);
        if (!accepted || attempted.Count == 0 || !whole) return (current.ToArray(), false);
        var kept = failed == null ? [] : attempted.Where(failed.Contains).ToHashSet(StringComparer.Ordinal);
        var remaining = current.Where(id => !attempted.Contains(id) || kept.Contains(id)).ToArray();
        return (remaining, remaining.Length == 0);
    }
}

public partial class NativeWindow
{
    /// <summary>Applies <see cref="NativeBulkSelection.Settle"/> to the live Gallery selection.</summary>
    private void SettleBulkSelection(IReadOnlyCollection<string> attempted, IReadOnlyCollection<string>? failed = null, bool accepted = true)
    {
        if (closed || !accepted) return;
        var (remaining, exit) = NativeBulkSelection.Settle(selection, attempted, failed, accepted);
        selection.Clear();
        selection.UnionWith(remaining);
        if (exit) selectMode = false;
        UpdateGallerySelection();
    }
}
