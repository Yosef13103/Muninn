using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuickClip.Gallery;
using QuickClip.Library;
using QuickClip.Media;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class NativeInteractionOverlayTests
{
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T item)yield return item;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static T Find<T>(DependencyObject root,string id)where T:FrameworkElement
        =>Descendants<T>(root).Single(x=>AutomationProperties.GetAutomationId(x)==id);
    private static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static NativeOverlaySession Active(NativeWindow window)=>
        (NativeOverlaySession)typeof(NativeWindow).GetField("activeOverlay",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
    private static void Arrange(FrameworkElement root)
    {
        root.Measure(new Size(692,480));root.Arrange(new Rect(0,0,692,480));root.UpdateLayout();
    }
    private static void Dispose(NativeWindow window)=>typeof(NativeWindow).GetMethod("DisposeWindow",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);

    [Fact]
    public Task Shared_operation_prompts_have_safe_dismissal_and_explicit_acceptance()=>NativeOverlayTests.Sta(async()=>{
        var window=new NativeWindow();
        try
        {
            var root=(FrameworkElement)window.Content;
            var warning=window.ConfirmOperationOverlayAsync("Confirm removal","Files remain unchanged.","Remove",destructive:true);
            Arrange(root);
            Assert.False(Active(window).RequestDismiss(true));
            Click(Find<Button>(root,"CancelOperation"));Assert.False(await warning);
            var safe=window.ConfirmOperationOverlayAsync("Continue","Fixture operation.","Continue");
            Arrange(root);Assert.True(Active(window).RequestDismiss(true));Assert.False(await safe);
            var accepted=window.ConfirmOperationOverlayAsync("Confirm","Fixture operation.","Confirm",warning:true);
            Arrange(root);Click(Find<Button>(root,"ConfirmOperation"));Assert.True(await accepted);
            var text=window.PromptTextOverlayAsync("Game name","Original","Save");
            Arrange(root);
            var input=Find<TextBox>(root,"OperationTextInput");
            input.Text=" ";Click(Find<Button>(root,"AcceptOperationText"));
            Assert.False(text.IsCompleted);Assert.False(Active(window).RequestDismiss(true));
            input.Text="  Revised  ";Click(Find<Button>(root,"AcceptOperationText"));
            Assert.Equal("Revised",await text);
            Assert.True(((FrameworkElement)window.FindName("Body")).IsEnabled);
        }
        finally{Dispose(window);}
    });

    [Fact]
    public Task Clip_details_actual_overlay_validates_and_persists_exact_indexed_annotations()=>NativeOverlayTests.Sta(async()=>{
        var scratch=Directory.CreateTempSubdirectory("muninn-wave6-annotation-");
        var window=new NativeWindow();
        try
        {
            string dir=scratch.CreateSubdirectory("clips").FullName;
            string path=Path.Combine(dir,"original.mp4");
            await File.WriteAllTextAsync(path,"fixture");
            string db=Path.Combine(scratch.FullName,"index.sqlite3");
            var index=new LibraryIndex(db,null,_=>new ClipHeader(4,null));
            var rootId=await index.RegisterRootAsync(dir);await index.ReconcileAsync(rootId);
            async Task<ClipDetails?> Read(string p,CancellationToken ct)=>(await index.ReadGalleryAsync(rootId,p,ct)).SingleOrDefault()?.Details;
            async Task<ClipAnnotationResult> Save(ClipAnnotationTarget target,ClipDetails draft,CancellationToken ct)
            {
                await index.SaveGalleryDetailsAsync(target,draft,ct);
                return new(target.Path,await Read(target.Path,ct),null);
            }
            var row=Assert.Single(await index.ReadGalleryAsync(rootId,null));
            var item=new ClipItem(new FileInfo(path),row.Details,new ClipHeader(4,null));
            var lib=new LibraryPageService(_=>Task.FromResult(new LibrarySnapshot([item],1)),()=>1,c=>MediaSource.Capture(c.Path),
                new SessionMediaRegistry(),()=>[dir]);
            string id=(await lib.PageAsync(new(0,10,"",true,false),1,default)).Items.Single().Id;
            var annotations=new WebLibraryAnnotations(lib,Read,Save);
            var initial=await annotations.ReadAsync(id,default);
            var before=await annotations.SaveAsync(id,initial with{Title="Original",Game="Fixture",Tags=["Original"],Bookmarks=[new(null,1.2345678,"Existing")]},default);
            var root=(FrameworkElement)window.Content;
            int saves=0;
            async Task Persist(WebAnnotation request){await annotations.SaveAsync(id,request,default);saves++;}
            var pending=window.ShowClipDetailsOverlayAsync(before,()=>2.5,Persist);
            Arrange(root);
            Assert.True(Active(window).AllowOutsideDismiss!());
            Find<TextBox>(root,"AnnotationTitle").Text="Revised";
            Find<TextBox>(root,"AnnotationGame").Text="Arena";
            Find<TextBox>(root,"AnnotationTags").Text="Ranked\nHighlights";
            Find<CheckBox>(root,"AnnotationFavorite").IsChecked=true;
            Assert.False(Active(window).RequestDismiss(true));
            Click(Find<Button>(root,"AddBookmark"));Arrange(root);
            var times=Descendants<TextBox>(root).Where(t=>AutomationProperties.GetAutomationId(t)=="BookmarkTime").ToArray();
            Assert.Equal(2,times.Length);times[1].Text="NaN";
            var labels=Descendants<TextBox>(root).Where(t=>AutomationProperties.GetAutomationId(t)=="BookmarkLabel").ToArray();
            labels[1].Text="New moment";
            var button=Find<Button>(root,"SaveAnnotations");
            var bounds=button.TransformToAncestor(root).TransformBounds(new Rect(0,0,button.ActualWidth,button.ActualHeight));
            Assert.True(bounds.Bottom<=root.ActualHeight-24&&bounds.Top>=24,"Fixed footer stays inside scaled-minimum overlay.");
            Click(button);
            Assert.False(pending.IsCompleted);Assert.Equal(0,saves);
            Assert.Contains("valid bookmark times",Find<TextBlock>(root,"AnnotationFeedback").Text);
            Assert.Equal(before.Revision,(await annotations.ReadAsync(id,default)).Revision);
            times[1].Text="2.5";Click(button);
            Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(10)));Assert.Equal(1,saves);
            var reopened=Assert.Single(await new LibraryIndex(db).ReadGalleryAsync(rootId,null));
            var saved=await annotations.ReadAsync(id,default);
            Assert.Equal("Revised",reopened.Details.Title);Assert.Equal("Arena",reopened.Details.Game);Assert.True(reopened.Details.IsFavorite);
            Assert.Equal(new[]{"Highlights","Ranked"},reopened.Details.Tags.Order().ToArray());
            Assert.Equal(before.Bookmarks[0].Id,saved.Bookmarks[0].Id);
            Assert.Equal(before.Bookmarks[0].Seconds,saved.Bookmarks[0].Seconds);
            Assert.Equal(2.5,saved.Bookmarks[1].Seconds);Assert.Equal("New moment",saved.Bookmarks[1].Label);
            Assert.Equal("fixture",await File.ReadAllTextAsync(path));
            var cancel=window.ShowClipDetailsOverlayAsync(saved,()=>0,Persist);
            Arrange(root);Find<TextBox>(root,"AnnotationTitle").Text="Discard this";Click(Find<Button>(root,"CancelAnnotations"));
            Assert.False(await cancel);Assert.Equal(1,saves);Assert.Equal(saved.Revision,(await annotations.ReadAsync(id,default)).Revision);
        }
        finally{Dispose(window);scratch.Delete(true);}
    });
}
