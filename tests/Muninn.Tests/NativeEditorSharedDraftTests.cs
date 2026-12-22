using System.Text.Json;
using Muninn.Media;
using Muninn.NativeUi;
using Muninn.Library;
namespace Muninn.Tests;

// Quick edit and Advanced are two layouts over one NativeEditView: switching modes must neither fork nor reset the draft.
// The persisted draft must carry every part (up to 10, overlapping), per-part crop, tracks and position unchanged.
[Collection("WPF controls")]
public sealed class NativeEditorSharedDraftTests
{
    private static Task OnSta(Action action)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); result.SetResult(); }
            catch (Exception e) { result.SetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static NativeEditView NewEdit() => new(new EditSourceInfo(120, 1920, 1080, [new(1, "Game", 2), new(2, "Mic", 1)]),
        new EditSelection([new(0, 120)], null, [new(1, 1), new(2, 0.5)], "mp4", "high", null), null!, "synthetic", default);

    [Fact]
    public Task Mode_switch_keeps_one_selection_history_parts_and_tracks() => OnSta(() =>
    {
        using var edit = NewEdit();
        for (int i = 0; i < 9; i++) edit.AddRangeAt(10 + i * 0.5);   // overlapping anchors; the first part is the original
        Assert.Equal(EditorParts.AddLimit, edit.Parts.Parts.Length);
        edit.AddRangeAt(30);                                           // the limit is a refusal, not a silent drop
        Assert.Equal(EditorParts.AddLimit, edit.Parts.Parts.Length);

        var selection = edit.Selection;
        int ranges = selection.Ranges.Length;
        Assert.True(edit.CanUndo);
        for (int round = 0; round < 3; round++)
        {
            edit.SetAdvanced(true);
            Assert.Same(selection, edit.Selection);
            Assert.True(edit.CanUndo);
            edit.SetAdvanced(false);
            Assert.Same(selection, edit.Selection);
        }
        Assert.Equal(ranges, edit.Selection.Ranges.Length);

        // History is the same stack in either layout.
        edit.SetAdvanced(true);
        edit.Undo();
        Assert.Equal(EditorParts.AddLimit - 1, edit.Parts.Parts.Length);
        edit.SetAdvanced(false);
        Assert.True(edit.CanRedo);
        edit.Redo();
        Assert.Equal(EditorParts.AddLimit, edit.Parts.Parts.Length);
        Assert.Equal(new[] { 1, 2 }, edit.Selection.Tracks.Select(t => t.Index));
    });

    [Fact]
    public Task Persisted_draft_round_trips_ten_overlapping_parts_with_position() => OnSta(() =>
    {
        using var edit = NewEdit();
        for (int i = 0; i < 9; i++) edit.AddRangeAt(10 + i * 0.5);
        var parts = edit.Parts;
        var tracks = new[] { new DraftTrack(1, true, 1, "Game"), new DraftTrack(2, false, 0.5, "Mic") };
        var draft = ClipEditDraft.ForParts(parts, 42.25, true, tracks);
        Assert.True(draft.IsValid);
        var json = draft.Serialize();
        var back = JsonSerializer.Deserialize<ClipEditDraft>(json)!;
        Assert.True(back.IsValid);
        Assert.Equal(42.25, back.Position);
        Assert.Equal(EditorParts.AddLimit, back.NativeParts!.Parts.Length);
        Assert.Equal(parts.Parts.Select(p => (p.Id, p.Color, p.Range)), back.NativeParts.Parts.Select(p => (p.Id, p.Color, p.Range)));
        Assert.Equal(parts.SelectedId, back.NativeParts.SelectedId);
        Assert.Equal(tracks, back.Tracks);
    });
}
