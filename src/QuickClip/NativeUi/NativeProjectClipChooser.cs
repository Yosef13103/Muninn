using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using QuickClip.Web;

namespace QuickClip.NativeUi;

// Browse the authoritative library from an already-open project, without
// discarding its order or requiring a trip back through Gallery selection.
internal sealed class NativeProjectClipChooser : Expander
{
    private readonly Func<LibraryPageQuery,CancellationToken,Task<LibraryPageDto>> read;
    private readonly Func<string[],CancellationToken,Task<int>> add;
    private readonly Func<Func<CancellationToken,Task>,Task> run;
    private readonly TextBox search=new(){MaxLength=LibraryPageQuery.MaxQuery,MinWidth=180,Margin=new Thickness(0,4,6,4)};
    private readonly ListBox list=new(){SelectionMode=SelectionMode.Extended,MaxHeight=160,MinHeight=60,DisplayMemberPath="Label"};
    private readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
    private readonly Button previous,next,append,find;
    private sealed record Choice(string Id,string Label);
    private int offset,total;
    private string query="";
    private bool loaded,busy;

    internal NativeProjectClipChooser(Func<LibraryPageQuery,CancellationToken,Task<LibraryPageDto>> read,
        Func<string[],CancellationToken,Task<int>> add,Func<Func<CancellationToken,Task>,Task> run)
    {
        this.read=read;this.add=add;this.run=run;
        Header="Browse library clips";Margin=new Thickness(0,8,0,4);
        AutomationProperties.SetAutomationId(this,"ProjectBrowseClips");
        var body=new StackPanel();
        var tools=new WrapPanel();body.Children.Add(tools);
        AutomationProperties.SetAutomationId(search,"ProjectClipSearch");AutomationProperties.SetName(search,"Search library clips");
        tools.Children.Add(search);
        find=Button("Search","ProjectClipFind",()=>LoadPageAsync(0,search.Text));
        tools.Children.Add(find);
        previous=Button("Previous","ProjectClipPrevious",()=>LoadPageAsync(Math.Max(0,offset-LibraryPageQuery.MaxLimit),query));
        next=Button("Next","ProjectClipNext",()=>LoadPageAsync(offset+LibraryPageQuery.MaxLimit,query));
        tools.Children.Add(previous);tools.Children.Add(next);
        AutomationProperties.SetAutomationId(list,"ProjectClipChoices");AutomationProperties.SetName(list,"Select library clips to add");
        body.Children.Add(list);
        append=Button("Add chosen clips","ProjectAddChosenClips",AddSelectedAsync);
        body.Children.Add(append);append.HorizontalAlignment=HorizontalAlignment.Left;
        status.SetResourceReference(TextBlock.ForegroundProperty,"Fg2");
        AutomationProperties.SetAutomationId(status,"ProjectClipChooserStatus");body.Children.Add(status);
        Content=body;
        list.SelectionChanged+=(_,_)=>Update();
        search.KeyDown+=async(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await LoadPageAsync(0,search.Text);}};
        Expanded+=async(_,_)=>{if(!loaded)await LoadPageAsync(0,search.Text);};
        Update();
    }
    private static Button Button(string label,string id,Func<Task> action)
    {
        var button=new Button{Content=label,MinHeight=30,Margin=new Thickness(0,4,6,4),Padding=new Thickness(8,3,8,3)};
        button.SetResourceReference(StyleProperty,"GhostButton");
        AutomationProperties.SetAutomationId(button,id);button.Click+=async(_,_)=>await action();return button;
    }
    private void Update()
    {
        search.IsEnabled=find.IsEnabled=list.IsEnabled=!busy;
        previous.IsEnabled=!busy&&loaded&&offset>0;
        next.IsEnabled=!busy&&loaded&&(long)offset+LibraryPageQuery.MaxLimit<total;
        append.IsEnabled=!busy&&list.SelectedItems.Count>0;
    }
    private async Task ExecuteAsync(Func<CancellationToken,Task> work)
    {
        if(busy)return;
        busy=true;Update();
        try{await run(work);}
        catch(OperationCanceledException){status.Text="Cancelled. Completed project changes are retained.";}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Project clip chooser failed",ex);status.Text="Could not complete the library request. Try again.";}
        finally{busy=false;Update();}
    }
    private Task LoadPageAsync(int at,string text)=>ExecuteAsync(async ct=>{
        loaded=false;list.ItemsSource=null;status.Text="Reading library clips…";
        try
        {
            var page=await read(new(at,LibraryPageQuery.MaxLimit,text.Trim(),true,false),ct);
            ct.ThrowIfCancellationRequested();
            offset=at;query=text.Trim();total=page.Total;
            list.ItemsSource=page.Items.Select(c=>new Choice(c.Id,$"{c.Title}  |  {c.Game}")).ToArray();
            loaded=true;
            status.Text=page.Items.Length==0?"No matching library clips.":$"{at+1:N0}–{at+page.Items.Length:N0} of {total:N0} clips. Select clips, add, then browse another page.";
        }
        catch
        {
            status.Text="Library unavailable or search cancelled. Search again to retry.";throw;
        }
    });
    private Task AddSelectedAsync()
    {
        // Capture the exact currently selected page entries in displayed order.
        var ids=list.Items.Cast<Choice>().Where(c=>list.SelectedItems.Contains(c)).Select(c=>c.Id).ToArray();
        if(ids.Length==0)return Task.CompletedTask;
        return ExecuteAsync(async ct=>{
            try
            {
                int count=await add(ids,ct);
                list.UnselectAll();status.Text=$"{count:N0} clips added to the project order.";
            }
            catch{status.Text="Add incomplete. Reopen the project to verify completed changes.";throw;}
        });
    }
}
