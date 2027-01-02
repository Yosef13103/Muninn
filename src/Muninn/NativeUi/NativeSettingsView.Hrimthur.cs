using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Muninn.Recording;

namespace Muninn.NativeUi;

internal sealed partial class NativeSettingsView
{
    // Holds the add-on and, once it is active, the Windows permission: one place for the yellow border.
    private GroupUi? borderGroup;

    private void BuildHrimthur(SectionUi section)
    {
        if (!AppProfile.IsPersonal || !Hrimthur.Supported) return;
        BorderEssentialsLink(section);
        var group = borderGroup = Group(section, UiText.Get("border.title"));
        var install=ActionButton(UiText.Get("border.install"),"HrimthurInstall");
        var remove=ActionButton(UiText.Get("border.remove"),"HrimthurRemove");
        var status = Note("");
        AutomationProperties.SetAutomationId(status, "HrimthurStatus");
        status.TextWrapping=TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        var buttons=new WrapPanel();
        var rotation = new RotateTransform();
        var spinner = new Ellipse
        {
            Width = 16, Height = 16, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 16, 7 },
            StrokeDashCap = PenLineCap.Round, RenderTransformOrigin = new Point(.5, .5),
            RenderTransform = rotation, Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed
        };
        spinner.SetResourceReference(Shape.StrokeProperty, "AccentFg");
        AutomationProperties.SetAutomationId(spinner, "HrimthurProgress");
        buttons.Children.Add(spinner);
        buttons.Children.Add(install);
        buttons.Children.Add(remove);
        Refresh();
        var panel=new StackPanel();
        panel.Children.Add(buttons);
        panel.Children.Add(status);
        Row(group,UiText.Get("border.app"),UiText.Get("border.scope"),panel);
        install.Click+=async (_,_)=>await Change(false);
        remove.Click+=async (_,_)=>await Change(true);

        void Refresh(string? result = null)
        {
            bool removing = Hrimthur.CanRemove;
            string? blocked = Hrimthur.BlockedReason(removing);
            if (!NativeWindow.LiveRecorderAllowed || AppSettings.SaveDisabled) blocked ??= "border.read.only";
            install.Visibility = removing ? Visibility.Collapsed : Visibility.Visible;
            remove.Visibility = removing ? Visibility.Visible : Visibility.Collapsed;
            buttons.IsEnabled = blocked == null;
            status.Text = UiText.Get(result ?? blocked ??
                (Hrimthur.Active ? "border.active" : Hrimthur.Registered ? "border.registered" :
                    removing ? "border.cleanup" : "border.idle"));
        }

        async Task Change(bool removing)
        {
            if (!buttons.IsEnabled || !NativeWindow.LiveRecorderAllowed || !IsVisible || AppSettings.SaveDisabled) return;
            var owner=Window.GetWindow(this);
            if (owner==null) return;
            if (!Muninn.Views.ModalDialog.AskConfirmation(owner,
                UiText.Get(removing?"border.remove.prompt":"border.prompt"),UiText.Get("border.title"),
                UiText.Get(removing?"border.remove":"border.install"))) return;
            if (Application.Current is not App app) return;
            buttons.IsEnabled = false;
            spinner.Visibility = Visibility.Visible;
            status.Text = UiText.Get(removing ? "border.removing" : "border.busy");
            if (!LayoutMotion.ReducedMotion)
                rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360,
                    TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
            try
            {
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                bool afterExit = removing && Hrimthur.Active;
                if (!afterExit)
                {
                    var result = await Task.Run(() => Hrimthur.Change(removing));
                    if (result is not ("border.installed" or "border.removed")) { Refresh(result); return; }
                    if (removing) { Refresh(result); return; }
                }
                status.Text = UiText.Get("border.restarting");
                if (!await app.QuitAsync(() => Hrimthur.RestartOnExit(afterExit)))
                    Refresh(afterExit ? "border.cancel" : "border.registered");
            }
            finally
            {
                rotation.BeginAnimation(RotateTransform.AngleProperty, null);
                spinner.Visibility = Visibility.Collapsed;
            }
        }
    }

    // Essentials points Windows 11 people at it until the border is actually gone.
    private void BorderEssentialsLink(SectionUi section)
    {
        if (CaptureSourcePolicy.ExplicitGameWindowOptionsAvailable) return;
        var group = Group(section, UiText.Get("border.title"), showHeading: false);
        group.EssentialsOnly = true;
        var open = ActionButton(UiText.Get("border.essentials.open"), "SummaryOpenBorder");
        open.Click += (_, _) => OpenCategory(section.Key);
        var words = new StackPanel();
        words.Children.Add(Text(UiText.Get("border.title"), "Fg1", null, FontWeights.SemiBold));
        words.Children.Add(SubText(UiText.Get("border.essentials")));
        var line = new DockPanel();
        open.VerticalAlignment = VerticalAlignment.Center;
        open.Margin = new Thickness(16, 0, 0, 0);
        DockPanel.SetDock(open, Dock.Right);
        line.Children.Add(open);
        line.Children.Add(words);
        AddRow(group, line, UiText.Get("border.title"), null);
    }
}
