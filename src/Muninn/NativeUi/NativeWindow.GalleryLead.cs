using System.Windows;
using System.Windows.Controls;
using Muninn.Web;

namespace Muninn.NativeUi;

// The newest clip leads the plain library at twice the size, with its next steps beside the title. It is an ordinary
// gallery card with more room: selection, hover preview, drag, menus and badges are the same code as every other card.
public partial class NativeWindow
{
    private double GalleryGap => dense ? 10 : 16;
    private double GalleryRowGap => dense ? 14 : 22;
    private double GalleryCardHeight(double cardWidth) => cardWidth * 9 / 16 + (dense ? 48 : 74);

    /// <summary>How many of the newest day's clips the lead row takes, or 0 when there is no room or too little to lead.</summary>
    internal static int LeadRowClips(int columns, int dayClips) =>
        columns < 3 || dayClips < 3 ? 0 : Math.Min(dayClips, 1 + 2 * (columns - 2));

    private Grid RenderLeadRow(NativeGalleryRow row)
    {
        int beside = row.Columns - 1;
        var grid = new Grid { Height = row.Height };
        for (int i = 0; i < beside + 2; i++)
        {
            if (i > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(GalleryGap) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(row.Width) });
        }
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(GalleryCardHeight(row.Width) + GalleryRowGap) });
        grid.RowDefinitions.Add(new RowDefinition());

        var lead = LeadCard(row.Clips[0], row.Width * 2 + GalleryGap);
        Grid.SetColumnSpan(lead, 3);
        Grid.SetRowSpan(lead, 2);
        grid.Children.Add(lead);
        for (int i = 1; i < row.Clips.Length; i++)
        {
            var card = Card(row.Clips[i], row.Width);
            Grid.SetColumn(card, (2 + (i - 1) % beside) * 2);
            Grid.SetRow(card, (i - 1) / beside);
            grid.Children.Add(card);
        }
        return grid;
    }

    private StackPanel LeadCard(ClipDto clip, double cardWidth)
    {
        var card = (StackPanel)Card(clip, cardWidth);
        var details = ((Grid)card.Children[1]).Children.OfType<StackPanel>().Single();
        var title = (TextBlock)details.Children[0];
        title.ClearValue(HeightProperty);
        Res(title, TextBlock.FontSizeProperty, "NativeSettingsText18");

        var actions = H();
        actions.Margin = new Thickness(0, 10, 0, 0);
        void Add(string text, string icon, string style, Action<Button> run)
        {
            Button? button = null;
            button = Btn(text, () => run(button!), icon, style, 28, "Lead" + text + clip.Id);
            Auto(button, "Lead" + text + clip.Id, text + " " + clip.Title);
            Append(actions, button, actions.Children.Count == 0 ? 0 : 6);
        }
        Add("Watch", "play", "PrimaryButton", async _ => await OpenGalleryClipAsync(clip, "Watch"));
        Add("Edit", "scissors", "StandardButton", async _ => await OpenGalleryClipAsync(clip, AppSettings.Current.NativeDefaultEditorMode));
        Add("Share", "share", "StandardButton", button => PrepareLeadShareMenu(button, clip).IsOpen = true);
        details.Children.Add(actions);
        return card;
    }

    internal ContextMenu PrepareLeadShareMenu(FrameworkElement target, ClipDto clip)
    {
        var menu = PrepareGalleryMenu(target, [], false, _ => { });
        foreach (var item in BuildShareMenuItems(AppSettings.Current, clip, () => ClaimGalleryMenu(menu))) menu.Items.Add(item);
        menu.Items.Add(MenuEntry("Copy share to clipboard", "copy", async () =>
        {
            if (ClaimGalleryMenu(menu)) await ShareSavedOriginalAsync(clip, ClipboardProfile(AppSettings.Current));
        }, id: "GalleryShareClipboard"));
        return menu;
    }
}
