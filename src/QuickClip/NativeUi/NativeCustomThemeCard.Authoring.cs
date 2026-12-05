using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickClip.Themes;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickClip.NativeUi;

internal sealed partial class NativeCustomThemeCard
{
    private int selectedStop;
    private int selectedInterval;
    private bool midpointSelected;

    private void BindInspector()
    {
        inspector.Link.Click += (_, _) => RunCommand(ToggleLink);
        inspector.HeaderPaint.SelectionChanged += (_, _) =>
        {
            if (syncing || inspector.HeaderPaint.SelectedIndex < 0) return;
            RunEdit(() =>
            {
                try
                {
                    RequireCleanRaw();
                    var document = draft.Visual;
                    var mode = (ThemeHeaderPaint)inspector.HeaderPaint.SelectedIndex;
                    draft.Edit(document with
                    {
                        HeaderPaint = mode,
                        HeaderColor = document.HeaderPaint == ThemeHeaderPaint.Legacy ? document.ColorFor(ThemeColor.Header) : document.HeaderColor,
                        KeepLowContrast = false,
                    });
                    compare.IsChecked = false;
                    SyncRaw();
                }
                finally { SyncAuthoring(); }
            });
        };
        inspector.Solid.Click += (_, _) => RunEdit(() => SetGradientMode(false));
        inspector.Gradient.Click += (_, _) => RunEdit(() => SetGradientMode(true));
        inspector.UndoRequested += () => RunEdit(() =>
        {
            RequireCleanRaw();
            draft.UndoEdit();
            compare.IsChecked = false;
            SyncDraft();
        });
        inspector.Reset.Click += (_, _) => RunEdit(() => EditPaint(NativeThemeDraft.Default().ColorFor(SelectedRole), null));
        inspector.Pick.Click += (_, _) => RunCommand(() => PickColor(stop: false));
        inspector.PickStop.Click += (_, _) => RunCommand(() => PickColor(stop: true));
        inspector.AddStop.Click += (_, _) => RunEdit(() => AddStop(null));
        inspector.RemoveStop.Click += (_, _) => RunEdit(RemoveStop);
        inspector.ApplyRaw.Click += (_, _) => RunEdit(ApplyRawStops);
        inspector.DiscardRaw.Click += (_, _) =>
        {
            draft.SetRawStops(SelectedRole, null);
            SyncDraft();
        };
        inspector.RawStops.TextChanged += (_, _) =>
        {
            if (syncing || Gradient() is not { } gradient) return;
            string value = inspector.RawStops.Text;
            draft.SetRawStops(SelectedRole, value == EncodeStops(gradient) ? null : value);
            SyncValidity();
        };
        inspector.Stop.SelectionChanged += (_, _) =>
        {
            if (syncing || inspector.Stop.SelectedIndex < 0 || Gradient() is not { } gradient) return;
            selectedStop = inspector.Stop.SelectedIndex;
            selectedInterval = Math.Min(selectedStop, gradient.Stops.Length - 2);
            midpointSelected = false;
            SyncStops(gradient);
        };
        inspector.Interval.SelectionChanged += (_, _) =>
        {
            if (syncing || inspector.Interval.SelectedIndex < 0 || Gradient() is not { } gradient) return;
            selectedInterval = inspector.Interval.SelectedIndex;
            midpointSelected = true;
            SyncStops(gradient);
        };
        inspector.ResetMidpoint.Click += (_, _) => RunEdit(() => SetMidpoint(50));

        BindField(inspector.Hex, () => EditPaint(ParseColor(inspector.Hex.Text), Gradient()));
        BindField(inspector.Angle, () => ChangeGradient(g => g with { Angle = ParseNumber(inspector.Angle, 0, 359) }));
        BindField(inspector.Position, () => EditStop(s => s with { Position = ParseNumber(inspector.Position, 0, 100) }));
        BindField(inspector.Opacity, () => EditStop(s => s with { Opacity = ParseNumber(inspector.Opacity, 0, 100) }));
        BindField(inspector.StopHex, () => EditStop(s => s with { Color = ParseColor(inspector.StopHex.Text) }));
        BindField(inspector.Midpoint, () => SetMidpoint(ParseNumber(inspector.Midpoint, 1, 99)));

        var surface = inspector.Surface;
        surface.Selected += (index, midpoint) =>
        {
            if (Gradient() is not { } gradient) return;
            if (midpoint) selectedInterval = index;
            else
            {
                selectedStop = index;
                selectedInterval = Math.Min(index, gradient.Stops.Length - 2);
            }
            midpointSelected = midpoint;
            SyncStops(gradient, updateSurface: false);
        };
        surface.AddRequested += value => RunEdit(() => AddStop(value));
        surface.PreviewChanged += (gradient, index, midpoint) =>
        {
            if (midpoint) selectedInterval = index;
            else selectedStop = index;
            midpointSelected = midpoint;
            PaintSample(draft.Visual.WithPaint(SelectedRole, draft.Visual.ColorFor(SelectedRole), gradient));
            SyncStops(gradient, updateSurface: false);
        };
        surface.Committed += (gradient, index, midpoint) => RunEdit(() =>
        {
            if (midpoint) selectedInterval = index;
            else selectedStop = index;
            EditPaint(draft.Visual.ColorFor(SelectedRole), gradient);
        });
        surface.Cancelled += SyncAuthoring;
    }

    private void BindField(TextBox field, Action commit)
    {
        void Apply()
        {
            if (syncing) return;
            RunEdit(() =>
            {
                try { commit(); }
                catch (InvalidDataException)
                {
                    SyncAuthoring();
                    throw;
                }
            });
        }
        field.LostKeyboardFocus += (_, _) => Apply();
        field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Apply(); } };
    }

    private string? EncodedVisual() => draft.HasValidName ? SavedThemes.Encode(draft.Visual) : null;
    private ThemeGradient? Gradient() => draft.Visual.Gradients.GetValueOrDefault(SelectedRole);

    private void SyncDraft()
    {
        syncing = true;
        try { name.Text = draft.Visual.Name; }
        finally { syncing = false; }
        SyncRaw();
        SyncAuthoring();
    }

    private void SyncRaw()
    {
        syncing = true;
        try { raw.Text = draft.RawJson ?? EncodedVisual() ?? ""; }
        finally { syncing = false; }
    }

    private void SyncAuthoring()
    {
        var document = draft.Visual;
        var role = SelectedRole;
        var gradient = Gradient();
        syncing = true;
        try
        {
            inspector.Hex.Text = ThemePalette.Hex(document.ColorFor(role));
            inspector.Show(document, role, draft.Undo is not null);
            inspector.RawStops.Text = draft.RawStops(role) ?? (gradient is null ? "" : EncodeStops(gradient));
            inspector.DiscardRaw.Visibility = draft.RawStops(role) is null ? Visibility.Collapsed : Visibility.Visible;
            inspector.Surface.IsEnabled = !draft.HasRaw;
        }
        finally { syncing = false; }
        if (gradient is not null) SyncStops(gradient);
        else inspector.Surface.SetState(null, document.ColorFor(role), 0);
        SyncValidity();
    }

    private void SyncStops(ThemeGradient gradient, bool updateSurface = true)
    {
        selectedStop = Math.Clamp(selectedStop, 0, gradient.Stops.Length - 1);
        selectedInterval = Math.Clamp(selectedInterval, 0, gradient.Stops.Length - 2);
        syncing = true;
        try
        {
            var stop = gradient.Stops[selectedStop];
            inspector.Angle.Text = Number(gradient.Angle);
            SetItems(inspector.Stop, gradient.Stops.Select((s, i) => $"{i + 1} / {gradient.Stops.Length} · {s.Position}%"), selectedStop);
            SetItems(inspector.Interval, Enumerable.Range(0, gradient.Stops.Length - 1).Select(i => $"Stop {i + 1} → {i + 2}"), selectedInterval);
            inspector.Position.Text = Number(stop.Position);
            inspector.Opacity.Text = Number(stop.Opacity);
            inspector.StopHex.Text = ThemePalette.Hex(stop.Color);
            inspector.Midpoint.Text = Number(gradient.MidpointAt(selectedInterval));
            inspector.ShowStop(stop);
            inspector.AddStop.IsEnabled = gradient.Stops.Length < ThemeGradient.MaxStops;
            inspector.RemoveStop.IsEnabled = gradient.Stops.Length > ThemeGradient.MinStops;
            if (updateSurface)
                inspector.Surface.SetState(gradient, draft.Visual.ColorFor(SelectedRole), selectedStop, selectedInterval, midpointSelected);
        }
        finally { syncing = false; }
    }

    private static void SetItems(System.Windows.Controls.ComboBox selector, IEnumerable<string> labels, int index)
    {
        string[] items = labels.ToArray();
        if (selector.ItemsSource is not string[] existing || !existing.SequenceEqual(items)) selector.ItemsSource = items;
        selector.SelectedIndex = index;
    }

    private void SyncValidity()
    {
        var document = draft.Visual;
        var issues = document.ReadabilityIssues()
            .GroupBy(issue => (issue.Ink, issue.Surface)).Select(group => group.OrderByDescending(issue => issue.IsGradient).First())
            .ToArray();
        bool canEdit = !draft.HasRaw && draft.HasValidName;
        bool readable = issues.Length == 0;
        validity.Text = readable ? "Readable" : document.KeepLowContrast ? "Override enabled" : "Review colors";
        validation.Text = !draft.HasValidName ? "Enter a theme name of 1–48 characters." :
            draft.HasRaw ? "Load or discard unapplied raw edits." :
            readable ? "Text and controls stand out against their surfaces." :
            string.Join("\n", issues.Select(issue =>
                $"{NativeThemeRoleLabel.Format(issue.Ink)} on {NativeThemeRoleLabel.Format(issue.Surface)} is hard to distinguish" +
                (issue.IsGradient ? " in part of the gradient." : ".")));
        validation.SetResourceReference(TextBlock.ForegroundProperty, readable && canEdit ? "ThemeCardOk" : "ThemeCardWarn");
        bool canUndoRepair = canEdit && repairRevision == draft.Revision;
        readabilityActions.Visibility = !readable && canEdit || canUndoRepair ? Visibility.Visible : Visibility.Collapsed;
        repairReadability.Visibility = allowReadabilityOverride.Visibility = !readable && canEdit ? Visibility.Visible : Visibility.Collapsed;
        allowReadabilityOverride.Content = document.KeepLowContrast ? "Require readable colors" : "Keep these colors…";
        undoReadability.Visibility = canUndoRepair ? Visibility.Visible : Visibility.Collapsed;
        save.IsEnabled = CanSave && canEdit && (readable || document.KeepLowContrast);
        inspector.Surface.IsEnabled = !draft.HasRaw;
        inspector.DiscardRaw.Visibility = draft.RawStops(SelectedRole) is null ? Visibility.Collapsed : Visibility.Visible;
        PaintSample(draft.Visual);
    }

    private void RequireCleanRaw()
    {
        if (draft.HasRaw) throw new InvalidDataException("Load or discard unapplied raw edits before changing colors.");
    }

    private void EditPaint(Color color, ThemeGradient? gradient)
    {
        var role = SelectedRole;
        var document = draft.Visual;
        if ((role != ThemeColor.Header || document.HeaderPaint == ThemeHeaderPaint.Independent) &&
            color == document.ColorFor(role) && SameGradient(gradient, Gradient()))
        {
            SyncAuthoring();
            return;
        }
        RequireCleanRaw();
        gradient?.Validate(role);
        draft.Edit(document.WithPaint(role, color, gradient));
        compare.IsChecked = false;
        SyncDraft();
    }

    private static bool SameGradient(ThemeGradient? a, ThemeGradient? b) =>
        a is null || b is null ? a is null && b is null : a.Angle == b.Angle &&
        a.Stops.SequenceEqual(b.Stops) && Enumerable.Range(0, a.Stops.Length - 1).All(i => a.MidpointAt(i) == b.MidpointAt(i));

    private void RequestRole(ThemeColor role, bool control)
    {
        var selected = SelectedRole;
        if (control && selected != role && ThemeDocument.IsSharedSurface(selected) && ThemeDocument.IsSharedSurface(role))
            RunCommand(ToggleLink);
        else if (role == selected) SyncAuthoring();
        else inspector.Role.SelectedItem = role;
    }

    private async Task ToggleLink()
    {
        var document = draft.Visual;
        var role = SelectedRole;
        try
        {
            if (!ThemeDocument.IsSharedSurface(role)) return;
            RequireCleanRaw();
            if (!document.SharedBackgroundSidebar && !document.SharedPaintsMatch() &&
                !await Confirm("Link surfaces", "Use the selected role's paint for both background and sidebar?", "Link surfaces",
                    () => SelectedRole == role)) return;
            var linked = document with { SharedBackgroundSidebar = !document.SharedBackgroundSidebar, KeepLowContrast = false };
            draft.Edit(linked.SharedBackgroundSidebar ? linked.WithPaint(role, document.ColorFor(role), Gradient()) : linked);
            compare.IsChecked = false;
            SyncRaw();
        }
        finally { SyncAuthoring(); }
    }

    private void SetGradientMode(bool enabled)
    {
        try
        {
            var gradient = Gradient();
            if (!ThemeGradient.Supports(SelectedRole) || enabled == (gradient is not null)) return;
            var color = draft.Visual.ColorFor(SelectedRole);
            selectedStop = selectedInterval = 0;
            EditPaint(color, enabled ? new ThemeGradient(0, [new(0, color, 100), new(100, Colors.Black, 25)]) : null);
        }
        finally { SyncAuthoring(); }
    }

    private static Color ParseColor(string text) => ThemePalette.TryParseColor(text, out var color) ? color
        : throw new InvalidDataException("Enter an opaque #RRGGBB color.");

    private static int ParseNumber(TextBox field, int min, int max) =>
        NativeThemeColorMath.TryNumber(field.Text, max, out int value) && value >= min ? value
            : throw new InvalidDataException($"Enter a whole number from {min} to {max}.");

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private void ChangeGradient(Func<ThemeGradient, ThemeGradient> change)
    {
        if (Gradient() is { } gradient) EditPaint(draft.Visual.ColorFor(SelectedRole), change(gradient));
    }

    private void SetMidpoint(int percent) => ChangeGradient(g => g.WithMidpoint(selectedInterval, percent));

    private void EditStop(Func<ThemeGradientStop, ThemeGradientStop> replace)
    {
        ChangeGradient(g =>
        {
            (var next, selectedStop) = NativeThemeGradientMath.Replace(g, selectedStop, replace(g.Stops[selectedStop]));
            selectedInterval = Math.Min(selectedStop, next.Stops.Length - 2);
            midpointSelected = false;
            return next;
        });
    }

    private void AddStop(int? requested)
    {
        ChangeGradient(g =>
        {
            if (g.Stops.Length == ThemeGradient.MaxStops) return g;
            var bounds = new[] { 0 }.Concat(g.Stops.Select(s => s.Position)).Append(100).ToArray();
            var gaps = bounds.Zip(bounds.Skip(1)).OrderByDescending(pair => pair.Second - pair.First);
            var largest = gaps.First();
            int wanted = requested ?? (largest.First + largest.Second + 1) / 2;
            int position = Enumerable.Range(0, 101).Where(p => g.Stops.All(s => s.Position != p))
                .OrderBy(p => Math.Abs(p - wanted)).First();
            selectedStop = g.Stops.Count(s => s.Position < position);
            selectedInterval = Math.Min(selectedStop, g.Stops.Length - 1);
            midpointSelected = false;
            var order = Enumerable.Range(0, g.Stops.Length).ToList();
            order.Insert(selectedStop, -1);
            var sampled = g.Sample(position, draft.Visual.ColorFor(SelectedRole));
            return g.WithStops(g.Stops.Insert(selectedStop, new ThemeGradientStop(position, sampled, 100)), order);
        });
    }

    private void RemoveStop()
    {
        ChangeGradient(g =>
        {
            if (g.Stops.Length == ThemeGradient.MinStops) return g;
            int removed = selectedStop;
            var stops = g.Stops.RemoveAt(removed);
            selectedStop = Math.Min(removed, stops.Length - 1);
            selectedInterval = Math.Min(selectedStop, stops.Length - 2);
            midpointSelected = false;
            return g.WithStops(stops, Enumerable.Range(0, g.Stops.Length).Where(i => i != removed).ToArray());
        });
    }

    private static string EncodeStops(ThemeGradient gradient) =>
        string.Join(Environment.NewLine, gradient.Stops.Select(s => FormattableString.Invariant($"{s.Position} {ThemePalette.Hex(s.Color)} {s.Opacity}")));

    private void ApplyRawStops()
    {
        if (Gradient() is not { } gradient) return;
        var role = SelectedRole;
        var stops = ImmutableArray.CreateBuilder<ThemeGradientStop>();
        foreach (string line in inspector.RawStops.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || !NativeThemeColorMath.TryNumber(parts[0], 100, out int position) ||
                !ThemePalette.TryParseColor(parts[1], out Color color) || !NativeThemeColorMath.TryNumber(parts[2], 100, out int opacity))
                throw new InvalidDataException("Enter each stop as position #RRGGBB opacity.");
            stops.Add(new ThemeGradientStop(position, color, opacity));
        }
        var order = stops.Count == gradient.Stops.Length ? Enumerable.Range(0, stops.Count).ToArray() :
            stops.Select(stop => Array.FindIndex(gradient.Stops.ToArray(), old => old.Position == stop.Position)).ToArray();
        var updated = gradient.WithStops(stops.ToImmutable(), order);
        updated.Validate(role);
        draft.SetRawStops(role, null);
        draft.Edit(draft.Visual.WithPaint(role, draft.Visual.ColorFor(role), updated));
        compare.IsChecked = false;
        SyncDraft();
    }

    private async Task LoadRaw(bool recover)
    {
        var document = recover ? NativeThemePreferences.RecoverDraft(raw.Text, out _) : NativeThemePreferences.Parse(raw.Text);
        if (draft.HasRawStops && !await Confirm("Load raw JSON?", "Discard unapplied raw stop edits and load this theme?", "Load into draft")) return;
        draft.ClearRaw();
        draft.Edit(document with { KeepLowContrast = false });
        compare.IsChecked = false;
        advanced.IsExpanded = false;
        SyncDraft();
        Feedback("Raw JSON loaded into the draft.");
    }

    private void DiscardRaw()
    {
        draft.SetRawJson(null);
        SyncDraft();
        advanced.IsExpanded = false;
    }

    private async Task PickColor(bool stop)
    {
        RequireCleanRaw();
        var document = draft.Visual;
        var role = SelectedRole;
        var gradient = Gradient();
        var basis = document.ColorFor(role);
        int index = selectedStop, revision = draft.Revision;
        if (stop && gradient is null) return;
        var original = stop ? new ThemePickedColor(gradient!.Stops[index].Color, gradient.Stops[index].Opacity) : new(basis, 100);
        ThemeDocument WithColor(ThemePickedColor color) => stop
            ? document.WithPaint(role, basis, gradient! with
            {
                Stops = gradient.Stops.SetItem(index, gradient.Stops[index] with { Color = color.Color, Opacity = color.Opacity }),
            })
            : document.WithPaint(role, color.Color, gradient);

        ThemePickedColor? picked;
        if (access() is { } fixture)
            picked = fixture.PickColor?.Invoke(original.Color) is { } value ? original with { Color = value } : null;
        else
        {
            if (Window.GetWindow(this) is not NativeWindow window) return;
            NativeThemeColorEditor? editor = null;
            try
            {
                bool? result = await window.ShowInWindowOverlayAsync(stop ? "Choose stop color" : "Choose color", 600, session =>
                {
                    editor = new NativeThemeColorEditor(original, stop, basis, session);
                    editor.Changed += color =>
                    {
                        if (revision != draft.Revision || SelectedRole != role) return;
                        var temporary = WithColor(color);
                        PaintSample(temporary);
                        inspector.Surface.SetState(temporary.Gradients.GetValueOrDefault(role), temporary.ColorFor(role),
                            index, selectedInterval, midpointSelected);
                    };
                    return editor;
                });
                picked = result == true && editor is { Valid: true } ? editor.Candidate : null;
            }
            finally { SyncAuthoring(); }
        }
        if (picked is not { } chosen || revision != draft.Revision || SelectedRole != role) return;
        var next = WithColor(chosen);
        EditPaint(next.ColorFor(role), next.Gradients.GetValueOrDefault(role));
    }
}
