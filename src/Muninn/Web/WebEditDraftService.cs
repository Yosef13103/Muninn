using Muninn.Library;
using Muninn.Media;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Muninn.Web;

internal sealed record WebDraftSelection(MediaRange[] Ranges, EditCrop? Crop, EditTrack[] Tracks)
{
    internal IReadOnlyDictionary<int, double> DisabledTrackGains { get; init; } = new Dictionary<int, double>();
    internal EditorParts? NativeParts { get; init; }
    internal EditorSound? Sound { get; init; }
    internal EditorSound[]? Sounds { get; init; }
}
internal sealed record WebDraftState(string? Revision, WebDraftSelection? Selection, double? Position);

/// <summary>Shared SQLite draft format with optimistic concurrency; page receives a digest, not storage payload.</summary>
internal sealed class WebEditDraftService(LibraryPageService library, WebEditorService editor,
    Func<MediaSource, Task<StoredClipDraft?>> read,
    Func<MediaSource, string?, ClipEditDraft?, CancellationToken, Task> save)
{
    private static string? Revision(StoredClipDraft? draft) => draft == null ? null :
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(draft.Payload)));

    internal async Task<WebDraftState> ReadAsync(string id, CancellationToken ct,bool native=false)
    {
        var (source, _) = await library.ResolveEditAsync(id, ct);
        var draft = await read(source).WaitAsync(ct);
        if (draft == null) return new(null, null, null);
        if (draft.State is not { IsValid: true } state)
            throw new BridgeException(BridgeError.Unavailable("Saved edits could not be read. Reopen the clip in the original editor."));
        if(state.NativeParts!=null&&!native)
            throw new BridgeException(BridgeError.Unavailable("These independent edits must be opened in the native editor."));
        var info = await editor.InspectAsync(id, ct);
        var (current, _) = await library.ResolveEditAsync(id, ct);
        if (source != current) throw new BridgeException(BridgeError.NotFound());
        EditCrop? crop = null;
        if (state.Crop is { Enabled: true } c)
        {
            static int Even(double n) => checked((int)Math.Round(n / 2) * 2);
            int w = Math.Clamp(Even(c.Width), 2, info.Width / 2 * 2);
            int h = Math.Clamp(Even(c.Height), 2, info.Height / 2 * 2);
            crop = new(Math.Clamp(Even(c.X), 0, info.Width / 2 * 2 - w),
                Math.Clamp(Even(c.Y), 0, info.Height / 2 * 2 - h), w, h);
        }
        // Saved positions that reach past the clip are brought back inside it.
        var single=state.Sound?.Fit(info.Duration);var many=state.Sounds?.Select(s=>s?.Fit(info.Duration)!).ToArray();
        if(single!=null&&!single.Valid(info.Duration)||many!=null&&!EditorSound.ValidCollection(many,info.Duration))
            throw new BridgeException(BridgeError.Unavailable("Saved added sound placement no longer fits the clip."));
        var tracks = info.Tracks.Select(t => (Info: t, Draft: state.Tracks.SingleOrDefault(d => d.Index == t.Index))).ToArray();
        if (state.Tracks.Any(t => !info.Tracks.Any(i => i.Index == t.Index)))
            throw new BridgeException(BridgeError.Unavailable("Saved audio tracks changed. Reopen the clip."));
        var parts=native?(state.NativeParts??EditorParts.FromLegacy(state.KeptRanges,crop,state.Position)):null;
        if(parts!=null&&parts.Validate(info.Duration,info.Width,info.Height)!=null)
            throw new BridgeException(BridgeError.Unavailable("Saved parts no longer match the source."));
        var selection = new WebDraftSelection(parts?.Ranges??MediaRanges.Normalize(state.KeptRanges, info.Duration), parts!=null?parts.Selected.Crop:crop,
            tracks.Where(t => t.Draft?.Include != false).Select(t => new EditTrack(t.Info.Index, t.Draft?.Volume ?? 1)).ToArray())
        {
            NativeParts=parts,Sound=single,Sounds=many,
            DisabledTrackGains = tracks.Where(t => t.Draft?.Include == false)
                .ToDictionary(t => t.Info.Index, t => t.Draft!.Volume)
        };
        return new(Revision(draft), selection, Math.Clamp(state.Position, 0, info.Duration));
    }

    internal async Task<WebDraftState> SaveAsync(string id, EditSelection selection, string? revision, double position, CancellationToken ct)
    {
        var (source, _) = await library.ResolveEditAsync(id, ct);
        var info = await editor.InspectAsync(id, ct);
        var parts=selection.NativeParts;
        if(parts!=null&&(parts.Validate(info.Duration,info.Width,info.Height)!=null||
            !parts.Ranges.SequenceEqual(selection.Ranges)||parts.Selected.Crop!=selection.Crop))
            throw new BridgeException(BridgeError.InvalidParams("Invalid independent parts."));
        if(selection.HasSounds&&(parts==null||!EditorSound.ValidCollection(selection.ExternalSounds,info.Duration)))
            throw new BridgeException(BridgeError.InvalidParams("Invalid added sound or kept parts."));
        var ranges=parts?.Ranges??MediaRanges.Normalize(selection.Ranges,info.Duration);
        if (!double.IsFinite(position) || position < 0 || position > info.Duration ||
            selection.Tracks.Select(t => t.Index).Distinct().Count() != selection.Tracks.Length ||
            selection.Tracks.Any(t => !info.Tracks.Any(i => i.Index == t.Index) || !double.IsFinite(t.Gain) || t.Gain < 0 || t.Gain > 2) ||
            selection.DisabledTrackGains.Any(t => !info.Tracks.Any(i => i.Index == t.Key) ||
                selection.Tracks.Any(s => s.Index == t.Key) || !double.IsFinite(t.Value) || t.Value < 0 || t.Value > 2))
            throw new BridgeException(BridgeError.InvalidParams("Invalid draft position or tracks."));
        if (selection.Crop is { } c && (c.X < 0 || c.Y < 0 || c.W < 2 || c.H < 2 ||
            (long)c.X + c.W > info.Width || (long)c.Y + c.H > info.Height || ((c.X | c.Y | c.W | c.H) & 1) != 0))
            throw new BridgeException(BridgeError.InvalidParams("Invalid draft crop."));
        var existing = await read(source).WaitAsync(ct);
        if (Revision(existing) != revision || existing is { State: null } || existing?.State?.NativeParts!=null&&parts==null)
            throw new BridgeException(new("conflict", "Saved edits changed. Reopen this clip before saving."));
        var tracks = info.Tracks.Select(t =>
        {
            var selected = selection.Tracks.SingleOrDefault(s => s.Index == t.Index);
            return new DraftTrack(t.Index, selected != null, selected?.Gain ??
                (selection.DisabledTrackGains.TryGetValue(t.Index, out double mutedGain) ? mutedGain :
                existing?.State?.Tracks.SingleOrDefault(d => d.Index == t.Index)?.Volume ?? 1), t.Name);
        }).ToArray();
        var draft=parts!=null?ClipEditDraft.ForParts(parts,position,false,tracks) with{Sound=selection.Sound,Sounds=selection.Sounds}:
            ClipEditDraft.ForRanges(ranges, position, existing?.State?.Loop ?? AppSettings.Current.Loop, tracks,
            selection.Crop is { } crop ? new(true, crop.X, crop.Y, crop.W, crop.H, 0) : null);
        var (current, _) = await library.ResolveEditAsync(id, ct);
        if (source != current) throw new BridgeException(BridgeError.NotFound());
        ct.ThrowIfCancellationRequested();
        try { await save(source, existing?.Payload, draft, ct); }
        catch (LibraryConflictException) { throw new BridgeException(new("conflict", "Saved edits changed. Reopen this clip before saving.")); }
        return new(Revision(new(draft.Serialize(), draft)), new(ranges, selection.Crop, selection.Tracks)
        {
            NativeParts=parts,Sound=selection.Sound,Sounds=selection.Sounds,
            DisabledTrackGains = tracks.Where(t => !t.Include).ToDictionary(t => t.Index, t => t.Volume)
        }, position);
    }

    internal static (string Id, EditSelection Selection, string? Revision, double Position) Parse(JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object || p.EnumerateObject().Count() != 3 ||
            !p.TryGetProperty("selection", out var selection) || !p.TryGetProperty("revision", out var revision) ||
            !p.TryGetProperty("position", out var pos) || pos.ValueKind != JsonValueKind.Number ||
            !pos.TryGetDouble(out double seconds) || !double.IsFinite(seconds) ||
            revision.ValueKind is not (JsonValueKind.Null or JsonValueKind.String) ||
            (revision.ValueKind == JsonValueKind.String && (revision.GetString() is not { Length: 64 } hash || !hash.All(Uri.IsHexDigit))))
            throw new BridgeException(BridgeError.InvalidParams("Invalid draft request."));
        var parsed = WebEditorService.Parse(selection);
        return (parsed.Id, parsed.Selection, revision.ValueKind == JsonValueKind.Null ? null : revision.GetString(), seconds);
    }
}
