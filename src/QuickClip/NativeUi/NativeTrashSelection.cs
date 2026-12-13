namespace QuickClip.NativeUi;

internal static class NativeTrashSelection
{
    internal const int Limit = 256;
    internal const string LimitMessage = "Select up to 256 clips to move to Recently Deleted.";
    internal static bool CanConfirm(int count) => count is >= 1 and <= Limit;
}
