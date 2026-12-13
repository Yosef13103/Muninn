namespace QuickClip.NativeUi;

// The inventory caller owns an immutable snapshot ordered by urgency.
// This helper only slices it: navigation neither opens receipts nor makes them actionable.
internal static class ReplacementRecoveryPage
{
    internal const int Size = 64;

    internal static (int Index, int Pages, int Total, T[] Rows) Slice<T>(IReadOnlyList<T> inventory, int requested)
    {
        int total = inventory.Count;
        int pages = total == 0 ? 1 : (total - 1) / Size + 1;
        int index = Math.Clamp(requested, 0, pages - 1);
        int offset = index * Size;
        var rows = new T[Math.Min(Size, total - offset)];
        for (int i = 0; i < rows.Length; i++)
            rows[i] = inventory[offset + i];
        return (index, pages, total, rows);
    }
}
