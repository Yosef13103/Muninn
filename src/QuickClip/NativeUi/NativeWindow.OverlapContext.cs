using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickClip.Library;
using QuickClip.Recording;
using QuickClip.Web;

namespace QuickClip.NativeUi;

/// <summary>Persistent Gallery combine context: the session-combined and same-moment notices, the
/// combined review, and the member-count and aspect badges. Reads only; every change goes through
/// the existing overlap dialog and Undo confirmation.</summary>
public partial class NativeWindow
{
    private const string CombinedNoticeKind="overlap-combined",OfferNoticeKind="overlap-offer";
    // Notices describe combinations published while this window has been open.
    private readonly DateTime combinedSinceUtc=DateTime.UtcNow;
    private readonly HashSet<Guid> dismissedCombined=[];
    private readonly HashSet<string> dismissedOffers=new(StringComparer.Ordinal);
    private readonly List<Action> combinedBadges=[];
    private LibraryIndex.CombinedSummary[] combinedSummaries=[];
    private ReplayOverlap.Group[] overlapOffers=[];
    private CancellationTokenSource? overlapContext;
    private string? offerSignature;
    private string noticeSignature="";

    private bool NoticesAllowed=>Search.Text.Length==0&&!favoritesOnly&&filter is "all" or "game" or "combined";

    private void CancelOverlapContext()=>overlapContext?.Cancel();

    // Automatic combination publishes directly to the index, so the cached
    // snapshot must be dropped before the ordinary publication refresh.
    private void OnAutomaticCombination(string path)
    {
        session.Library.Invalidate();OnPublished();
    }

    private void QueueOverlapContext()
    {
        if(closed||!IsGallery||!libraryReady||!IsLoaded||!PersonalLibrary.Enabled)return;
        _=RefreshOverlapContextAsync();
    }

    internal async Task RefreshOverlapContextAsync()
    {
        if(closed)return;
        if(overlapReviewActive){overlapContextDeferred=true;return;}
        CancelOverlapContext();
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);overlapContext=cancel;
        try
        {
            var summaries=await session.CombinedSummariesAsync(cancel.Token);
            if(closed||cancel.IsCancellationRequested||overlapReviewActive||!ReferenceEquals(overlapContext,cancel))return;
            combinedSummaries=summaries;
            foreach(var update in combinedBadges.ToArray())update();
            // Offers describe one exact library, not one filtered view. A content
            // change retires them before the next read-only search; searching,
            // sorting and paging reuse them.
            string signature=summary.Total+"|"+summary.Combined+"|"+summary.IndexedBytes+"|"+
                string.Join(",",summaries.Select(s=>s.ResultId));
            if(signature!=offerSignature)
            {
                // Preserve the last verified offers until their replacement arrives.
                if(summary.Total<2){overlapOffers=[];offerSignature=signature;ApplyOverlapNotices();return;}
                if(libraryMutation||session.MutationActive)return;
                var review=await session.ReviewOverlapsAsync(null,cancel.Token);
                if(closed||cancel.IsCancellationRequested||overlapReviewActive||!ReferenceEquals(overlapContext,cancel))return;
                // Only a real repeated range is "the same moment".
                overlapOffers=review.Groups.Where(g=>NativeOverlapModel.RepeatedUs(g.Clips)>0).ToArray();
                offerSignature=signature;
            }
            ApplyOverlapNotices();
        }
        catch(OperationCanceledException){}
        catch(ObjectDisposedException)when(closed){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Combine context unavailable",ex);}
        finally{if(ReferenceEquals(overlapContext,cancel))overlapContext=null;}
    }

    private LibraryIndex.CombinedSummary? SessionCombination()=>combinedSummaries
        .FirstOrDefault(s=>s.PublishedUtc>=combinedSinceUtc&&!dismissedCombined.Contains(s.ResultId));

    private ReplayOverlap.Group[] OffersFor(ClipDto[] day)
    {
        var ids=day.Select(c=>c.IndexId).OfType<Guid>().ToHashSet();
        return overlapOffers.Where(g=>!dismissedOffers.Contains(NativeOverlapModel.Key(g))&&
            g.Clips.Any(c=>c.Row.Details.IndexId is Guid id&&ids.Contains(id))).ToArray();
    }

    private string NoticeSignature()
    {
        if(!NoticesAllowed)return "";
        var combined=SessionCombination();
        string top=combined==null?"":combined.ResultId+"|"+CombinedText(combined);
        return top+"|"+string.Join(";",clips.GroupBy(c=>LocalDate(c).Date).Select(day=>
        {
            var offers=OffersFor(day.ToArray());
            return offers.Length==0?"":day.Key.Ticks+"|"+NativeOverlapModel.Key(offers[0])+"|"+OfferText(offers[0],offers.Length-1);
        }));
    }

    private void ApplyOverlapNotices()
    {
        if(overlapReviewActive){overlapContextDeferred=true;return;}
        if(closed||!IsGallery||loading||NoticeSignature()==noticeSignature)return;
        BuildRowsCore(false,true);
    }

    private void NoteCombined(Guid result,string offerKey)
    {
        dismissedCombined.Remove(result);offerSignature=null;
        overlapOffers=overlapOffers.Where(g=>NativeOverlapModel.Key(g)!=offerKey).ToArray();
    }

    private void AddCombinedNoticeRow(List<NativeGalleryRow> rows,double width,int columns)
    {
        if(NoticesAllowed&&SessionCombination() is {} combined&&(filter!="game"||string.Equals(combined.Game,filterValue,StringComparison.OrdinalIgnoreCase)))
            rows.Add(new(this,CombinedNoticeKind,CombinedText(combined),combined.ResultId.ToString("N"),[],width,double.NaN,columns));
    }

    private void AddOverlapOfferRow(List<NativeGalleryRow> rows,ClipDto[] day,double width,int columns)
    {
        if(!NoticesAllowed)return;
        var offers=OffersFor(day);
        if(offers.Length==0)return;
        rows.Add(new(this,OfferNoticeKind,OfferText(offers[0],offers.Length-1),NativeOverlapModel.Key(offers[0]),[],width,double.NaN,columns));
    }

    private static string CombinedText(LibraryIndex.CombinedSummary combined)
    {
        string length=combined.Duration is double d?$" ({Time(d)})":"";
        return $"Clips combined. {combined.Members.Length} saves from {combined.Game} became 1 clip{length}. "+
            (combined.UndoAvailable?"Originals are kept for Undo.":combined.CleanupComplete?"Retained originals deleted.":combined.CleanupStarted?"Original cleanup started; Undo unavailable.":"Undo unavailable.");
    }

    private string OfferText(ReplayOverlap.Group group,int more)
    {
        // Prefer the title on the current card so a rename is reflected at once.
        var names=group.Clips.Take(2).Select(c=>"“"+(clips.FirstOrDefault(card=>card.IndexId==c.Row.Details.IndexId)?.Title??c.Title)+"”").ToArray();
        string who=group.Clips.Length==2?names[0]+" and "+names[1]:$"{names[0]}, {names[1]} and {group.Clips.Length-2} more";
        return $"{group.Clips.Length} clips contain the same moment. {who} repeat {NativeOverlapModel.Seconds(NativeOverlapModel.RepeatedUs(group.Clips))} of one recording."+
            (more>0?$" {more} more group{(more==1?"":"s")} found.":"");
    }

    private FrameworkElement? RenderOverlapNotice(NativeGalleryRow row)
    {
        if(row.Kind==CombinedNoticeKind)
        {
            if(combinedSummaries.FirstOrDefault(s=>s.ResultId.ToString("N")==row.Meta) is not {} combined)return new Border();
            var actions=H();
            actions.Children.Add(Btn("Review",async()=>await ReviewCombinedAsync(combined.ResultId),null,"StandardButton",28,"ReviewCombinedNotice"));
            if(combined.UndoAvailable)Append(actions,Btn("Undo",async()=>await UndoCombinedResultAsync(combined.ResultId),null,"GhostButton",28,"UndoCombinedNotice"),6);
            Append(actions,Dismiss("DismissCombinedNotice",()=>{dismissedCombined.Add(combined.ResultId);ApplyOverlapNotices();}),4);
            return NoticeBanner("OverlapCombinedNotice","sparkle",false,row.Label,actions);
        }
        if(row.Kind==OfferNoticeKind)
        {
            var actions=H();
            actions.Children.Add(Btn("Review and combine",async()=>{preferredOverlapKey=row.Meta;await FindOverlapsAsync(null);},null,"StandardButton",28,"ReviewOverlapNotice"));
            Append(actions,Dismiss("DismissOverlapNotice",()=>{dismissedOffers.Add(row.Meta);ApplyOverlapNotices();Notify("Kept the clips separate. Find overlapping clips still lists them.");}),4);
            return NoticeBanner("OverlapOfferNotice","layers",true,row.Label,actions);
        }
        return null;
        Button Dismiss(string id,Action action){var b=IconBtn("x",action,"Dismiss",28,28);Auto(b,id,"Dismiss");return b;}
    }

    // Canonical .banner: icon tile, bold lead sentence, actions at the end.
    private FrameworkElement NoticeBanner(string id,string icon,bool warning,string text,StackPanel actions)
    {
        var banner=Surface("Raised",12);banner.Padding=new Thickness(14,10,12,10);banner.Margin=new Thickness(0,2,0,10);
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var tile=new Border{Width=32,Height=32,CornerRadius=new CornerRadius(9),VerticalAlignment=VerticalAlignment.Center};
        if(warning)tile.Background=ThemeColor("Warn",0x29);else Res(tile,Border.BackgroundProperty,"AccentTint");
        var glyph=Glyph(icon,16,warning?"Warn":"AccentFg");glyph.HorizontalAlignment=HorizontalAlignment.Center;glyph.VerticalAlignment=VerticalAlignment.Center;
        tile.Child=glyph;grid.Children.Add(tile);
        int split=text.IndexOf(". ",StringComparison.Ordinal)+1;
        var message=T("",13,"Fg2");message.TextWrapping=TextWrapping.Wrap;message.TextTrimming=TextTrimming.CharacterEllipsis;message.LineHeight=18;message.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;message.Height=36;message.VerticalAlignment=VerticalAlignment.Center;message.ToolTip=text;message.Margin=new Thickness(12,0,12,0);
        if(split>0)
        {
            var lead=new Run(text[..split]){FontWeight=FontWeights.SemiBold};lead.SetResourceReference(TextElement.ForegroundProperty,"Fg1");
            message.Inlines.Add(lead);message.Inlines.Add(new Run(text[split..]));
        }
        else message.Text=text;
        Auto(message,id+"Text",text);Grid.SetColumn(message,1);grid.Children.Add(message);
        Grid.SetColumn(actions,2);grid.Children.Add(actions);
        banner.Child=grid;Auto(banner,id,text);
        return banner;
    }

    private async Task UndoCombinedResultAsync(Guid resultId)
    {
        if(!RecoveryAvailable)return;
        try
        {
            var clip=await session.CombinedCardAsync(resultId,lifetime.Token);
            if(clip==null){Notify("This combination is no longer active.");await RefreshOverlapContextAsync();return;}
            await UndoCombinedAsync(clip);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Combined notice Undo unavailable",ex);Notify("Undo is unavailable. Refresh the library and try again.");}
    }

    /// <summary>What the published combination actually contains, with the same Undo path as its card.</summary>
    private async Task ReviewCombinedAsync(Guid resultId)
    {
        if(!RecoveryAvailable)return;
        try
        {
            var summaries=await session.CombinedSummariesAsync(lifetime.Token);
            var combined=summaries.FirstOrDefault(s=>s.ResultId==resultId);
            var clip=combined==null?null:await session.CombinedCardAsync(resultId,lifetime.Token);
            if(combined==null||clip==null){Notify("This combination is no longer active.");await RefreshOverlapContextAsync();return;}
            string choice="";
            using var artwork=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            try
            {
                await ShowInWindowOverlayAsync("Combined clip",560,overlay=>{
                    overlay.AllowOutsideDismiss=()=>true;
                    var header=new StackPanel{Margin=new Thickness(0,0,0,12)};overlay.FixedHeader=header;
                    header.Children.Add(T("Combined clip",18,"Fg1",true));
                    var proof=T("Published after the packet check passed. "+(combined.UndoAvailable?"Originals are kept for Undo.":combined.CleanupComplete?"Retained originals were deleted.":combined.CleanupStarted?"Cleanup started. Undo is unavailable.":"Undo is unavailable."),13,"Fg2");
                    proof.TextWrapping=TextWrapping.Wrap;proof.Margin=new Thickness(0,4,0,0);Auto(proof,"CombinedVerification",proof.Text);header.Children.Add(proof);
                    var body=new StackPanel();
                    var result=new DockPanel();var art=OverlapThumbnail(clip,artwork.Token,96,54);DockPanel.SetDock(art,Dock.Left);result.Children.Add(art);
                    var facts=new StackPanel{Margin=new Thickness(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};result.Children.Add(facts);
                    facts.Children.Add(T(clip.Title,13,"Fg1",true));
                    var detail=T($"{Time(combined.Duration)} · {ClipSize(clip)} · {combined.Members.Length} originals",12,"Fg3");
                    Auto(detail,"CombinedFacts",detail.Text);facts.Children.Add(detail);body.Children.Add(result);
                    var members=Surface("Sunken",12);members.Padding=new Thickness(12,8,12,8);members.Margin=new Thickness(0,12,0,0);
                    var list=new StackPanel();Auto(list,"CombinedOriginals","Original recording history");members.Child=list;
                    foreach(var member in combined.Members)
                    {
                        string when=member.CapturedAt==default?"time unknown":member.CapturedAt.ToLocalTime().ToString("T");
                        var line=new DockPanel{Margin=new Thickness(0,4,0,4)};
                        var length=T(Time(member.Duration),12,"Fg2");DockPanel.SetDock(length,Dock.Right);line.Children.Add(length);
                        var name=T(member.Title+" · "+when,12,"Fg1");name.ToolTip=member.Title;line.Children.Add(name);list.Children.Add(line);
                    }
                    body.Children.Add(members);
                    var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};
                    void Choose(string value){choice=value;overlay.Complete();}
                    if(combined.UndoAvailable)actions.Children.Add(Btn("Undo combination",()=>Choose("undo"),"undo","GhostButton",32,"UndoCombinedReview"));
                    if(combined.CleanupSupported&&!combined.CleanupComplete)Append(actions,Btn("Delete retained originals",()=>Choose("purge"),null,"GhostButton",32,"PurgeCombinedOriginals"),8);
                    Append(actions,Btn("Open combined clip",()=>Choose("open"),"play","StandardButton",32,"OpenCombinedReview"),8);
                    var done=Btn("Done",()=>overlay.RequestDismiss(false),null,"PrimaryButton",32,"CloseCombinedReview");Append(actions,done,8);
                    overlay.FixedActions=actions;overlay.InitialFocus=done;return body;
                });
            }
            finally{artwork.Cancel();}
            if(choice=="undo")await UndoCombinedAsync(clip);
            else if(choice=="purge")await DeleteCombinedOriginalsAsync(resultId);
            else if(choice=="open"&&!closed)await OpenClipAsync(clip,"Watch");
        }
        catch(OperationCanceledException){}
        catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Combined review unavailable",ex);Notify("Combined clip details are unavailable.");}
    }

    private static Border GalleryBadge()
    {
        var badge=new Border{Background=B("#C70A0A0C"),CornerRadius=new CornerRadius(6),Height=18,Padding=new Thickness(6,0,6,0),IsHitTestVisible=false};
        badge.Child=new TextBlock{Foreground=Brushes.White,FontSize=11,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
        return badge;
    }

    /// <summary>"N combined" once the published membership is read; plain "Combined" until then.</summary>
    private Border CombinedBadge(ClipDto clip)
    {
        var badge=GalleryBadge();var label=(TextBlock)badge.Child;badge.Child=null;
        var row=H();var glyph=new VIcon("layers",12){Ink=Brushes.White};row.Children.Add(glyph);Append(row,label,4);badge.Child=row;
        void Update()
        {
            int count=combinedSummaries.FirstOrDefault(s=>s.ResultId==clip.IndexId)?.Members.Length??0;
            label.Text=count>1?$"{count} combined":"Combined";
            Auto(badge,"CombinedBadge"+clip.Id,label.Text);Auto(label,"CombinedBadgeText"+clip.Id,label.Text);
        }
        Update();
        Action update=Update;
        badge.Loaded+=(_,_)=>{if(!combinedBadges.Contains(update))combinedBadges.Add(update);Update();};
        badge.Unloaded+=(_,_)=>combinedBadges.Remove(update);
        return badge;
    }

    /// <summary>Hidden until a decoded frame proves a non-16:9 shape. Previews are scaled
    /// proportionally from the clip itself; no shape is assumed from settings or names.</summary>
    private static void ShowAspect(Border badge,ClipDto clip,BitmapSource frame)
    {
        var text=NativeOverlapModel.AspectLabel(frame.PixelWidth,frame.PixelHeight);
        badge.Visibility=text==null?Visibility.Collapsed:Visibility.Visible;
        ((TextBlock)badge.Child).Text=text??"";
        if(text!=null)Auto(badge,"AspectBadge"+clip.Id,"Aspect ratio "+text);
    }
}
