using QuickClip.Themes;

namespace QuickClip.NativeUi;

/// <summary>Session-local visual draft and unapplied text, independent of the settings view's lifetime.</summary>
internal sealed class NativeThemeDraft
{
    internal static ThemeDocument Default() => new("My theme", ThemePalette.Get(ThemeChoice.Dark))
    {
        HeaderPaint = ThemeHeaderPaint.Independent,
        HeaderColor = System.Windows.Media.Color.FromRgb(14, 14, 16),
    };

    private ThemeDocument? origin, visual;
    private string? originJson;
    internal ThemeDocument Visual => visual!;
    internal ThemeDocument Origin => origin!;
    internal ThemeDocument? Undo { get; private set; }
    internal string? RawJson { get; private set; }
    private readonly Dictionary<ThemeColor, string> rawStops = [];
    private int checkedRevision = -1;
    private bool dirty;
    internal bool HasRaw => RawJson is not null || rawStops.Count > 0;
    internal bool HasRawStops => rawStops.Count > 0;
    internal int Revision { get; private set; }
    internal bool OriginMatches(string? encoded) => originJson == encoded;

    internal bool IsDirty
    {
        get
        {
            if (checkedRevision == Revision) return dirty;
            dirty = HasRaw || !ReferenceEquals(Visual, Origin) && (!HasValidName || SavedThemes.Encode(Visual) != originJson);
            checkedRevision = Revision;
            return dirty;
        }
    }

    internal bool HasValidName
    {
        get
        {
            string name = Visual.Name.Trim();
            return name.Length is > 0 and <= ThemeDocument.MaxNameLength && !name.Any(char.IsControl);
        }
    }

    internal void Initialize(ThemeDocument document)
    {
        if (visual is null) Accept(document);
    }

    internal void Accept(ThemeDocument document)
    {
        originJson = SavedThemes.Encode(document);
        origin = visual = document;
        Undo = null;
        ClearRaw();
    }

    internal void Edit(ThemeDocument document, bool undoable = true)
    {
        if (ReferenceEquals(visual, document)) return;
        Undo = undoable ? visual : null;
        visual = document;
        Revision++;
    }

    internal void SetName(string name)
    {
        if (Visual.Name == name) return;
        visual = Visual with { Name = name };
        if (Undo is { } previous) Undo = previous with { Name = name };
        Revision++;
    }

    internal void UndoEdit()
    {
        if (Undo is { } previous) Edit(previous, undoable: false);
    }

    internal void SetRawJson(string? value)
    {
        if (RawJson == value) return;
        RawJson = value;
        Revision++;
    }

    internal string? RawStops(ThemeColor role) => rawStops.GetValueOrDefault(role);

    internal void SetRawStops(ThemeColor role, string? value)
    {
        if (RawStops(role) == value) return;
        if (value is null) rawStops.Remove(role);
        else rawStops[role] = value;
        Revision++;
    }

    internal void ClearRaw()
    {
        RawJson = null;
        rawStops.Clear();
        Revision++;
    }
}
