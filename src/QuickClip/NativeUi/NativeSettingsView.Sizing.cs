using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;

namespace QuickClip.NativeUi;

internal sealed partial class NativeSettingsView
{
    private static readonly double[] SettingsTextSizes = [10,10.5,11,11.5,12,12.5,13,14,15,16,18,20,21,22,24];
    private static readonly double[] SettingsControlHeights = [26,28,30,32,36,40];
    private static readonly int[] SettingsSizingChoices = [90,100,110,115,125];
    internal static bool HasSizingText(double size)=>SettingsTextSizes.Contains(size);
    internal static bool HasSizingHeight(double size)=>SettingsControlHeights.Contains(size);
    internal static string SettingsTextKey(double size) => "NativeSettingsText" + size.ToString(CultureInfo.InvariantCulture);

    internal Action<InterfaceScale>? WorkspaceSizingChanged { get; set; }
    private void ApplySettingsSizing(InterfaceScale? requested)=>ApplySizingResources(Resources,requested);
    internal static void ApplySizingResources(ResourceDictionary resources,InterfaceScale? requested)
    {
        var value=(requested??new InterfaceScale(100,100)).Normalize();
        foreach(double size in SettingsTextSizes)resources[SettingsTextKey(size)]=size*value.Text/100d;
        foreach(double size in SettingsControlHeights)resources["NativeSettingsHeight"+size.ToString(CultureInfo.InvariantCulture)]=size*value.Controls/100d;
        resources["FontBody"]=13*value.Text/100d;
        resources["FontSmall"]=12*value.Text/100d;
        resources["FontTiny"]=11*value.Text/100d;
        resources["FontTitle"]=16*value.Text/100d;
        resources["FontSection"]=14*value.Text/100d;
        resources["NativeSettingsSwitchScale"]=new ScaleTransform(value.Controls/100d,value.Controls/100d);
    }

    private void BuildSettingsSizing(GroupUi group, AppSettings settings)
    {
        var host = new StackPanel();
        var heading=Text("Workspace text and controls","Fg1",14,FontWeights.SemiBold);
        host.Children.Add(heading);
        host.Children.Add(SubText("Fine-tune shared workspace text and ordinary controls independently of whole-window scale. Fixed player, timeline, window chrome and feedback geometry keep their own sizes."));
        var row=new WrapPanel{Margin=new Thickness(0,8,0,0)};
        host.Children.Add(row);
        ComboBox Picker(string label,string id)
        {
            var field=new StackPanel{Margin=new Thickness(0,0,12,6)};
            field.Children.Add(SubText(label));
            var picker=new ComboBox{MinWidth=112,ItemStringFormat="{0}%"};
            AutomationProperties.SetAutomationId(picker,id);AutomationProperties.SetName(picker,label);
            field.Children.Add(picker);row.Children.Add(field);
            return picker;
        }
        var combined=Picker("Together","SettingsScaleTogether");
        var text=Picker("Text size","SettingsTextScale");
        var controls=Picker("Control size","SettingsControlScale");
        var reset=ActionButton("Reset sizes","SettingsScaleReset");
        reset.VerticalAlignment=VerticalAlignment.Bottom;reset.Margin=new Thickness(0,0,0,6);row.Children.Add(reset);
        var state=SubText("");
        AutomationProperties.SetAutomationId(state,"SettingsSizingSummary");host.Children.Add(state);
        bool updating=false;
        InterfaceScale Read()=>(settings.NativeSettingsScale??new InterfaceScale(100,100)).Normalize();
        void Sync()
        {
            updating=true;
            try
            {
                var value=Read();
                foreach(var picker in new[]{combined,text,controls})
                    picker.ItemsSource=SettingsSizingChoices.Append(value.Text).Append(value.Controls).Distinct().Order().ToArray();
                text.SelectedItem=value.Text;controls.SelectedItem=value.Controls;
                combined.SelectedItem=value.Text==value.Controls?(object)value.Text:null;
                state.Text=value.Text==value.Controls?$"Text and controls: {value.Text}%":$"Mixed sizes: text {value.Text}%, controls {value.Controls}%";
                reset.IsEnabled=value!=new InterfaceScale(100,100);
                ApplySettingsSizing(value);
            }
            finally{updating=false;}
        }
        void Save(InterfaceScale value)
        {
            if(updating)return;
            bool accepted=NativeSettingCommit.Change(()=>settings.NativeSettingsScale,v=>settings.NativeSettingsScale=v,value,
                valid:v=>v==v.Normalize());
            Sync();
            if(accepted)WorkspaceSizingChanged?.Invoke(Read());
            Report("Workspace sizing",accepted);
        }
        combined.SelectionChanged+=(_,_)=>{if(!updating&&combined.SelectedItem is int v)Save(new(v,v));};
        text.SelectionChanged+=(_,_)=>{if(!updating&&text.SelectedItem is int v)Save(Read() with{Text=v});};
        controls.SelectionChanged+=(_,_)=>{if(!updating&&controls.SelectedItem is int v)Save(Read() with{Controls=v});};
        reset.Click+=(_,_)=>Save(new(100,100));
        Sync();
        AddRow(group,host,"Workspace text and control size","Independent scale density combined reset",visual:true);
    }
}