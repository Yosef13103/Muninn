using Muninn.Gallery;
using static Muninn.Library.LibraryDatabase;

namespace Muninn.Library;

// A named reference set, not a destination or a game-local folder.
internal sealed record LibraryReferenceCollection(Guid Id,string Name);

internal sealed partial class LibraryIndex
{
    private static string NormalizeReferenceName(string name)
    {
        name=name.Trim().Normalize();
        if(!ClipDetails.IsValidTag(name))throw new ArgumentException("Enter a valid collection name.");
        return name;
    }

    internal Task<LibraryReferenceCollection[]> ReadReferenceCollectionsAsync(CancellationToken token=default)=>Run(token,ct=>{
        using var connection=_database.Open();
        using var command=Command(connection,null,"SELECT id,name FROM reference_collections ORDER BY name_key,id;");
        using var reader=command.ExecuteReader();
        var result=new List<LibraryReferenceCollection>();
        while(reader.Read()){ct.ThrowIfCancellationRequested();result.Add(new(Guid.Parse(reader.GetString(0)),reader.GetString(1)));}
        return result.ToArray();
    });

    private static void InsertReference(Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction tx,LibraryReferenceCollection item)
    {
        string key=LibraryFiles.TextKey(item.Name);
        if(Convert.ToInt64(Scalar(connection,tx,"SELECT count(*) FROM reference_collections WHERE name_key=$key;",("$key",key)))!=0)
            throw new LibraryConflictException("A reference collection with that name already exists.");
        Execute(connection,tx,"INSERT INTO reference_collections(id,name,name_key) VALUES($id,$name,$key);",
            ("$id",Id(item.Id)),("$name",item.Name),("$key",key));
    }

    internal async Task<LibraryReferenceCollection> CreateWithClipsAsync(string name,
        IReadOnlyCollection<ClipAnnotationTarget> targets,CancellationToken token=default)
    {
        var item=new LibraryReferenceCollection(Guid.NewGuid(),NormalizeReferenceName(name));
        await AssignCollectionsAsync(targets,null,null,token,item,createReference:true).ConfigureAwait(false);
        return item;
    }

    internal Task<LibraryReferenceCollection> CreateReferenceCollectionAsync(string name,CancellationToken token=default)
    {
        var item=new LibraryReferenceCollection(Guid.NewGuid(),NormalizeReferenceName(name));
        return Run(token,ct=>{
            using var connection=_database.Open();using var tx=connection.BeginTransaction(deferred:false);
            InsertReference(connection,tx,item);
            ct.ThrowIfCancellationRequested();tx.Commit();return item;
        });
    }

    // Null name removes just the definition and its reference edges (FK cascade).
    internal Task<int> EditReferenceCollectionAsync(LibraryReferenceCollection expected,string? name,CancellationToken token=default)
    {
        if(expected.Id==Guid.Empty)throw new ArgumentException("Select a collection.");
        name=name==null?null:NormalizeReferenceName(name);
        return Run(token,ct=>{
            using var connection=_database.Open();using var tx=connection.BeginTransaction(deferred:false);
            var id=Id(expected.Id);
            if(Convert.ToInt64(Scalar(connection,tx,"SELECT count(*) FROM reference_collections WHERE id=$id AND name=$name;",
                ("$id",id),("$name",expected.Name)))!=1)
                throw new LibraryConflictException("Collection changed. Refresh.");
            if(name!=null&&Convert.ToInt64(Scalar(connection,tx,"SELECT count(*) FROM reference_collections WHERE name_key=$key AND id<>$id;",
                ("$key",LibraryFiles.TextKey(name)),("$id",id)))!=0)
                throw new LibraryConflictException("A reference collection with that name already exists.");
            int result=name==null?Execute(connection,tx,"DELETE FROM reference_collections WHERE id=$id;",("$id",id))
                :Execute(connection,tx,"UPDATE reference_collections SET name=$name,name_key=$key WHERE id=$id;",
                    ("$id",id),("$name",name),("$key",LibraryFiles.TextKey(name)));
            ct.ThrowIfCancellationRequested();tx.Commit();return result;
        });
    }
}
