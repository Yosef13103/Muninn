using System.Windows;
using System.Windows.Controls;
using Muninn.Library;
using Muninn.Media;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private async Task PhysicalFolderTagAsync(string? singleId = null)
    {
        if (closed || transition || libraryMutation || session.MutationActive || !libraryReady || !IsGallery) return;
        var ids = singleId == null ? selection.ToArray() : new[] { singleId };
        if (ids.Length is < 1 or > 64) { Notify("Select up to 64 clips for a folder tag."); return; }
        libraryMutation = true;
        bool attempted = false;
        try
        {
            await DrainGalleryHoverAsync();
            await ShowInWindowOverlayAsync("Physical folder tag", 720, overlay =>
            {
                var layout = new LibraryDialogLayout("PhysicalFolderTag");
                layout.Header.Children.Add(T("Physical folder tag", 20, "Fg1", true));
                var help = T($"{ids.Length} selected · moves real files on disk", 13, "Fg2");
                help.TextWrapping = TextWrapping.Wrap; layout.Header.Children.Add(help);
                var location = FolderSection(layout.Body, "Folder path", "Replace the physical folder tag beneath each clip's remembered base. Ordinary tags and game identity stay unchanged.", "PhysicalFolderTagPathCard");
                var input = new TextBox { MaxLength = 240, MinHeight = 34 };
                Auto(input, "PhysicalFolderTagPath", "Relative folder path; empty removes the folder tag");
                FolderField(location, "Relative folder path", input);
                var hint = T(@"Use a nested path such as Modded\Calamity. Leave empty to remove the folder tag and return files to their remembered base folders.", 12, "Fg2");
                hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new(0, 6, 0, 10); location.Children.Add(hint);
                var tools = new WrapPanel(); location.Children.Add(tools);
                var destinations = FolderSection(layout.Body, "Review disk moves", "Check each before and after path. Existing files are never overwritten or given a collision suffix.", "PhysicalFolderTagPreviewCard");
                var preview = T("Preview the destinations before moving any files.", 13, "Fg1");
                preview.TextWrapping = TextWrapping.Wrap; preview.Margin = new(0, 12, 0, 4);
                Auto(preview, "PhysicalFolderMovePreview", "Folder move destinations"); destinations.Children.Add(preview);
                var paths = new StackPanel(); destinations.Children.Add(paths);
                var feedback = T("", 12, "Fg2"); feedback.TextWrapping = TextWrapping.Wrap;
                Auto(feedback, "PhysicalFolderTagFeedback", "Folder move status"); layout.Finish(feedback);
                System.Windows.Automation.AutomationProperties.SetLiveSetting(feedback, System.Windows.Automation.AutomationLiveSetting.Polite);
                NativeLibrarySession.PhysicalFolderPreview? confirmed = null;
                int draftRevision = 0;
                var cancel = Btn("Cancel", () => overlay.RequestDismiss(false), null, "StandardButton", 32, "CancelPhysicalFolderTag");
                var review = Btn("Preview move", () => {}, null, "GhostButton", 32, "PreviewPhysicalFolderTag");
                var undo = Btn("Preview undo", () => {}, null, "GhostButton", 32, "PreviewPhysicalFolderUndo");
                undo.ToolTip = "Review the last folder move for each selected clip. Undo ignores the path entered above.";
                var move = Btn("Confirm disk move", () => {}, null, "PrimaryButton", 32, "ConfirmPhysicalFolderTag");
                move.IsEnabled = false;
                tools.Children.Add(review); Append(tools, undo, 6);
                layout.Actions.Children.Add(cancel); Append(layout.Actions, move, 8);
                overlay.InitialFocus = input;
                overlay.AllowOutsideDismiss = () => !overlay.Busy;
                void Busy(bool value)
                {
                    overlay.Busy = value;
                    input.IsEnabled = cancel.IsEnabled = review.IsEnabled = undo.IsEnabled = !value;
                    move.IsEnabled = !value && confirmed?.Plans.Length > 0;
                }
                void Invalidate()
                {
                    draftRevision++;
                    confirmed = null; move.IsEnabled = false;
                    paths.Children.Clear();
                    preview.Text = "Preview the destinations before moving any files."; feedback.Text = "";
                    Res(feedback, TextBlock.ForegroundProperty, "Fg2");
                }
                input.TextChanged += (_, _) => Invalidate();
                async Task Review(bool undoLast)
                {
                    if (overlay.Busy) return;
                    Invalidate(); Busy(true);
                    int revision = draftRevision;
                    string requested = input.Text;
                    preview.Text = undoLast ? "Checking the last folder move…" : "Checking destinations…";
                    try
                    {
                        var result = await session.PreviewPhysicalFolderAsync(ids, undoLast ? null : requested, lifetime.Token, undoLast);
                        if (revision != draftRevision) return;
                        string action = result.Undo ? "Undo last folder move" : string.IsNullOrWhiteSpace(result.Folder) ? "Remove folder tag & move" : "Apply folder tag & move";
                        if (move.Content is Panel panel && panel.Children.OfType<TextBlock>().FirstOrDefault() is {} text) text.Text = action;
                        System.Windows.Automation.AutomationProperties.SetName(move, action);
                        preview.Text = result.Plans.Length == 0 ? $"0 of {ids.Length} selected clip(s) need to move." : $"{action} · {result.Plans.Length} of {ids.Length} selected clip(s) will move.";
                        for (int i = 0; i < result.Plans.Length; i++)
                        {
                            var plan = result.Plans[i];
                            var row = FolderSection(paths, $"Clip {i + 1}", result.Undo ? "Reverses this clip's last folder move." : "Filename unchanged; destination checked again when confirmed.", "PhysicalFolderMove:" + i);
                            var before = T(plan.Source.Path, 12, "Fg2"); before.TextWrapping = TextWrapping.Wrap;
                            Auto(before, "PhysicalFolderMoveBefore:" + i, "Before: " + plan.Source.Path); FolderField(row, "Before", before);
                            var after = T(plan.Destination, 12, "Fg1"); after.TextWrapping = TextWrapping.Wrap;
                            Auto(after, "PhysicalFolderMoveAfter:" + i, "After: " + plan.Destination); FolderField(row, "After", after);
                        }
                        confirmed = result;
                        feedback.Text = "No files moved yet. Confirm only after reviewing these paths.";
                    }
                    catch (OperationCanceledException) { Invalidate(); }
                    catch (Exception ex)
                    {
                        Invalidate();
                        Log.Failure(DiagnosticCategory.Library, "Folder tag preview refused", ex);
                        Res(feedback, TextBlock.ForegroundProperty, "Err");
                        feedback.Text = ex is LibraryConflictException or ExportException or ArgumentException or IOException
                            ? ex.Message : "Folder move unavailable. Refresh and try again.";
                    }
                    finally { Busy(false); }
                }
                review.Click += async (_, _) => await Review(false);
                undo.Click += async (_, _) => await Review(true);
                move.Click += async (_, _) =>
                {
                    if (overlay.Busy || confirmed is not { Plans.Length: > 0 } plan) return;
                    Busy(true); attempted = true;
                    feedback.Text = "Moving verified files…";
                    try
                    {
                        int count = await session.MovePhysicalFolderAsync(plan, lifetime.Token);
                        Notify($"Moved {count} clip(s)."); SettleBulkSelection(ids); overlay.Complete();
                    }
                    catch (OperationCanceledException) { Invalidate(); }
                    catch (Exception ex)
                    {
                        Invalidate();
                        Log.Failure(DiagnosticCategory.Library, "Folder tag move refused", ex);
                        Res(feedback, TextBlock.ForegroundProperty, "Err");
                        feedback.Text = ex is LibraryConflictException or ExportException or ArgumentException or IOException
                            ? ex.Message : "Move interrupted. Refresh Gallery to recover before retrying.";
                    }
                    finally { Busy(false); }
                };
                return layout.Root;
            }, contentOwnsScroll: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Failure(DiagnosticCategory.Library, "Folder tag dialog unavailable", ex); Notify("Folder tag unavailable."); }
        finally
        {
            libraryMutation = false;
            if (!closed)
            {
                if (attempted) await RefreshAsync(true, preserveScroll: true);
                else BuildHeader();
            }
        }
    }
}
