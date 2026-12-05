using System.Security.Cryptography;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.Recording;

namespace QuickClip.Tests;

[Collection("media")]
public sealed class PhysicalFolderTagTests(MediaFixture media)
{
    private sealed record Fixture(string Root, string Base, string Source, string Db, Guid RootId,
        LibraryIndex Index, ReplaySegmentCatalog Catalog, AppSettings Settings, Guid Session, Guid SourceId);
    private async Task<Fixture> Create()
    {
        string key = Guid.NewGuid().ToString("N")[..8];
        string root = Directory.CreateDirectory(media.Out("folder-tags-" + key)).FullName;
        string baseDir = Directory.CreateDirectory(Path.Combine(root, "Terraria", "tModLoader")).FullName;
        string path = Path.Combine(baseDir, "original.mkv");
        await MediaFixture.WriteRemuxMkvAsync(path);
        Guid session = Guid.NewGuid();
        ClipDetailsStore.Write(path, new(DateTimeOffset.UnixEpoch.AddDays(7), "tModLoader", "Original")
        {
            GameId = "steam:1281930", RecordingSessionId = session, IsFavorite = true,
            Tags = ["Funny"], Bookmarks = [new(.3, "Mark")],
            InitialAudioMix = [new(0, "Mic", 75)], RecordedDurationSeconds = 1
        });
        string db = media.Out(key + "-folder.sqlite3");
        var catalog = new ReplaySegmentCatalog(media.Out(key + "-sources.sqlite3"));
        var receipt = new ReplaySaveReceipt(path, "tModLoader", session, 1, TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1), TimeSpan.Zero, TimeSpan.FromSeconds(1), 1, 1, DateTimeOffset.UtcNow, [])
            { VideoOutput = new ReplayVideoOutput(1920, 1080, 30) };
        var source = catalog.Register(receipt)!;
        var index = new LibraryIndex(db, Path.Combine(AppProfile.LocalDirectory, "clip-details"), folderMoveCatalog: catalog);
        Guid rootId = await index.RegisterRootAsync(root);
        await index.ReconcileAsync(rootId);
        return new(root, baseDir, path, db, rootId, index, catalog,
            new AppSettings { ClipsFolder = root, EnableLibraryIndex = true }, session, source.Id);
    }
    private static async Task<ClipAnnotationTarget> Target(Fixture f, string path)
    {
        var row = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, path));
        return new(path, row.Stamp, row.Details) { Source = MediaSource.Capture(path).Stamp };
    }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [Fact]
    public async Task Actual_media_retags_and_returns_to_original_base_with_stable_index_and_replay_source()
    {
        var f = await Create();
        var original = await Target(f, f.Source);
        var reference = await f.Index.CreateReferenceCollectionAsync("Cross game");
        await f.Index.AssignCollectionsAsync([original], null, null, referenceCollection: reference);
        original = await Target(f, f.Source);
        var stamp = original.Source!.Value;
        var draft = new ClipEditDraft(.1, .8, .4, true, [], null);
        await f.Index.SaveEditDraftAsync(f.Source, stamp, null, draft);
        string hash = Hash(f.Source);
        var plan = await f.Index.PlanPhysicalFolderTagsAsync([original], "Calamity", f.Settings, default);
        var destination = Assert.Single(plan).Destination;
        Assert.Equal(Path.Combine(f.Base, "Calamity", "original.mkv"), destination);
        Assert.False(Directory.Exists(Path.GetDirectoryName(destination)));
        Assert.Equal(1, await f.Index.ApplyPhysicalFolderTagsAsync([original], "Calamity", plan, () => f.Settings, default));
        Assert.False(File.Exists(f.Source));
        Assert.Equal(stamp, MediaSource.Capture(destination).Stamp);
        Assert.Equal(hash, Hash(destination));
        Assert.Equal(f.SourceId, Assert.Single(f.Catalog.Candidates(f.Session)).Id);
        Assert.Equal(destination, Assert.Single(f.Catalog.Candidates(f.Session)).Media.Path);
        var restarted = new LibraryIndex(f.Db, Path.Combine(AppProfile.LocalDirectory, "clip-details"), folderMoveCatalog: f.Catalog);
        await restarted.ReconcileAsync(f.RootId);
        f = f with { Index = restarted };
        var after = Assert.Single(await f.Index.ReadGalleryAsync(f.RootId, null));
        Assert.Equal(original.Details.IndexId, after.Details.IndexId);
        Assert.Equal(original.Details.GameId, after.Details.GameId);
        Assert.Equal(original.Details.Tags, after.Details.Tags);
        Assert.Equal(original.Details.Bookmarks, after.Details.Bookmarks);
        Assert.Equal(new[] { reference.Id }, after.ReferenceCollectionIds);
        Assert.True(after.Details.IsFavorite);
        Assert.NotNull(await f.Index.ReadEditDraftAsync(destination, stamp));
        Assert.Equal(75, Assert.Single(ClipDetailsStore.Read(new FileInfo(destination), "fallback", null).InitialAudioMix!).Percent);
        var current = await Target(f, destination);
        var retag = await f.Index.PlanPhysicalFolderTagsAsync([current], @"Modded\Other", f.Settings, default);
        var retagged = Assert.Single(retag).Destination;
        Assert.Equal(Path.Combine(f.Base, "Modded", "Other", "original.mkv"), retagged);
        Assert.Equal(1, await f.Index.ApplyPhysicalFolderTagsAsync([current], @"Modded\Other", retag, () => f.Settings, default));
        current = await Target(f, retagged);
        var remove = await f.Index.PlanPhysicalFolderTagsAsync([current], null, f.Settings, default);
        Assert.Equal(f.Source, Assert.Single(remove).Destination);
        Assert.Equal(1, await f.Index.ApplyPhysicalFolderTagsAsync([current], null, remove, () => f.Settings, default));
        Assert.Equal(hash, Hash(f.Source));
        Assert.Equal(stamp, MediaSource.Capture(f.Source).Stamp);
        Assert.Equal(f.Source, Assert.Single(f.Catalog.Candidates(f.Session)).Media.Path);
        Assert.Empty(await f.Index.PlanPhysicalFolderTagsAsync([await Target(f, f.Source)], null, f.Settings, default));
        Assert.False(f.Index.ReplayStoragePending);
    }

    [Fact]
    public async Task Undo_survives_reopen_and_reverses_retag_or_removal_only_once()
    {
        var f = await Create();
        async Task<string> Move(string path, string? folder, bool undo = false)
        {
            var target = await Target(f, path);
            var plan = await f.Index.PlanPhysicalFolderTagsAsync([target], folder, f.Settings, default, undo);
            Assert.Equal(1, await f.Index.ApplyPhysicalFolderTagsAsync([target], folder, plan, () => f.Settings, default, undo: undo));
            return Assert.Single(plan).Destination;
        }
        string first = await Move(f.Source, "Calamity");
        string second = await Move(first, "Other");
        f = f with { Index = new LibraryIndex(f.Db, Path.Combine(AppProfile.LocalDirectory, "clip-details"), folderMoveCatalog: f.Catalog) };
        Assert.Equal(first, await Move(second, null, undo: true));
        var target = await Target(f, first);
        await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.PlanPhysicalFolderTagsAsync([target], null, f.Settings, default, undo: true));
        Assert.Equal(f.Source, await Move(first, null));
        Assert.Equal(first, await Move(f.Source, null, undo: true));
        Assert.Equal(first, Assert.Single(f.Catalog.Candidates(f.Session)).Media.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirmation_rejects_another_folder_or_undo_mode_before_any_move(bool undo)
    {
        var f = await Create();
        var original = await Target(f, f.Source);
        string hash = Hash(f.Source);
        var first = await f.Index.PlanPhysicalFolderTagsAsync([original], "First", f.Settings, default);
        await f.Index.ApplyPhysicalFolderTagsAsync([original], "First", first, () => f.Settings, default);
        string currentPath = Assert.Single(first).Destination;
        var current = await Target(f, currentPath);
        var removePreview = await f.Index.PlanPhysicalFolderTagsAsync([current], null, f.Settings, default);
        // Removal and Undo can have the same destination but remain distinct confirmations.
        Assert.Equal(f.Source, Assert.Single(removePreview).Destination);
        var error = await Assert.ThrowsAsync<LibraryConflictException>(() => f.Index.ApplyPhysicalFolderTagsAsync(
            [current], undo ? null : "Other", removePreview, () => f.Settings, default, undo: undo));
        Assert.Equal("The preview changed. Review the destinations again.", error.Message);
        Assert.Equal(hash, Hash(currentPath));
        Assert.False(File.Exists(f.Source));
        Assert.False(File.Exists(Path.Combine(f.Base, "Other", "original.mkv")));
        Assert.Equal(current.Details.IndexId, (await Target(f, currentPath)).Details.IndexId);
        Assert.Equal(currentPath, Assert.Single(f.Catalog.Candidates(f.Session)).Media.Path);
        var undoPreview = await f.Index.PlanPhysicalFolderTagsAsync([current], null, f.Settings, default, undo: true);
        Assert.Equal(1, await f.Index.ApplyPhysicalFolderTagsAsync([current], null, undoPreview, () => f.Settings, default, undo: true));
        Assert.Equal(hash, Hash(f.Source));
        Assert.False(File.Exists(currentPath));
        Assert.False(f.Index.ReplayStoragePending);
    }

    [Fact]
    public async Task Batch_failure_rolls_back_all_files_and_index_rows()
    {
        var f = await Create();
        string second = Path.Combine(f.Base, "second.mkv");
        File.Copy(f.Source, second);
        await f.Index.ReconcileAsync(f.RootId);
        var targets = new[] { await Target(f, f.Source), await Target(f, second) };
        var hashes = targets.Select(t => Hash(t.Path)).ToArray();
        var plans = await f.Index.PlanPhysicalFolderTagsAsync(targets, "Calamity", f.Settings, default);
        Assert.Equal(2, plans.Length);
        await Assert.ThrowsAsync<IOException>(() => f.Index.ApplyPhysicalFolderTagsAsync(targets, "Calamity", plans,
            () => f.Settings, default, () => throw new IOException("Injected before commit")));
        for (int i = 0; i < targets.Length; i++)
        {
            Assert.Equal(hashes[i], Hash(targets[i].Path));
            Assert.False(File.Exists(plans[i].Destination));
            Assert.Equal(targets[i].Details.IndexId, (await Target(f, targets[i].Path)).Details.IndexId);
        }
        Assert.False(f.Index.ReplayStoragePending);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restart_recovers_journal_at_either_side_of_database_commit(bool committed)
    {
        var f = await Create();
        var target = await Target(f, f.Source);
        var plan = Assert.Single(await f.Index.PlanPhysicalFolderTagsAsync([target], "Calamity", f.Settings, default));
        var database = new LibraryDatabase(f.Db);
        var journal = new ReplayStorageJournal(database, f.Catalog);
        Directory.CreateDirectory(Path.GetDirectoryName(plan.Destination)!);
        using (var db = database.Open())
        using (var tx = db.BeginTransaction(deferred: false))
        {
            journal.Apply(new(Guid.NewGuid(), false, [new(plan.Root, plan.Source, plan.Destination)],
                FolderMoves: [new(plan.ClipId, target.Details, plan.ReplaySourceId)]), default);
            if (committed)
            {
                LibraryDatabase.Execute(db, tx, """
                    UPDATE clips SET path=$path,path_key=$key,revision=revision+1 WHERE id=$id;
                    INSERT INTO physical_folder_tags(clip_id,base_directory,folder_relative,current_path,can_undo)
                    VALUES($id,$base,'Calamity',$path,1);
                    """, ("$path",plan.Destination),("$key",LibraryFiles.PathKey(plan.Destination)),
                    ("$id",plan.ClipId.ToString("N")),("$base",f.Base));
                tx.Commit();
            }
        }
        Assert.True(journal.Pending);
        Assert.False(File.Exists(f.Source));
        var reopened = new LibraryIndex(f.Db, Path.Combine(AppProfile.LocalDirectory, "clip-details"), folderMoveCatalog:f.Catalog);
        var rows = await reopened.ReadGalleryAsync(f.RootId,null);
        string expected = committed ? plan.Destination : f.Source;
        Assert.Equal(expected, Assert.Single(rows).Path);
        Assert.Equal(plan.ClipId, Assert.Single(rows).Details.IndexId);
        Assert.Equal(plan.Source.Stamp, MediaSource.Capture(expected).Stamp);
        Assert.Equal(expected, Assert.Single(f.Catalog.Candidates(f.Session)).Media.Path);
        Assert.False(journal.Pending);
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("rollback")]
    [InlineData("committed")]
    [InlineData("collision")]
    public async Task Legacy_sibling_proof_recovers_with_its_recording(string scenario)
    {
        var f = await Create();
        string original = Path.Combine(f.Base,"legacy-proof.mkv");
        string proof = SharedReplayStore.ProofPath(original);
        var session = Guid.NewGuid();
        var span = ReplayOverlapMediaTests.Snapshot(media.TwoTracks,original,0,4_000_000,proofPath:proof);
        var source = MediaSource.Capture(original);
        var companion = MediaSource.Capture(proof);
        var saved = new ReplaySaveReceipt(original,"Fixture",session,5,null,TimeSpan.Zero,
            TimeSpan.FromTicks(span.First*10),TimeSpan.FromTicks(span.Last*10),17,17,
            DateTimeOffset.UnixEpoch.AddTicks(span.First*10),[]) { VideoOutput=new(640,360,30) };
        var registered = f.Catalog.Register(saved,companion,source.Stamp,standard:true)!;
        ClipDetailsStore.Write(original,new(saved.CapturedAt!.Value,"Fixture") { RecordingSessionId=session });
        await f.Index.ReconcileAsync(f.RootId);
        var target = await Target(f,original);
        var plan = Assert.Single(await f.Index.PlanPhysicalFolderTagsAsync([target],"Calamity",f.Settings,default));
        Assert.Equal(companion,plan.LegacyProof);
        string hash = Hash(original), proofHash = Hash(proof);
        string nextProof = SharedReplayStore.ProofPath(plan.Destination);
        var db = new LibraryDatabase(f.Db);
        var journal = new ReplayStorageJournal(db,f.Catalog);
        Directory.CreateDirectory(Path.GetDirectoryName(plan.Destination)!);
        if (scenario == "collision")
        {
            File.WriteAllText(nextProof,"foreign");
            await Assert.ThrowsAsync<LibraryConflictException>(()=>f.Index.ApplyPhysicalFolderTagsAsync([target],"Calamity",[plan],()=>f.Settings,default));
            Assert.Equal("foreign",File.ReadAllText(nextProof));
            Assert.Equal(hash,Hash(original));
            Assert.Equal(proofHash,Hash(proof));
            Assert.False(journal.Pending);
            return;
        }
        using (var c = db.Open())
        using (var tx = c.BeginTransaction(deferred:false))
        {
            var intent = new ReplayStorageJournal.Intent(Guid.NewGuid(),false,[new(plan.Root,source,plan.Destination)],
                FolderMoves:[new(plan.ClipId,target.Details,plan.ReplaySourceId,LegacyProof:companion)]);
            if (scenario == "partial")
                Assert.Throws<IOException>(()=>journal.Apply(intent,default,stage=>
                {
                    if (stage == "placing media 2/2") throw new IOException("Injected interruption between media and proof");
                }));
            else journal.Apply(intent,default);
            Assert.True(journal.Pending);
            Assert.False(File.Exists(original));
            Assert.Equal(scenario == "partial",File.Exists(proof));
            if (scenario == "committed")
            {
                LibraryDatabase.Execute(c,tx,"""
                    UPDATE clips SET path=$path,path_key=$key,revision=revision+1 WHERE id=$id;
                    INSERT INTO physical_folder_tags(clip_id,base_directory,folder_relative,current_path,can_undo)
                    VALUES($id,$base,'Calamity',$path,1);
                    """,("$path",plan.Destination),("$key",LibraryFiles.PathKey(plan.Destination)),
                    ("$id",plan.ClipId.ToString("N")),("$base",f.Base));
                tx.Commit();
            }
        }
        var reopened = new LibraryIndex(f.Db,Path.Combine(AppProfile.LocalDirectory,"clip-details"),folderMoveCatalog:f.Catalog);
        var row = Assert.Single(await reopened.ReadGalleryAsync(f.RootId,null),r=>r.Details.IndexId==plan.ClipId);
        bool committed = scenario == "committed";
        string expected = committed ? plan.Destination : original;
        string expectedProof = SharedReplayStore.ProofPath(expected);
        Assert.Equal(expected,row.Path);
        Assert.Equal(hash,Hash(expected));
        Assert.Equal(proofHash,Hash(expectedProof));
        Assert.Equal(companion.Stamp,MediaSource.Capture(expectedProof).Stamp);
        Assert.False(File.Exists(committed ? original : plan.Destination));
        Assert.False(File.Exists(committed ? proof : nextProof));
        var packets = f.Catalog.ReadStandardUnionSources([expected],default)[expected];
        Assert.Equal(registered.Id,packets.Packets.Source.Id);
        Assert.False(journal.Pending);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_packet_proofs_still_combine_after_physical_tag_and_undo_union(bool sibling)
    {
        var f = await Create();
        var session = Guid.NewGuid();
        string master = media.TwoTracks;
        (MediaSource Media, string Proof) Make(string name, long first, long last)
        {
            string path = Path.Combine(f.Base,name+".mkv");
            string proof = sibling ? SharedReplayStore.ProofPath(path) : f.Catalog.ReserveProofPath();
            var span = ReplayOverlapMediaTests.Snapshot(master,path,first,last,proofPath:proof);
            var source = MediaSource.Capture(path);
            var saved = new ReplaySaveReceipt(path,"Fixture",session,5,null,TimeSpan.Zero,
                TimeSpan.FromTicks(span.First*10),TimeSpan.FromTicks(span.Last*10),17,17,
                DateTimeOffset.UnixEpoch.AddTicks(span.First*10),[]) { VideoOutput=new(640,360,30) };
            Assert.NotNull(f.Catalog.Register(saved,MediaSource.Capture(proof),source.Stamp,standard:true));
            ClipDetailsStore.Write(path,new(saved.CapturedAt!.Value,"Fixture") {RecordingSessionId=session});
            return (source,proof);
        }
        var a=Make("proof-a",0,4_000_000);
        var b=Make("proof-b",2_000_000,5_000_000);
        await f.Index.ReconcileAsync(f.RootId);
        var targets=new[]{await Target(f,a.Media.Path),await Target(f,b.Media.Path)};
        var proofHashes=new[]{Hash(a.Proof),Hash(b.Proof)};
        var hashes=new[]{Hash(a.Media.Path),Hash(b.Media.Path)};
        var plans=await f.Index.PlanPhysicalFolderTagsAsync(targets,"Calamity",f.Settings,default);
        Assert.Equal(2,await f.Index.ApplyPhysicalFolderTagsAsync(targets,"Calamity",plans,()=>f.Settings,default));
        string[] paths=plans.Select(p=>p.Destination).ToArray();
        Assert.Equal(2,f.Catalog.ReadStandardUnionSources(paths,default).Count);
        string[] proofPaths = sibling ? paths.Select(SharedReplayStore.ProofPath).ToArray() : [a.Proof,b.Proof];
        Assert.Equal(proofHashes,proofPaths.Select(Hash).ToArray());
        if (sibling) Assert.All(new[]{a.Proof,b.Proof}, p => Assert.False(File.Exists(p)));
        var service=new ReplayOverlapService(f.Index,f.Catalog);
        var group=Assert.Single(await service.FindAsync(paths,default));
        var union=await service.CombineAsync(group,f.Settings,60,default);
        var combined=Assert.Single(await f.Index.ReadGalleryAsync(f.RootId,null), row=>row.Details.IndexId==union);
        var combinedTarget=await Target(f,combined.Path);
        var combinedPlan=await f.Index.PlanPhysicalFolderTagsAsync([combinedTarget],"Highlights",f.Settings,default);
        string movedUnion=Assert.Single(combinedPlan).Destination;
        Assert.Equal(1,await f.Index.ApplyPhysicalFolderTagsAsync([combinedTarget],"Highlights",combinedPlan,()=>f.Settings,default));
        Assert.Equal(union,Assert.Single(await f.Index.ReadGalleryAsync(f.RootId,null),row=>row.IsCombined).Details.IndexId);
        Assert.True(File.Exists(movedUnion));
        Assert.True(await f.Index.UndoReplayUnionAsync(f.Settings,default,union));
        Assert.Equal(hashes,paths.Select(Hash).ToArray());
        Assert.Equal(2,f.Catalog.ReadStandardUnionSources(paths,default).Count);
        // Inactive combination history does not prevent moving a restored original.
        var restored=await Target(f,paths[0]);
        var retag=await f.Index.PlanPhysicalFolderTagsAsync([restored],"Other",f.Settings,default);
        Assert.Equal(1,await f.Index.ApplyPhysicalFolderTagsAsync([restored],"Other",retag,()=>f.Settings,default));
        Assert.Equal(hashes[0],Hash(Assert.Single(retag).Destination));
        Assert.Single(f.Catalog.ReadStandardUnionSources([Assert.Single(retag).Destination],default));
        if (sibling) Assert.Equal(proofHashes[0],Hash(SharedReplayStore.ProofPath(Assert.Single(retag).Destination)));
    }
    [Fact]
    public async Task Tagged_private_proof_remux_retags_and_restores_in_the_new_folder()
    {
        var f=await Create();
        string original=Path.Combine(f.Base,"proof-remux.mkv");
        string proof=f.Catalog.ReserveProofPath();
        var session=Guid.NewGuid();
        var span=ReplayOverlapMediaTests.Snapshot(media.TwoTracks,original,0,4_000_000,proofPath:proof);
        var mediaSource=MediaSource.Capture(original);
        var saved=new ReplaySaveReceipt(original,"Fixture",session,5,null,TimeSpan.Zero,
            TimeSpan.FromTicks(span.First*10),TimeSpan.FromTicks(span.Last*10),17,17,
            DateTimeOffset.UnixEpoch.AddTicks(span.First*10),[]) { VideoOutput=new(640,360,30) };
        var registered=f.Catalog.Register(saved,MediaSource.Capture(proof),mediaSource.Stamp,standard:true)!;
        ClipDetailsStore.Write(original,new(saved.CapturedAt!.Value,"Fixture") {RecordingSessionId=session});
        await f.Index.ReconcileAsync(f.RootId);
        var target=await Target(f,original);
        var move=await f.Index.PlanPhysicalFolderTagsAsync([target],"First",f.Settings,default);
        Assert.Equal(1,await f.Index.ApplyPhysicalFolderTagsAsync([target],"First",move,()=>f.Settings,default));
        string tagged=Assert.Single(move).Destination;
        string hash=Hash(tagged);
        var plan=await f.Index.PlanRemuxAsync(f.Catalog,()=>f.Settings,[target.Details.IndexId!.Value],default);
        Assert.Empty(plan.Rejected);
        Assert.NotNull(Assert.Single(plan.Eligible).Proof);
        var jobs=new MediaJobs(MediaOwnership.Current,()=>1);
        try
        {
            var results=new List<LibraryIndex.RemuxResult>();
            await foreach(var result in f.Index.RemuxBatchAsync(plan,f.Catalog,()=>f.Settings,jobs,default))results.Add(result);
            string mp4=Assert.Single(results).Output!;
            Assert.NotNull(mp4);
            var remuxed=await Target(f,mp4);
            var retag=await f.Index.PlanPhysicalFolderTagsAsync([remuxed],"Second",f.Settings,default);
            var binding=Assert.Single(retag);
            Assert.NotNull(binding.Remux);
            Assert.Equal(1,await f.Index.ApplyPhysicalFolderTagsAsync([remuxed],"Second",retag,()=>f.Settings,default));
            var newMp4=binding.Destination;
            var nextOriginal=Path.ChangeExtension(newMp4,".mkv");
            var proofBinding=Assert.Single(await f.Index.ReadRemuxProofBindingsAsync([newMp4],null,default));
            Assert.Equal(registered.Id,proofBinding.SourceId);
            Assert.Equal(nextOriginal,proofBinding.Original.Path);
            var physical=new Dictionary<string,MediaSource>(SavedRecordingFolders.Paths) {{nextOriginal,proofBinding.Retained}};
            Assert.True(f.Catalog.ReadStandardUnionSources([nextOriginal],default,physical).ContainsKey(nextOriginal));
            var inventory=Assert.Single(await f.Index.RemuxInventoryAsync(f.Settings,default));
            Assert.True(inventory.CanUndo);
            Assert.True(await f.Index.RestoreRemuxAsync(Guid.ParseExact(inventory.Id,"N"),()=>f.Settings,default));
            Assert.Equal(hash,Hash(nextOriginal));
            Assert.Equal(target.Details.IndexId,(await Target(f,nextOriginal)).Details.IndexId);
            var restored=await Target(f,nextOriginal);
            var remove=await f.Index.PlanPhysicalFolderTagsAsync([restored],null,f.Settings,default);
            Assert.Equal(original,Assert.Single(remove).Destination);
            Assert.Equal(1,await f.Index.ApplyPhysicalFolderTagsAsync([restored],null,remove,()=>f.Settings,default));
            Assert.Equal(hash,Hash(original));
            Assert.Equal(registered.Id, f.Catalog.ReadStandardUnionSources([original],default)[original].Packets.Source.Id);
        }
        finally{await jobs.StopAsync();}
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Project_hard_links_survive_a_folder_move_or_rollback(bool fail)
    {
        var f=await Create();
        var project=ProjectLibrary.Create(f.Root,"Montage");
        Assert.Equal(1,await ProjectLibrary.AddClipsAsync(project,[f.Source]));
        string member=Assert.Single(project.Clips);
        var stamp=MediaSource.Capture(f.Source).Stamp;
        Assert.Equal(stamp,MediaSource.Capture(member).Stamp);
        string hash=Hash(member);
        var target=await Target(f,f.Source);
        var plan=await f.Index.PlanPhysicalFolderTagsAsync([target],"Calamity",f.Settings,default);
        string moved=Assert.Single(plan).Destination;
        if(fail)
        {
            await Assert.ThrowsAsync<IOException>(()=>f.Index.ApplyPhysicalFolderTagsAsync([target],"Calamity",plan,
                ()=>f.Settings,default,()=>throw new IOException("Injected")));
            Assert.False(File.Exists(moved));
            Assert.Equal(stamp,MediaSource.Capture(f.Source).Stamp);
        }
        else
        {
            Assert.Equal(1,await f.Index.ApplyPhysicalFolderTagsAsync([target],"Calamity",plan,()=>f.Settings,default));
            Assert.False(File.Exists(f.Source));
            Assert.Equal(stamp,MediaSource.Capture(moved).Stamp);
        }
        Assert.Equal(stamp,MediaSource.Capture(member).Stamp);
        Assert.Equal(hash,Hash(member));
        Assert.Equal(member,Assert.Single(ProjectLibrary.Load(project.Folder).Clips));
        Assert.False(f.Index.ReplayStoragePending);
    }

    [Fact]
    public async Task Unrelated_hard_link_is_not_authorized_by_a_gallery_move()
    {
        var f=await Create();
        string alias=Path.Combine(f.Base,"unrelated.mkv");
        Assert.True(ProjectLibrary.TryLink(f.Source,alias));
        var target=await Target(f,f.Source);
        await Assert.ThrowsAsync<LibraryConflictException>(()=>f.Index.PlanPhysicalFolderTagsAsync([target],"Calamity",f.Settings,default));
        Assert.True(File.Exists(f.Source)); Assert.True(File.Exists(alias));
    }

    [Theory]
    [InlineData("collision")]
    [InlineData("busy")]
    [InlineData("rollback")]
    [InlineData("stale")]
    public async Task Refused_or_interrupted_move_keeps_exact_original_and_catalog(string scenario)
    {
        var f = await Create();
        var target = await Target(f, f.Source);
        var plan = await f.Index.PlanPhysicalFolderTagsAsync([target], "Calamity", f.Settings, default);
        string destination = Assert.Single(plan).Destination;
        string hash = Hash(f.Source);
        IDisposable? lease = null;
        if (scenario == "collision")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(destination, "foreign occupant");
        }
        if (scenario == "busy") lease = MediaOwnership.Current.TryAcquirePlayback(plan[0].Source, target.Details.IndexId!.Value);
        if (scenario == "stale")
        {
            await f.Index.SaveGalleryDetailsAsync(target, target.Details with { IsFavorite = !target.Details.IsFavorite }, default);
        }
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => f.Index.ApplyPhysicalFolderTagsAsync([target], "Calamity", plan,
                () => f.Settings, default, scenario == "rollback" ? () => throw new IOException("Injected before commit") : null));
        }
        finally { lease?.Dispose(); }
        Assert.Equal(hash, Hash(f.Source));
        Assert.Equal(f.Source, Assert.Single(f.Catalog.Candidates(f.Session)).Media.Path);
        Assert.False(f.Index.ReplayStoragePending);
        if (scenario == "collision") Assert.Equal("foreign occupant", File.ReadAllText(destination));
        else Assert.False(File.Exists(destination));
        Assert.Equal(target.Details.IndexId, (await Target(f, f.Source)).Details.IndexId);
    }

    [Fact]
    public async Task Shared_manifest_moves_within_same_root_without_moving_backing_media()
    {
        var f = await Create();
        string backing = Path.Combine(Directory.CreateDirectory(SharedReplayManifest.Pool(f.Root)).FullName, "backing.mkv");
        File.Copy(f.Source, backing);
        var source = MediaSource.Capture(backing);
        var slice = new SharedReplayManifest.Slice(Guid.NewGuid(), Path.GetRelativePath(f.Root, backing).Replace('\\', '/'),
            source.Stamp.Identity!, source.Stamp.Created, source.Stamp.Modified, source.Stamp.Bytes, 0, 1_000_000, 0, 1_000_000, 1920, 1080);
        var manifest = new SharedReplayManifest(1, Guid.NewGuid(), f.Session, 1, DateTimeOffset.UtcNow,
            "tModLoader", 0, 1_000_000, [slice]);
        string path = manifest.Publish(f.Base, "shared");
        await f.Index.ReconcileAsync(f.RootId);
        var target = await Target(f, path);
        var plan = await f.Index.PlanPhysicalFolderTagsAsync([target], "Calamity", f.Settings, default);
        string destination = Assert.Single(plan).Destination;
        Assert.Equal(1, await f.Index.ApplyPhysicalFolderTagsAsync([target], "Calamity", plan, () => f.Settings, default));
        Assert.False(File.Exists(path));
        Assert.Equal(source, Assert.Single(SharedReplayManifest.Read(destination).ResolveSources(destination, f.Settings)));
        Assert.Equal(target.Details.IndexId, (await Target(f, destination)).Details.IndexId);
        var moved = await Target(f, destination);
        var remove = await f.Index.PlanPhysicalFolderTagsAsync([moved], null, f.Settings, default);
        Assert.Equal(1, await f.Index.ApplyPhysicalFolderTagsAsync([moved], null, remove, () => f.Settings, default));
        Assert.Equal(source, Assert.Single(SharedReplayManifest.Read(path).ResolveSources(path, f.Settings)));
    }
}
