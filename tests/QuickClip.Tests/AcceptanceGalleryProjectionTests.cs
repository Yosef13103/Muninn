using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using QuickClip.NativeUi;
using QuickClip.Web;

namespace QuickClip.Tests;

[Collection("WPF controls")]
public sealed class AcceptanceGalleryProjectionTests
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    [Fact]
    public void Favorite_completion_merges_only_committed_bit_into_current_indexed_identity()
    {
        var prior=new ClipDto("opaque","Prior","Old game","2026-11-30T00:00:00Z",3,10,false,false,["old"],null){IndexId=Guid.NewGuid()};
        var current=prior with{Title="Renamed",Game="New game",Tags=["new"],NewSeen=true,DurationSeconds=7,SizeBytes=99};
        var merged=Assert.IsType<ClipDto>(NativeWindow.MergeFavoriteProjection(prior,current,true));
        Assert.True(merged.Favorite);
        Assert.Equal(current,merged with{Favorite=false});
        Assert.Same(current.Tags,merged.Tags);
        Assert.Null(NativeWindow.MergeFavoriteProjection(prior,current with{IndexId=Guid.NewGuid()},true));
        Assert.Null(NativeWindow.MergeFavoriteProjection(prior,current with{Id="different"},true));
    }

    [Fact]
    public Task Delayed_skeleton_publishes_once_and_respects_cancellation_and_generation()=>NativeOverlayTests.Sta(async()=>{
        var window=new NativeWindow();
        void Field(string name,object value)=>typeof(NativeWindow).GetField(name,Private)!.SetValue(window,value);
        void Call(string name,params object[] args)=>typeof(NativeWindow).GetMethod(name,Private)!.Invoke(window,args);
        Task Reveal(int generation,CancellationToken token)=>(Task)typeof(NativeWindow).GetMethod("RevealGalleryLoadingAsync",Private)!.Invoke(window,[generation,token])!;
        try
        {
            var gallery=(ListBox)window.FindName("GalleryList");var actions=(Panel)window.FindName("GalleryActions");
            Field("libraryReady",true);Field("loading",false);Field("gallerySkeletonVisible",false);
            Field("clips",new[]{new ClipDto("fixture","Fixture","Game","2026-11-30T00:00:00Z",3,10,false,false,[],null)});
            Field("total",1);Call("BuildHeader");Call("BuildRows",false);
            Assert.Equal("1 clip",((TextBlock)typeof(NativeWindow).GetField("galleryCount",Private)!.GetValue(window)!).Text);
            var rows=gallery.ItemsSource;var buttons=actions.Children.Cast<UIElement>().ToArray();
            Field("queryGeneration",42);Field("loading",true);
            using(var canceled=new CancellationTokenSource())
            {
                var pending=Reveal(42,canceled.Token);canceled.Cancel();await pending;
            }
            Assert.Same(rows,gallery.ItemsSource);
            await Reveal(41,CancellationToken.None);Assert.Same(rows,gallery.ItemsSource);
            await Reveal(42,CancellationToken.None);Assert.Same(rows,gallery.ItemsSource);
            Field("clips",Array.Empty<ClipDto>());
            await Reveal(42,CancellationToken.None);Assert.NotSame(rows,gallery.ItemsSource);
            var skeleton=gallery.ItemsSource;Assert.Equal(buttons,actions.Children.Cast<UIElement>().ToArray());
            // A second query while an existing slow placeholder is mounted must
            // not churn the same skeleton or recreate the toolbar.
            Field("queryGeneration",43);
            await Reveal(43,CancellationToken.None);
            Assert.Same(skeleton,gallery.ItemsSource);
            Assert.Equal(buttons,actions.Children.Cast<UIElement>().ToArray());
        }
        finally{Call("DisposeWindow");}
    });
}
