using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Muninn.NativeUi;

// Small presentation helpers shared by the game folder, tag and montage project
// dialogs. Theme tokens only; no behavior or persistence lives here.
public partial class NativeWindow
{
    private static TextBlock OrganizationHint(string text,double size=12,string ink="Fg2")
    {
        var hint=T(text,size,ink);hint.TextWrapping=TextWrapping.Wrap;hint.TextTrimming=TextTrimming.None;
        return hint;
    }

    // Live status line: screen readers hear results without focus moving. No
    // fixed accessible name, so the announcement is the text itself.
    private static TextBlock OrganizationStatus(string id)
    {
        var status=OrganizationHint("");AutomationProperties.SetAutomationId(status,id);
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        return status;
    }

    // FolderSection returns its content panel; the card is its parent border.
    private static FrameworkElement OrganizationCard(StackPanel section)=>(FrameworkElement)section.Parent;

    private static void ShowOrganizationCard(StackPanel section,bool visible)=>
        OrganizationCard(section).Visibility=visible?Visibility.Visible:Visibility.Collapsed;

    // Updates a Btn label in place and keeps the accessible name in step.
    private static void SetOrganizationLabel(Button button,string label)
    {
        if(button.Content is Panel panel&&panel.Children.OfType<TextBlock>().FirstOrDefault() is {} text)text.Text=label;
        else if(button.Content is string)button.Content=label;
        AutomationProperties.SetName(button,label);
    }

    private static void MarkDestructive(Button button)
    {
        if(button.Content is Panel content)
            foreach(var label in content.Children.OfType<TextBlock>())Res(label,TextBlock.ForegroundProperty,"Err");
    }

    private static void ShowOrganizationConfirmation(FrameworkElement panel,UIElement focus)
    {
        panel.Visibility=Visibility.Visible;panel.BringIntoView();focus.Focus();
    }
}
