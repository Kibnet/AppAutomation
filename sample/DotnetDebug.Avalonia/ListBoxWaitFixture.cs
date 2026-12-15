using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace DotnetDebug.Avalonia;

public static class ListBoxWaitFixture
{
    public const string EnvironmentVariable = "APPAUTOMATION_LIST_WAIT_TARGET_INDEX";
    public const string ExpectedMessage = "Operation completed";
    public const int WarningCount = 31;

    public static void Populate(ListBox list, int targetIndex)
    {
        var messages = Enumerable.Range(1, WarningCount).Select(index => $"Recalculation warning {index}").ToList();
        if (targetIndex >= 0)
            messages.Insert(targetIndex, $"Result: {ExpectedMessage}");

        list.Height = 150;
        list.ItemTemplate = new FuncDataTemplate<string>((message, _) => new StackPanel
        {
            Children = { new TextBlock { Text = "Notification" }, new TextBlock { Text = message } }
        });
        list.ItemsSource = messages;
    }
}
