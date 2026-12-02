namespace QuickClip.NativeUi;

/// <summary>Typed, reversible preference mutation. Side effects are admitted only
/// after the existing settings persistence succeeds. Call on the UI dispatcher.</summary>
internal static class NativeSettingCommit
{
    internal static bool TrySet<T>(Func<T> read,Action<T> write,T requested,Func<bool> save,Func<T,bool>? valid=null)
    {
        if(valid!=null&&!valid(requested))return false;
        var before=read();
        if(EqualityComparer<T>.Default.Equals(before,requested))return true;
        try
        {
            write(requested);
            if(!EqualityComparer<T>.Default.Equals(read(),requested)||!save()){write(before);return false;}
            return true;
        }
        catch
        {
            write(before);
            throw;
        }
    }
    internal static bool Change<T>(Func<T> read,Action<T> write,T requested,bool reconfigure=false,Func<T,bool>? valid=null)
    {
        bool live=NativeWindow.LiveRecorderAllowed;
        // Ordinary preview keeps its historical session-only behavior. Do not
        // save or apply a production preference from an unadmitted UI.
        if(!live&&!AppSettings.SaveDisabled)return false;
        bool changed=!EqualityComparer<T>.Default.Equals(read(),requested);
        bool accepted=TrySet(read,write,requested,()=>!live||AppSettings.Current.TrySave(),valid);
        if(accepted&&changed&&live&&reconfigure)App.Host!.ScheduleRecorderReconfigure();
        return accepted;
    }
}
