using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AppAutomation.Recorder.Avalonia.UI;

internal sealed partial class RecorderOverlay
{
    private void AddStateCheckMenuItem(MenuFlyout menu, RecorderCheckTargetSelection selection)
    {
        if (selection.StateCheck is null)
        {
            if (selection.StateCheckError is { Length: > 0 } error)
                menu.Items.Add(new MenuItem { Header = error, IsEnabled = false });
            return;
        }

        var item = new MenuItem { Header = RecorderStateFields.Label + "…" };
        item.Click += (_, _) =>
        {
            if (_checkButton is null) return;
            var flyout = new Flyout();
            flyout.Content = CreateStateAssertionEditor(selection, flyout.Hide);
            flyout.ShowAt(_checkButton);
        };
        menu.Items.Add(item);
    }

    internal Control CreateStateAssertionEditorForTesting(RecorderCheckTargetSelection selection) =>
        CreateStateAssertionEditor(selection, static () => { });

    private StackPanel CreateStateAssertionEditor(RecorderCheckTargetSelection selection, Action close)
    {
        var details = _checkpointDetails ?? throw new InvalidOperationException("Recorder checkpoint details are not attached.");
        var check = selection.StateCheck ?? throw new InvalidOperationException("Select a state target first.");
        var step = check.Prototype;
        var fields = new RecorderStateFields(check.Address, step.BoolValue, step.WaitForValue);
        var validation = new TextBlock
        {
            Name = "RecorderStateValidation",
            TextWrapping = TextWrapping.Wrap,
            Foreground = GetBrush("RecorderDanger")
        };
        var add = new Button { Name = "RecorderStateAdd", Content = "Add", Padding = new Thickness(10, 4) };
        var cancel = new Button { Name = "RecorderStateCancel", Content = "Cancel", Padding = new Thickness(10, 4) };

        void Refresh()
        {
            validation.Text = fields.Expected is null ? "Choose True or False." : null;
            validation.IsVisible = validation.Text is not null;
            add.IsEnabled = validation.Text is null;
        }

        fields.Changed += Refresh;
        Refresh();
        add.Click += (_, _) =>
        {
            if (!add.IsEnabled || fields.Expected is not { } expected) return;
            var error = details.CaptureStateAssertion(selection, expected, fields.WaitForValue);
            if (error is null) close();
            else
            {
                validation.Text = error;
                validation.IsVisible = true;
            }
        };
        cancel.Click += (_, _) => close();
        return new StackPanel
        {
            Width = 290,
            Spacing = 6,
            Children =
            {
                fields,
                validation,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { add, cancel } }
            }
        };
    }
}
