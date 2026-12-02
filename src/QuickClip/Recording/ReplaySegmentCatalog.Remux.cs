using QuickClip.Media;

namespace QuickClip.Recording;

internal sealed partial class ReplaySegmentCatalog
{
    // Keep registration and the final remux admission/rename/commit mutually
    // exclusive in this profile. This lease is synchronous and thread-bound.
    internal IDisposable ReserveRemuxAdmission()
    {
        Monitor.Enter(_gate);
        return new RemuxAdmission(_gate);
    }

    private sealed class RemuxAdmission(object gate) : IDisposable
    {
        public void Dispose() => Monitor.Exit(gate);
    }

    internal bool HasOtherRemuxSelections(Guid source)
    {
        lock (_gate)
        {
            using var db=Open();
            using var query=Command(db,null,"SELECT 1 FROM selection_parts WHERE source_id=$id AND selection_id<>$id LIMIT 1;",
                ("$id",source.ToString("N")));
            return query.ExecuteScalar()!=null;
        }
    }

    // Unlike the optional proof naming helper, dependency admission must fail closed.
    internal bool HasRemuxDependency(MediaSource source)
    {
        lock (_gate)
        {
            using var db = Open();
            using var query = Command(db, null, """
                SELECT 1 FROM sources WHERE path=$path OR file_identity=$identity LIMIT 1;
                """, ("$path", source.Path), ("$identity", source.Stamp.Identity!));
            return query.ExecuteScalar() != null;
        }
    }
}
