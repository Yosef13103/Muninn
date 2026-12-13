using QuickClip.NativeUi;

namespace QuickClip.Tests;

public sealed class NativeTrashSelectionTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(256, true)]
    [InlineData(257, false)]
    [InlineData(300, false)]
    public void Confirmation_eligibility_matches_the_batch_limit(int count, bool expected)
        => Assert.Equal(expected, NativeTrashSelection.CanConfirm(count));
}
