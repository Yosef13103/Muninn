namespace QuickClip.NativeUi;

// All transitions are driven by the overlay dispatcher. The join Task is not
// the state: an attempt can finish synchronously before its Task is assigned.
internal sealed class PhonePreparationState(CancellationToken closing)
{
    private bool admitted;
    internal bool Preparing { get; private set; }
    internal bool CanConfigure => !closing.IsCancellationRequested && !Preparing && !admitted;
    internal bool CanStart(bool hasAdapter, bool consent) => CanConfigure && hasAdapter && consent;
    internal bool TryStart(bool hasAdapter, bool consent)
    {
        if (!CanStart(hasAdapter, consent)) return false;
        Preparing = true;
        return true;
    }
    internal void Finish(bool success)
    {
        admitted = success;
        Preparing = false;
    }
}
