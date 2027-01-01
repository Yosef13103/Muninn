using System.IO;
using Muninn.Media;
using Muninn.Web;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private EditSelection? preparedSound,pendingSound;
    private static bool SameSoundPreview(EditSelection? a,EditSelection? b)
    {
        if(a?.HasSounds!=true||b?.HasSounds!=true)return false;
        if(a.Sounds==null&&b.Sounds==null)return a.Sound?.SamePlacement(b.Sound)==true;
        return a.Sounds!=null&&b.Sounds!=null&&a.ExternalSounds.SequenceEqual(b.ExternalSounds);
    }
    private MediaStaging? preparedSoundStage;
    private CancellationTokenSource? soundPreparation;
    private Task? soundPreviewTask;

    private bool pickingSound;
    internal Func<string[]> SoundPicker { get; set; } = ShowSoundPicker;
    private static string[] ShowSoundPicker()
    {
        var dialog=new Microsoft.Win32.OpenFileDialog
        {
            Title=UiText.Get("editor.audio.picker"),
            Filter="Audio and video files|*.wav;*.flac;*.mp3;*.ogg;*.opus;*.m4a;*.aac;*.mp4;*.mkv;*.mov;*.webm|Audio files|*.wav;*.flac;*.mp3;*.ogg;*.opus;*.m4a;*.aac|Video files (first audio stream)|*.mp4;*.mkv;*.mov;*.webm",
            CheckFileExists=true,Multiselect=true
        };
        return dialog.ShowDialog()==true?dialog.FileNames:[];
    }

    // Shell extensions can block inside the native dialog. Keep the editor dispatcher
    // independent and discard results if the original editor session has gone away.
    internal static Task<string[]> PickSoundsAsync(Func<string[]> pick)
    {
        var result=new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try { result.SetResult(pick()); }
            catch(Exception ex) { result.SetException(ex); }
        }) { IsBackground=true,Name="Muninn audio picker" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    private async Task RequestAddedSoundAsync(string[]? dropped=null,double? dropAt=null)
    {
        if(closed||transition||modalDepth>0||mode=="Watch"||edit is not {} view||activeClip is not {} clip||info==null||mediaLife==null)return;
        if(info.Duration>EditorSound.MaxDuration)
        {Notify("Added sound requires a clip up to one hour.");return;}
        var token=mediaLife.Token;double duration=info.Duration,at=dropAt??CurrentEditorPosition;
        if(dropped==null)
        {
            if(pickingSound){Notify(UiText.Get("editor.audio.waiting"));return;}
            pickingSound=true;
            try
            {
                if(PlayingIntent)RunCommand(PlaybackAction.Pause);
                dropped=await PickSoundsAsync(SoundPicker);
            }
            catch(Exception ex)
            {
                Log.Failure(DiagnosticCategory.Editor,"Audio picker failed",ex);
                if(CurrentMedia(token))Notify(UiText.Get("editor.audio.picker.failed"));
                return;
            }
            finally { pickingSound=false; }
            if(dropped.Length==0||!CurrentMedia(token)||closingPending||transition||modalDepth>0||mode=="Watch"||
                !ReferenceEquals(edit,view)||activeClip?.Id!=clip.Id)return;
        }
        else if(!view.CanDropSounds(dropped))return;
        transition=true;
        try
        {
            var library=MediaLibrary;
            var (source,_)=await Task.Run(()=>library.ResolveEditAsync(clip.Id,token),token);
            if(Muninn.Recording.SharedReplayManifest.IsManifest(source.Path))
            {Notify("Export this shared replay as an ordinary video before adding sound.");return;}
            token.ThrowIfCancellationRequested();
            var paths=dropped;
            view.IsEnabled=false;
            if(paths.Length+view.Selection.ExternalSounds.Count>EditorSound.MaxCount)
                throw new ExportException("Keep at most eight added sounds.");
            var sounds=new List<EditorSound>();
            foreach(string path in paths)
            {
                var sound=await Task.Run(()=>EditorSound.ImportAsync(path,dropAt.HasValue?at:at>=duration-.05?0:at,duration,token),token);
                if(sound.Source.Stamp.Identity==source.Stamp.Identity)throw new ExportException("Choose a separate audio file.");
                sounds.Add(sound);
            }
            token.ThrowIfCancellationRequested();
            if(!closed && ReferenceEquals(edit,view) && activeClip?.Id==clip.Id && view.AddSounds(sounds))
            {
                if (mode == "Advanced")
                {
                    watch?.ShowInspector();
                    view.RevealImportedSound(view.Selection.ExternalSounds.Count - sounds.Count);
                }
                Notify(UiText.Get("editor.audio.added"));
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Editor,"Added sound import failed",ex);Notify(ex is ExportException?ex.Message:"The selected audio could not be opened.");}
        finally{if(ReferenceEquals(edit,view))view.IsEnabled=true;transition=false;}
    }

    private async Task RequestReplaceWithSoundGuardAsync()
    {
        if(edit?.Selection.HasSounds==true){Notify("Use Export as new clip with added sound.");return;}
        await QueueReplaceAsync();
    }

    // One completed scratch file and one cancellable render at a time.
    // Keep a completed file across mode switches, never across media teardown.
    private void ReleaseUnusedSound(EditSelection? current)
    {
        if(preparedSoundStage!=null&&!SameSoundPreview(preparedSound,current)&&player?.NativeSoundPath==null)
        {
            preparedSoundStage.Dispose();preparedSoundStage=null;preparedSound=null;
        }
    }
    private void CancelSoundPreparation()
    {
        var old=soundPreparation;soundPreparation=null;pendingSound=null;
        old?.Cancel(); // the render owns and disposes its token source
    }
    private void ApplySoundAwarePreview(EditSelection? selection)
    {
        var desired=selection?.HasSounds==true?selection:null;
        if(desired!=null&&SameSoundPreview(desired,preparedSound)&&preparedSoundStage!=null)
        {
            CancelSoundPreparation();
            player!.ApplyEdit(activeClip!.Id,selection,constrainRanges:false,preparedSoundPath:preparedSoundStage.Path);
            edit?.SetSoundPreviewStatus("Added sound preview ready.");
            return;
        }
        // Detach the old external demuxer before disposing its staged file.
        player!.ApplyEdit(activeClip!.Id,desired!=null?selection! with{Sound=null,Sounds=null}:selection,constrainRanges:false);
        // A solo mix or placement change may not equal the persisted selection.
        // Release any detached incompatible scratch before reserving the next one.
        ReleaseUnusedSound(desired??edit?.Selection);
        if(desired==null)
        {
            CancelSoundPreparation();
            edit?.SetSoundPreviewStatus(!edit.Selection.HasSounds?"":
                selection==null?"Added sound saved; enable edited preview to hear it.":
                edit.Selection.ExternalSounds.All(s=>s.Muted)?"Added sounds muted; solo a sound to audition it.":
                "Added sound saved; clear solo to hear it.");
            return;
        }
        if(SameSoundPreview(desired,pendingSound))return;
        var previous=soundPreviewTask;CancelSoundPreparation();
        var cancellation=CancellationTokenSource.CreateLinkedTokenSource(mediaLife!.Token);
        soundPreparation=cancellation;pendingSound=desired;
        edit?.SetSoundPreviewStatus("Preparing added sound preview…");
        Notify("Preparing added sound preview…");
        soundPreviewTask=PrepareSoundAsync(previous,desired,edit!,player,activeClip.Id,info!.Duration,cancellation);
    }
    private async Task PrepareSoundAsync(Task? previous,EditSelection sound,NativeEditView view,PlaybackController controller,string clipId,double duration,CancellationTokenSource cancellation)
    {
        var token=cancellation.Token;MediaStaging? stage=null;
        try
        {
            if(previous!=null)await previous;
            // Debounce fast edits; never run a second encoder while the cancelled one drains.
            await Task.Delay(120,token);
            token.ThrowIfCancellationRequested();
            stage=await EditorSound.PreparePreviewAsync(sound,duration,AppProfile.TempDirectory,token);
            token.ThrowIfCancellationRequested();
            if(closed||!ReferenceEquals(edit,view)||!ReferenceEquals(player,controller)||activeClip?.Id!=clipId||
                mode=="Watch"||!previewEdits||!SameSoundPreview(sound,view.PreviewSelection))return;
            if(controller.NativeSoundPath!=null)throw new ExportException("The previous added sound is still attached. Reopen the clip.");
            preparedSoundStage?.Dispose();preparedSoundStage=stage;stage=null;preparedSound=sound;
            ApplyEditPreview();
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex)
        {
            Log.Failure(DiagnosticCategory.Editor,"Added sound preview failed",ex);
            if(!token.IsCancellationRequested&&ReferenceEquals(edit,view)&&ReferenceEquals(player,controller)&&activeClip?.Id==clipId)
            {
                previewEdits=false;view.ClearPreview();ApplyEditPreview();
                view.SetSoundPreviewStatus("Added sound preview unavailable. Re-select or remove the source.");
                Notify("Added sound preview unavailable. The edit draft is retained.");
            }
        }
        finally
        {
            stage?.Dispose();
            if(ReferenceEquals(soundPreparation,cancellation)){soundPreparation=null;pendingSound=null;}
            cancellation.Dispose();
        }
    }
}
