using QuickClip.NativeUi;

namespace QuickClip.Tests;

public sealed class ReplacementRecoveryPageTests
{
    [Fact]
    public void All_receipts_remain_reachable_without_changing_order_or_restore_eligibility()
    {
        var rc = Enumerable.Range(0, 65).Select(i => (Id:i, Name:i < 2 ? "same" : $"Clip {i}", CanUndo:true))
            .Prepend((Id:65, Name:"Attention", CanUndo:false)).ToArray();
        var a = ReplacementRecoveryPage.Slice(rc, 0);
        var b = ReplacementRecoveryPage.Slice(rc, 1);
        Assert.True(a.Total == 66 && b.Total == 66 && a.Pages == 2, "full count remains visible on both pages");
        Assert.True(a.Rows.Length == 64 && b.Rows.Length == 2, "no more than 64 mounted rows");
        Assert.True(a.Rows.Concat(b.Rows).SequenceEqual(rc), "all IDs reachable in original urgency order");
        Assert.True(a.Rows.Count(row => row.Name == "same") == 2, "same name does not collapse distinct receipts");
        Assert.True(a.Rows[0].Id == 65 && !a.Rows[0].CanUndo, "attention slot remains first and does not acquire Undo");
        Assert.True(ReplacementRecoveryPage.Slice(rc[..64], 1).Index == 0, "page clamps after shrink");
        Assert.True(ReplacementRecoveryPage.Slice(rc, int.MinValue).Index == 0 && ReplacementRecoveryPage.Slice(rc, int.MaxValue).Index == 1, "stale navigation index clamps");
        Assert.True(ReplacementRecoveryPage.Slice(Array.Empty<int>(), 5) is (0, 1, 0, {Length:0}), "empty inventory never shows a phantom row");
    }
}
