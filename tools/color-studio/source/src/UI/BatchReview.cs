using System.Windows;
using System.Windows.Controls;
using OpenDcs.Core;

namespace OpenDcs.UI
{
    public static class BatchReview
    {
        public static bool Show(Window owner, BatchPlan plan, bool confirm)
        {
            var window = new Window { Owner = owner, Title = "Drawing batch review", Width = 830, Height = 540,
                MinWidth = 600, MinHeight = 360, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            Theme.Dress(window, owner);
            var root = new DockPanel { Margin = new Thickness(16) };
            var header = new TextBlock { Text = plan + "\n\n" + (confirm ? "Continue saves the open drawing and processes exactly this list. Locked drawings are skipped; counts marked unavailable will be checked during execution." : "Read-only inspection. No drawing was activated or saved."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,12) };
            DockPanel.SetDock(header, Dock.Top);root.Children.Add(header);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,12,0,0) };
            var cancel = new Button { Content = confirm ? "Cancel" : "Close", IsCancel = true, MinWidth = 90, Padding = new Thickness(10,6,10,6) };
            cancel.Click += (s,e)=>{window.DialogResult=false;};buttons.Children.Add(cancel);
            if(confirm) { var ok=new Button {Content="Continue",MinWidth=100,Padding=new Thickness(10,6,10,6),Margin=new Thickness(10,0,0,0)};ok.Click+=(s,e)=>{window.DialogResult=true;};buttons.Children.Add(ok); }
            DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);
            root.Children.Add(new TextBox { Text = string.Join("\r\n",plan.Targets), IsReadOnly=true, TextWrapping=TextWrapping.Wrap, VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
            window.Content=root;return window.ShowDialog()==true;
        }
    }
}
