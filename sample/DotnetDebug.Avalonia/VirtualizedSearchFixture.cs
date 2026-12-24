using System;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;

namespace DotnetDebug.Avalonia;

internal static class VirtualizedSearchFixture
{
    internal static Control CreateContent()
    {
        var summary = new TextBlock { Text = "none" };
        AutomationProperties.SetAutomationId(summary, "Changes");
        var changes = 0;
        var panel = new StackPanel();
        panel.Children.Add(summary);
        panel.Children.Add(Card("Primary", 11));
        panel.Children.Add(Card("Other", 2, disabledIndex: 1));
        panel.Children.Add(Card("Duplicate", 11));
        return panel;

        Control Card(string name, int count, int disabledIndex = 2)
        {
            var flags = new bool[count];
            var draft = "";
            var applies = 0;
            var list = new ListBox
            {
                Height = 145, Width = 340, ItemsSource = Enumerable.Range(0, count).ToArray(),
                ItemTemplate = new FuncDataTemplate<int>((index, _) =>
                {
                    var id = name == "Duplicate" && index == count - 1 ? 0 : index;
                    var check = new CheckBox
                    {
                        Height = 40, Content = $"Option {index}", IsChecked = flags[index], IsEnabled = index != disabledIndex
                    };
                    AutomationProperties.SetAutomationId(check, $"Option:{id}");
                    check.IsCheckedChanged += (_, _) =>
                    {
                        if (flags[index] == (check.IsChecked == true)) return;
                        flags[index] = check.IsChecked == true;
                        summary.Text = $"{name}:{index}:{flags[index]}:{++changes}";
                    };
                    if (index != count - 1) return check;

                    // The last row is recycled when another command scans from the top.
                    var input = new TextBox { Width = 90, Text = draft };
                    AutomationProperties.SetAutomationId(input, "Option:input");
                    input.TextChanged += (_, _) => draft = input.Text ?? "";
                    var apply = new Button { Content = "Apply" };
                    AutomationProperties.SetAutomationId(apply, "Option:apply");
                    AutomationProperties.SetName(apply, "Apply");
                    apply.Click += (_, _) => summary.Text = $"{name}:{input.Text}:{++applies}";
                    return new StackPanel
                    {
                        Orientation = global::Avalonia.Layout.Orientation.Horizontal,
                        Spacing = 6, Children = { check, input, apply }
                    };
                })
            };

            var card = new Border { Child = list };
            if (name == "Primary")
            {
                var sibling = new CheckBox { Content = "Other list" };
                AutomationProperties.SetAutomationId(sibling, "Option:23");
                card.Child = null;
                card.Child = new StackPanel { Children = { list, new ScrollViewer { Content = sibling } } };
            }
            AutomationProperties.SetAutomationId(card, name);
            AutomationProperties.SetAccessibilityView(card, AccessibilityView.Control);
            list.Loaded += (_, _) =>
            {
                var scroll = list.GetVisualDescendants().OfType<ScrollViewer>()
                    .Single(viewer => viewer.TemplatedParent == list);
                AutomationProperties.SetAutomationId(scroll, "OptionsScroll");
                AutomationProperties.SetAccessibilityView(scroll, AccessibilityView.Control);
            };
            return card;
        }
    }
}
