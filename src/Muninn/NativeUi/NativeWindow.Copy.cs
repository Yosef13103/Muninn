using Muninn.Media;

namespace Muninn.NativeUi;

public partial class NativeWindow
{
    private bool copyAdmission;
    private async Task CopyGalleryClipsAsync(string[] ids)
    {
        if(closed||!IsGallery||!libraryReady||libraryMutation||session.MutationActive||loading||transition||modalDepth>0)return;
        if(NativePreviewGate.Protected){Notify("External copies are unavailable in this contained preview.");return;}
        if(ids.Length is <1 or >32){Notify("Select 1–32 clips to copy.");return;}
        if(copyAdmission)return;copyAdmission=true;
        int generation=queryGeneration;
        try
        {
            await DrainGalleryHoverAsync();
            if(closed||!IsGallery||generation!=queryGeneration)return;
            var picker=new Microsoft.Win32.OpenFolderDialog{Title=$"Copy {ids.Length} clip(s) to a folder"};
            bool accepted;modalDepth++;
            try{accepted=picker.ShowDialog(this)==true;}
            finally{modalDepth--;}
            if(!accepted)return;
            string folder=picker.FolderName;var token=lifetime.Token;
            var result=await Task.Run(()=>session.CopyClipsToFolderAsync(ids,folder,token),token);
            // Queued jobs own their clips now. Per-clip rejections are not attributed, so any rejection keeps the selection.
            if(!closed&&IsGallery&&generation==queryGeneration&&result.Queued.Length>0)SettleBulkSelection(ids,result.Errors.Length==0?null:ids);
            if(!closed)Notify($"{result.Queued.Length} copy job(s) queued. Follow progress and cancel in Jobs."+
                (result.Errors.Length>0?$" {result.Errors.Length} not queued: {result.Errors[0]}":""));
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Copy to folder unavailable",ex);if(!closed)Notify("Copy unavailable. Choose a safe local folder outside the library.");}
        finally{copyAdmission=false;if(!closed&&IsGallery)BuildHeader();}
    }
}
