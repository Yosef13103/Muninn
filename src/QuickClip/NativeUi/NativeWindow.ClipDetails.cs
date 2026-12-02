using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using QuickClip.Gallery;
using QuickClip.Web;

namespace QuickClip.NativeUi;

public partial class NativeWindow
{
    // Keep the existing metadata fields and optimistic revision contract. The
    // owner-approved V2.1 reference can change presentation without changing this transaction.
    internal Task<bool?> ShowClipDetailsOverlayAsync(WebAnnotation current,Func<double> bookmarkTime,Func<WebAnnotation,Task> persist)
        =>ShowInWindowOverlayAsync("Clip details",560,overlay=>{
            var root=new DockPanel{LastChildFill=true};
            var footer=new StackPanel{Margin=new Thickness(0,12,0,0)};
            DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            var feedback=T("",12,"Err");feedback.TextWrapping=TextWrapping.Wrap;Auto(feedback,"AnnotationFeedback","Metadata feedback");footer.Children.Add(feedback);
            var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,6,0,0)};
            footer.Children.Add(actions);
            var cancel=Btn("Cancel",()=>overlay.RequestDismiss(false),null,"StandardButton",32,"CancelAnnotations");actions.Children.Add(cancel);
            var body=new StackPanel();
            root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});
            TextBox Field(string name,string value,int max)
            {
                var label=T(name,12,"Fg2",true);label.Margin=new Thickness(0,10,0,4);body.Children.Add(label);
                var input=new TextBox{Text=value,MaxLength=max,MinHeight=32,VerticalContentAlignment=VerticalAlignment.Center};Auto(input,"Annotation"+name,name);body.Children.Add(input);return input;
            }
            body.Children.Add(T("Clip details",18,"Fg1",true));
            var help=T("Change the library title, game, tags and bookmarks. The recorded media and its identity stay unchanged.",13,"Fg2");help.TextWrapping=TextWrapping.Wrap;body.Children.Add(help);
            var title=Field("Title",current.Title??"",256);var game=Field("Game",current.Game,256);
            var originalTags=string.Join("\n",current.Tags);
            var tags=Field("Tags",originalTags,4096);tags.AcceptsReturn=true;tags.Height=86;tags.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            body.Children.Add(T("One tag per line.",11,"Fg3"));
            var favorite=new CheckBox{Content="Favorite",IsChecked=current.Favorite,Margin=new Thickness(0,10,0,10)};favorite.SetResourceReference(Control.ForegroundProperty,"Fg1");Auto(favorite,"AnnotationFavorite","Favorite");body.Children.Add(favorite);
            body.Children.Add(T("Bookmarks (seconds and label)",13,"Fg1",true));
            var rows=new StackPanel();body.Children.Add(rows);
            var entries=new List<(string? Id,TextBox Seconds,TextBox Label,Grid Row)>();
            Button? add=null;
            void UpdateAdd(){if(add!=null)add.IsEnabled=entries.Count<ClipDetails.MaxBookmarks;}
            void AddMark(WebBookmark mark)
            {
                if(entries.Count>=ClipDetails.MaxBookmarks)return;
                var row=new Grid{Margin=new Thickness(0,4,0,0)};
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(96)});
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                // Round-trip formatting avoids changing the time of an untouched bookmark.
                var seconds=new TextBox{Text=mark.Seconds.ToString("R",CultureInfo.InvariantCulture),Margin=new Thickness(0,0,6,0)};
                seconds.SetResourceReference(StyleProperty,"MuninnInspectorNumber");Auto(seconds,"BookmarkTime","Bookmark seconds");
                var label=new TextBox{Text=mark.Label,MaxLength=ClipBookmark.MaxLabelLength};Auto(label,"BookmarkLabel","Bookmark label");
                row.Children.Add(seconds);Grid.SetColumn(label,1);row.Children.Add(label);
                var remove=Btn("Remove",()=>{entries.RemoveAll(x=>ReferenceEquals(x.Row,row));rows.Children.Remove(row);UpdateAdd();},null,"GhostButton",28,"RemoveBookmark");
                Grid.SetColumn(remove,2);row.Children.Add(remove);entries.Add((mark.Id,seconds,label,row));rows.Children.Add(row);UpdateAdd();
            }
            foreach(var mark in current.Bookmarks)AddMark(mark);
            add=Btn("Add bookmark",()=>AddMark(new WebBookmark(null,bookmarkTime(),"Bookmark")),"plus","GhostButton",30,"AddBookmark");body.Children.Add(add);UpdateAdd();
            overlay.InitialFocus=title;
            overlay.AllowOutsideDismiss=()=>title.Text==(current.Title??"")&&game.Text==current.Game&&tags.Text==originalTags&&
                favorite.IsChecked==current.Favorite&&entries.Count==current.Bookmarks.Length&&entries.Select((x,i)=>x.Id==current.Bookmarks[i].Id&&
                    x.Seconds.Text==current.Bookmarks[i].Seconds.ToString("R",CultureInfo.InvariantCulture)&&x.Label.Text==current.Bookmarks[i].Label).All(x=>x);
            Button? save=null;
            save=Btn("Save details",async()=>{
                if(overlay.Busy)return;
                var marks=new List<WebBookmark>();
                foreach(var x in entries)
                {
                    if(!double.TryParse(x.Seconds.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double seconds)||!double.IsFinite(seconds)||seconds<0)
                    {feedback.Text="Enter valid bookmark times.";return;}
                    marks.Add(new(x.Id,seconds,x.Label.Text));
                }
                var request=current with{Title=title.Text,Game=game.Text,Favorite=favorite.IsChecked==true,
                    Tags=tags.Text.Split(['\r','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries),Bookmarks=marks.ToArray()};
                overlay.Busy=true;save!.IsEnabled=cancel.IsEnabled=body.IsEnabled=false;feedback.Text="";
                try{await persist(request);overlay.Complete();}
                catch(OperationCanceledException){}
                catch(Exception ex){Log.Failure(DiagnosticCategory.Library,"Native annotation edit rejected",ex);feedback.Text="Invalid or conflicting details. Recheck the fields; close and reload if the clip changed.";}
                finally{overlay.Busy=false;save.IsEnabled=cancel.IsEnabled=body.IsEnabled=true;}
            },null,"PrimaryButton",32,"SaveAnnotations");save.Margin=new Thickness(8,0,0,0);actions.Children.Add(save);
            return root;
        },contentOwnsScroll:true);
}
