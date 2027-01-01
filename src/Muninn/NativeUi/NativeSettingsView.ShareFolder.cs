using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Muninn.Media;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    private void BuildShareFolder(GroupUi group,AppSettings settings)
    {
        var panel=new StackPanel();
        panel.Children.Add(Text("Local shares folder","Fg1",null,RowTitleWeight(group)));
        const string help="New shares go directly into this folder. Previous files stay where they are. Prepared copies can expire after 24 hours.";
        panel.Children.Add(SubText(help));
        var path=SubText("");
        path.TextWrapping=TextWrapping.Wrap;
        panel.Children.Add(path);
        var actions=new WrapPanel { Margin=new Thickness(0,8,0,0) };
        var choose=ActionButton("Choose folder…","ChooseShareFolder");
        var reset=ActionButton("Use default","ResetShareFolder");
        actions.Children.Add(choose);actions.Children.Add(reset);panel.Children.Add(actions);
        var status=SubText("");panel.Children.Add(status);
        void Refresh()
        {
            path.Text=settings.ShareFolder??AppProfile.SharedDirectory;
            reset.IsEnabled=settings.ShareFolder!=null;
        }
        void Save(string? value)
        {
            if(!NativeSettingCommit.Change(()=>settings.ShareFolder,v=>settings.ShareFolder=v,value))
                status.Text="Could not save the shares folder. The previous location is unchanged.";
            else status.Text="";
            Refresh();
        }
        choose.Click+=(_,_)=>{
            if(NativePreviewGate.Protected || !NativeWindow.LiveRecorderAllowed)return;
            try
            {
                var picker=new OpenFolderDialog { Title="Choose a local shares folder" };
                if(Directory.Exists(path.Text))picker.InitialDirectory=path.Text;
                var owner=Window.GetWindow(this);
                if((owner==null?picker.ShowDialog():picker.ShowDialog(owner))==true)
                {
                    var next=ClipSharing.ValidateFolder(picker.FolderName,settings);
                    Save(string.Equals(next,AppProfile.SharedDirectory,StringComparison.OrdinalIgnoreCase)?null:next);
                }
            }
            catch(ExportException ex){status.Text=ex.Message;}
            catch(Exception){status.Text="Could not open that folder. Choose another local folder.";}
        };
        reset.Click+=(_,_)=>Save(null);
        Refresh();
        AddRow(group,panel,"Local shares folder",help);
    }
}
