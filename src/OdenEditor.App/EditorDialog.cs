using System.Windows;
using System.Windows.Controls;

namespace OdenEditor;

internal sealed class EditorDialog : Window
{
    public StackPanel Fields { get; } = new() { Margin = new(16) };
    public EditorDialog(Window owner, string title, string primary, int width = 525)
    {
        Owner = owner;
        Title = title;
        Width = width;
        MaxHeight = Math.Min(690, SystemParameters.WorkArea.Height - 50);
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 14;
        var area = new DockPanel();
        var actions = new WrapPanel { Margin = new(16, 0, 16, 12), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(actions, Dock.Bottom);
        var approve = new Button { Content = primary, IsDefault = true };
        approve.SetResourceReference(StyleProperty, "Primary");
        approve.Click += (_, _) => DialogResult = true;
        actions.Children.Add(approve);
        actions.Children.Add(new Button { Content = "キャンセル", IsCancel = true });
        area.Children.Add(actions);
        area.Children.Add(new ScrollViewer { Content = Fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = area;
    }

    public void Label(string text) => Fields.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 1, 0, 6) });
    public TextBox Input(string label, string value)
    {
        Label(label);
        var box = new TextBox { Text = value };
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        Fields.Children.Add(box);
        return box;
    }
}
