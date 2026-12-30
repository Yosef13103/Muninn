using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Muninn.Gallery;
using Muninn.Web;

namespace Muninn.NativeUi;

// Presentation helpers shared by the game folder, tag, tag filter and montage
// project dialogs. Theme tokens only; nothing here writes to the library.
public partial class NativeWindow
{
    // Short lists stay bare; search appears once scanning by eye gets slow.
    private const int OrganizationSearchThreshold=5;
    // One library mutation resolves at most this many clips.
    private const int MaxOrganizationClips=256;

    private static TextBlock OrganizationHint(string text,double size=12,string ink="Fg2")
    {
        var hint=T(text,size,ink);hint.TextWrapping=TextWrapping.Wrap;hint.TextTrimming=TextTrimming.None;
        return hint;
    }

    // Live status line: screen readers hear results without focus moving. No
    // fixed accessible name, so the announcement is the text itself.
    private static TextBlock OrganizationStatus(string id)
    {
        var status=OrganizationHint("");AutomationProperties.SetAutomationId(status,id);
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        return status;
    }

    private static void OrganizationHeading(LibraryDialogLayout layout,string icon,string title,string intro)
    {
        var heading=H();Append(heading,Glyph(icon,22,"AccentFg"));Append(heading,T(title,20,"Fg1",true),10);
        layout.Header.Children.Add(heading);
        var line=OrganizationHint(intro,13);line.Margin=new Thickness(0,6,0,0);layout.Header.Children.Add(line);
    }

    // FolderSection returns its content panel; the card is its parent border.
    private static FrameworkElement OrganizationCard(StackPanel section)=>(FrameworkElement)section.Parent;
    private static TextBlock OrganizationCardTitle(StackPanel section)=>(TextBlock)section.Children[0];
    private static TextBlock OrganizationCardHint(StackPanel section)=>(TextBlock)section.Children[1];

    private static void ShowOrganizationCard(StackPanel section,bool visible)=>Reveal(OrganizationCard(section),visible);
    private static void Reveal(UIElement element,bool visible)=>
        element.Visibility=visible?Visibility.Visible:Visibility.Collapsed;

    // Updates a Btn label in place and keeps the accessible name in step.
    private static void SetOrganizationLabel(Button button,string label)
    {
        if(button.Content is Panel panel&&panel.Children.OfType<TextBlock>().FirstOrDefault() is {} text)text.Text=label;
        else if(button.Content is string)button.Content=label;
        AutomationProperties.SetName(button,label);
    }

    private static void MarkDestructive(Button button)
    {
        if(button.Content is Panel content)
            foreach(var label in content.Children.OfType<TextBlock>())Res(label,TextBlock.ForegroundProperty,"Err");
    }

    // A field and the one command that saves it, on the same line.
    private static Grid OrganizationInline(FrameworkElement field,FrameworkElement action)
    {
        var row=new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        field.Margin=new Thickness(0);field.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(field);
        action.Margin=new Thickness(8,0,0,0);Grid.SetColumn(action,1);row.Children.Add(action);
        return row;
    }

    // Inline confirmation next to the command that armed it. The safe choice is first and takes focus.
    private static (Border Panel,TextBlock Text,WrapPanel Actions) OrganizationConfirmation(Panel parent)
    {
        var body=new StackPanel();
        var text=OrganizationHint("",13,"Fg1");AutomationProperties.SetLiveSetting(text,AutomationLiveSetting.Assertive);body.Children.Add(text);
        var actions=new WrapPanel{Margin=new Thickness(0,8,0,0)};body.Children.Add(actions);
        var panel=Surface("Sunken",8);
        panel.Padding=new Thickness(12);panel.Margin=new Thickness(0,10,0,0);panel.BorderThickness=new Thickness(1);
        Res(panel,Border.BorderBrushProperty,"Err");panel.Child=body;panel.Visibility=Visibility.Collapsed;
        parent.Children.Add(panel);return (panel,text,actions);
    }

    private static void ShowOrganizationConfirmation(FrameworkElement panel,UIElement focus)
    {
        panel.Visibility=Visibility.Visible;panel.BringIntoView();focus.Focus();
    }

    // One row shape for folders and tags. Count is null while real counts are unknown.
    private sealed record OrganizationRow<TDefinition>(TDefinition? Definition,string Label,string Subtitle,int? Count,string? Color)
        where TDefinition:class
    {
        public Brush Swatch=>Color is {} hex?B(hex):Brushes.Transparent;
        public string CountText=>Count is {} count?OrganizeText.Plural("organize.clips",count):"";
        public string AccessibleLabel=>string.Join(", ",new[]{Label,Subtitle,CountText}.Where(part=>part.Length>0));
    }

    // ProjectList exposes ProjectSummary itself, so its text comes from a converter.
    private sealed class ProjectRowText:IValueConverter
    {
        internal static readonly ProjectRowText Instance=new();
        public object Convert(object? value,Type targetType,object? parameter,CultureInfo culture)=>value switch
        {
            int count=>OrganizeText.Plural("organize.clips",count),
            ProjectSummary project=>project.Name+", "+OrganizeText.Plural("organize.clips",project.ClipCount),
            _=>""
        };
        public object ConvertBack(object? value,Type targetType,object? parameter,CultureInfo culture)=>throw new NotSupportedException();
    }

    private static DataTemplate OrganizationRowTemplate(string label,string? subtitle,BindingBase count,string? swatch)
    {
        // Inherit the row foreground so selection and high contrast stay legible.
        static FrameworkElementFactory Text(BindingBase value,string size,double opacity)
        {
            var text=new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty,value);
            text.SetBinding(TextBlock.ForegroundProperty,new Binding(nameof(Control.Foreground)){RelativeSource=new RelativeSource(RelativeSourceMode.FindAncestor,typeof(ListBoxItem),1)});
            text.SetResourceReference(TextBlock.FontSizeProperty,size);
            text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
            text.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            text.SetValue(UIElement.OpacityProperty,opacity);return text;
        }
        var row=new FrameworkElementFactory(typeof(DockPanel));
        if(swatch!=null)row.AppendChild(OrganizationSwatch(new Binding(swatch)));
        var total=Text(count,"FontSmall",.85);
        total.SetValue(DockPanel.DockProperty,Dock.Right);total.SetValue(FrameworkElement.MarginProperty,new Thickness(10,0,0,0));
        row.AppendChild(total);
        var lines=new FrameworkElementFactory(typeof(StackPanel));
        lines.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        var title=Text(new Binding(label),"FontBody",1);
        title.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
        title.SetBinding(FrameworkElement.ToolTipProperty,new Binding(label));lines.AppendChild(title);
        if(subtitle!=null)lines.AppendChild(Text(new Binding(subtitle),"FontSmall",.85));
        row.AppendChild(lines);
        return new DataTemplate{VisualTree=row};
    }

    private static FrameworkElementFactory OrganizationSwatch(BindingBase fill)
    {
        var dot=new FrameworkElementFactory(typeof(Border));
        dot.SetValue(DockPanel.DockProperty,Dock.Left);
        dot.SetValue(FrameworkElement.WidthProperty,10d);dot.SetValue(FrameworkElement.HeightProperty,10d);
        dot.SetValue(Border.CornerRadiusProperty,new CornerRadius(5));dot.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        dot.SetResourceReference(Border.BorderBrushProperty,"Fg3");
        dot.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,10,0));
        dot.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        dot.SetBinding(Border.BackgroundProperty,fill);return dot;
    }

    private ListBox OrganizationList(string id,string name,string textPath,DataTemplate template,BindingBase accessible)
    {
        var list=new ListBox{MaxHeight=300,Margin=new Thickness(0,0,0,8),Background=Brushes.Transparent,BorderThickness=new Thickness(0),
            Padding=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch,ItemTemplate=template};
        if(TryFindResource("MuninnGameRow") is Style rowStyle)
        {
            var style=new Style(typeof(ListBoxItem),rowStyle);
            style.Setters.Add(new Setter(AutomationProperties.NameProperty,accessible));
            style.Setters.Add(new Setter(MinHeightProperty,42d));
            style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(10,4,10,4)));
            list.ItemContainerStyle=style;
        }
        TextSearch.SetTextPath(list,textPath);
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        Auto(list,id,name);return list;
    }

    private ListBox OrganizationList<TDefinition>(string id,string name) where TDefinition:class
    {
        const string label=nameof(OrganizationRow<TDefinition>.Label);
        return OrganizationList(id,name,label,
            OrganizationRowTemplate(label,nameof(OrganizationRow<TDefinition>.Subtitle),
                new Binding(nameof(OrganizationRow<TDefinition>.CountText)),nameof(OrganizationRow<TDefinition>.Swatch)),
            new Binding(nameof(OrganizationRow<TDefinition>.AccessibleLabel)));
    }

    // The box sits in a one-cell grid with its visible hint; Down enters the list.
    private static TextBox OrganizationSearch(Panel parent,string id,string label,ListBox? list=null)
    {
        var search=new TextBox{MinHeight=34,MaxLength=128};Auto(search,id,label);
        var ghost=T(label,13,"Fg2");ghost.IsHitTestVisible=false;ghost.Margin=new Thickness(12,0,12,0);
        search.TextChanged+=(_,_)=>Reveal(ghost,search.Text.Length==0);
        var host=new Grid{Margin=new Thickness(0,0,0,8)};host.Children.Add(search);host.Children.Add(ghost);parent.Children.Add(host);
        if(list!=null)search.PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.Down||list.Items.Count==0)return;
            e.Handled=true;FocusOrganizationList(list);
        };
        return search;
    }

    private static void ShowOrganizationSearch(TextBox search,int total)=>
        Reveal((UIElement)search.Parent,total>OrganizationSearchThreshold||search.Text.Length>0);

    private static bool OrganizationMatches(string search,params string[] fields)=>
        fields.Any(field=>field.Contains(search.Trim(),StringComparison.CurrentCultureIgnoreCase));

    // Same comparison the index uses for uniqueness; the index stays authoritative.
    private static bool SameOrganizationName(string a,string b)=>
        a.Trim().Normalize().ToUpperInvariant()==b.Trim().Normalize().ToUpperInvariant();

    private static void FocusOrganizationList(ListBox list)
    {
        if(list.Items.Count==0||!list.IsVisible)return;
        int index=Math.Max(0,list.SelectedIndex);
        list.ScrollIntoView(list.Items[index]);list.UpdateLayout();
        if(list.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem item)item.Focus();else list.Focus();
    }

    // Locking or rebuilding a dialog drops keyboard focus. Capture it first, then
    // return to the same control, or to the list that owned it when it is gone.
    private static Action KeepOrganizationFocus(params ListBox[] lists)
    {
        var prior=Keyboard.FocusedElement as UIElement;
        var owner=lists.FirstOrDefault(list=>prior!=null&&(ReferenceEquals(list,prior)||list.IsAncestorOf(prior)))??lists[0];
        return ()=>{
            if(prior==null)return;
            if(prior.IsVisible&&prior.IsEnabled)prior.Focus();else FocusOrganizationList(owner);
        };
    }

    // Enter runs the first command that is currently offered and can act.
    private static void OnOrganizationEnter(TextBox box,params Button[] commands)=>box.KeyDown+=(_,e)=>{
        if(e.Key!=Key.Enter)return;
        e.Handled=true;PressOrganization(commands.FirstOrDefault(c=>c.Visibility==Visibility.Visible&&c.IsEnabled));
    };
    private static void OnOrganizationDelete(ListBox list,Button command)=>list.KeyDown+=(_,e)=>{
        if(e.Key!=Key.Delete||!command.IsEnabled||command.Visibility!=Visibility.Visible)return;
        e.Handled=true;PressOrganization(command);
    };
    private static void PressOrganization(Button? command)=>command?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    // Name shown for a catalog identity without a catalog lookup per card.
    private string OrganizationGameName(string id)
    {
        if(summary.NativeGames.FirstOrDefault(game=>game.GameId==id)?.Name is {Length:>0} name)return name;
        return clips.FirstOrDefault(clip=>clip.GameId==id)?.Game is {Length:>0} label?label:id;
    }

    // Whole-library clip counts for the manager lists. The Gallery summary seeds
    // them; later reads run in the background, yield to the next change, and are
    // drained before the dialog's own Gallery refresh.
    private sealed class OrganizationUsage(Func<CancellationToken,Task<LibrarySummaryDto>> read,LibrarySummaryDto initial,CancellationToken lifetime)
    {
        private CancellationTokenSource? stop;
        private Task running=Task.CompletedTask;
        internal LibrarySummaryDto? Current{get;private set;}=initial.Available?initial:null;
        internal event Action? Changed;

        internal int? Tag(long id)=>Current is {} counts?counts.NativeTags.FirstOrDefault(tag=>tag.Id==id)?.Count??0:null;
        // The summary bounds its folder list; absence is unknown, never zero.
        internal int? Folder(Guid id)=>Current?.Folders.FirstOrDefault(folder=>folder.Id==id.ToString("D"))?.Count;

        internal void Suspend()=>stop?.Cancel();
        internal void Refresh()
        {
            stop?.Cancel();
            var mine=stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            running=ReadAsync(running,mine);
        }
        internal Task StopAsync(){stop?.Cancel();return running;}

        private async Task ReadAsync(Task prior,CancellationTokenSource mine)
        {
            try
            {
                await prior;mine.Token.ThrowIfCancellationRequested();
                var next=await read(mine.Token);
                if(mine.IsCancellationRequested||!next.Available)return;
                Current=next;Changed?.Invoke();
            }
            catch(OperationCanceledException){}
            catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Organization counts unavailable",ex);}
            finally{if(ReferenceEquals(stop,mine))stop=null;mine.Dispose();}
        }
    }
}
