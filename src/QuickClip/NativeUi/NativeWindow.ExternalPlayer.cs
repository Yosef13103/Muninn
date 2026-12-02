using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Controls;
using QuickClip.Media;
using QuickClip.Shell;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    private void AddExternalPlayerItems(List<object> items, ClipDto clip)
    {
        var sourceLifetime = mediaLife;
        bool admitted = CanHandoffExternalPlayer(clip, sourceLifetime);
        string? preferred = AppSettings.Current.ExternalPlayerPath;
        MenuItem OpenWith(string label, string? executable, string id, string? detail = null) =>
            MenuEntry(label, "play", async () => await OpenExternalAsync(clip, sourceLifetime, executable),
                detail: detail, id: id);

        var open = OpenWith("Open saved clip in " + ExternalPlayer.Label(preferred), preferred,
            "OpenExternalPlayer", "Original saved media, not unexported edits");
        open.IsEnabled = admitted;
        items.Add(open);
        var choices = new MenuItem { Header = "Open saved clip with…", IsEnabled = admitted };
        Auto(choices, "ExternalPlayerChoices", "Open saved clip with");
        choices.Items.Add(OpenWith("Windows default app", null, "OpenExternalDefault"));
        var vlc = admitted ? ExternalPlayer.FindVlc() : null;
        if (vlc != null) choices.Items.Add(OpenWith("VLC media player", vlc, "OpenExternalVlc"));
        if (!string.IsNullOrWhiteSpace(preferred) && !string.Equals(preferred, vlc, StringComparison.OrdinalIgnoreCase))
            choices.Items.Add(OpenWith(ExternalPlayer.Label(preferred), preferred, "OpenExternalPreferred"));
        choices.Items.Add(new Separator());
        choices.Items.Add(MenuEntry("Browse for player…", "folder",
            async () => await BrowseExternalAsync(clip, sourceLifetime), id: "OpenExternalBrowse"));
        items.Add(choices);
    }

    private bool CanHandoffExternalPlayer(ClipDto clip, CancellationTokenSource? sourceLifetime) =>
        LiveRecorderAllowed && !closed && !closingPending && !transition && !libraryMutation &&
        !session.MutationActive && modalDepth == 0 && (page is "Player" or "Editor") &&
        sourceLifetime is { IsCancellationRequested: false } && ReferenceEquals(mediaLife, sourceLifetime) &&
        activeClip?.Id == clip.Id;

    private async Task BrowseExternalAsync(ClipDto clip, CancellationTokenSource? sourceLifetime)
    {
        if (!CanHandoffExternalPlayer(clip, sourceLifetime)) return;
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose external player", Filter = "Applications (*.exe)|*.exe",
            CheckFileExists = true, Multiselect = false
        };
        try
        {
            if (picker.ShowDialog(this) == true)
                await OpenExternalAsync(clip, sourceLifetime, picker.FileName);
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor, "External player picker failed", ex);
            if (CanHandoffExternalPlayer(clip, sourceLifetime)) Notify("Unable to choose a player.");
        }
    }

    private async Task OpenExternalAsync(ClipDto clip, CancellationTokenSource? sourceLifetime, string? executable)
    {
        if (!CanHandoffExternalPlayer(clip, sourceLifetime)) return;
        var token = sourceLifetime!.Token;
        string? failure = await RunExternalPlayerHandoffAsync(
            ready => session.Editor.OpenSavedExternalAsync(clip.Id, executable, token, ready),
            () => CanHandoffExternalPlayer(clip, sourceLifetime), token,
            start => Process.Start(start)?.Dispose());
        if (failure != null && CanHandoffExternalPlayer(clip, sourceLifetime)) Notify(failure);
    }

    internal static async Task<string?> RunExternalPlayerHandoffAsync(
        Func<Action<ProcessStartInfo>, Task> openSaved, Func<bool> isCurrent, CancellationToken token,
        Action<ProcessStartInfo> launch)
    {
        if (token.IsCancellationRequested || !isCurrent()) return null;
        try
        {
            await openSaved(start =>
            {
                token.ThrowIfCancellationRequested();
                if (!isCurrent()) throw new OperationCanceledException();
                launch(start);
            });
            return null;
        }
        catch (OperationCanceledException) { return null; }
        catch (ExportException ex) { return ex.Message; }
        catch (BridgeException) { return ExternalPlayer.ClipUnavailable; }
        catch (IOException ex) when (ex.Message is ExternalPlayer.PlayerUnavailable or ExternalPlayer.ClipUnavailable)
        {
            return ex.Message;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1155)
        {
            return "Windows has no default app for this clip type. Choose a player from the clip menu.";
        }
        catch (Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor, "External player handoff failed", ex);
            return "Unable to open the saved clip. Check the selected player or choose another.";
        }
    }
}
