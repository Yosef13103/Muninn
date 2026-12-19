using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Muninn.NativeUi;

namespace Muninn.Tests;

[Collection("WPF controls")]
public sealed class NativeManualRemuxResponsivenessTests
{
    [Fact]
    public Task Background_batch_allows_navigation_and_prevents_duplicate_batches()=>NativeOverlayTests.Sta(async()=>
    {
        const BindingFlags privateInstance=BindingFlags.Instance|BindingFlags.NonPublic;
        var window=new NativeWindow();
        var type=typeof(NativeWindow);
        var session=(NativeLibrarySession)type.GetField("session",privateInstance)!.GetValue(window)!;
        var navigate=type.GetMethod("Navigate",privateInstance)!;
        var root=(Grid)window.FindName("Root");
        int baseChildren=root.Children.Count;
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        type.GetField("libraryReady",privateInstance)!.SetValue(window,true);
        Task? batch=null;
        try
        {
            batch=window.RunManualRemuxAsync(async token=>
            {
                started.SetResult();
                await release.Task.WaitAsync(token);
            });
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(session.MutationActive);
            Assert.Equal(baseChildren,root.Children.Count);
            bool duplicateStarted=false;
            await window.RunManualRemuxAsync(_=>{duplicateStarted=true;return Task.CompletedTask;});
            Assert.False(duplicateStarted);
            navigate.Invoke(window,["Editor"]);
            Assert.Equal("Editor",type.GetField("page",privateInstance)!.GetValue(window));
            Assert.False(batch.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            if(batch!=null)await batch.WaitAsync(TimeSpan.FromSeconds(5));
            type.GetMethod("DisposeWindow",privateInstance)!.Invoke(window,null);
        }
    });

    [Fact]
    public Task Remux_prompt_expires_on_selection_gallery_or_modal_change()=>NativeOverlayTests.Sta(()=>
    {
        const BindingFlags p=BindingFlags.Instance|BindingFlags.NonPublic;
        var window=new NativeWindow();
        var type=typeof(NativeWindow);
        type.GetField("libraryReady",p)!.SetValue(window,true);
        type.GetField("loading",p)!.SetValue(window,false);
        int generation=(int)type.GetField("queryGeneration",p)!.GetValue(window)!;
        long revision=(long)type.GetField("overlayFocusRevision",p)!.GetValue(window)!;
        try
        {
            Assert.True(window.RemuxPromptStillCurrent(generation,revision,false,[]));
            Assert.False(window.RemuxPromptStillCurrent(generation,revision,false,["old-selection"]));
            Assert.False(window.RemuxPromptStillCurrent(generation,revision,true,[]));
            Assert.False(window.RemuxPromptStillCurrent(generation+1,revision,false,[]));
            Assert.False(window.RemuxPromptStillCurrent(generation,revision+1,false,[]));
            type.GetField("libraryMutation",p)!.SetValue(window,true);
            Assert.False(window.RemuxPromptStillCurrent(generation,revision,false,[]));
        }
        finally
        {
            type.GetMethod("DisposeWindow",p)!.Invoke(window,null);
        }
        return Task.CompletedTask;
    });
}
