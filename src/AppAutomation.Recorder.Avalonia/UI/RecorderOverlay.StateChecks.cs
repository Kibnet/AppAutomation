using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AppAutomation.Recorder.Avalonia.UI;

internal sealed partial class RecorderOverlay
{
    private void AddStateCheckMenuItem(MenuFlyout menu, RecorderCheckTargetSelection selection)
    {
        if (selection.ExistsCheck is { } exists)
            AddCheckItem(menu, "Exists…", selection with { StateCheck = exists });

        if (selection.StateCheck is not { Prototype: var step })
        {
            if (selection.StateCheckError is { Length: > 0 } error)
                menu.Items.Add(new MenuItem { Header = error, IsEnabled = false });
            return;
        }

        AddCheckItem(menu, RecorderStateFields.Label(step.ValueAccessorKind) + "…", selection);
    }

    private void AddCheckItem(MenuFlyout menu, string header, RecorderCheckTargetSelection selection)
    {
        var item = new MenuItem { Header = header };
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
        var fields = new RecorderStateFields(check.Address, step.ValueAccessorKind,
            step.BoolValue, step.WaitForValue, step.ActionKind == RecordedActionKind.WaitUntilExists);
        var keys = new StackPanel { Spacing = 4 };
        var row = step.GridRowConditions?.ToArray();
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
            var missing = step.GridRowAnchorCheckpointId is null
                ? row?.FirstOrDefault(part => !RecorderValueCaptureAddress.HasBoundKey(part)) : null;
            validation.Text = missing switch
            {
                { IsObjectKey: true } => "Use Remember value on this row in 'Current table row' mode first.",
                not null => $"Choose a source for '{missing.ColumnName}'. Only use a fixed key if it is stable across runs.",
                _ => fields.Expected is null ? "Choose True or False." : null
            };
            validation.IsVisible = validation.Text is not null;
            add.IsEnabled = validation.Text is null;
        }

        for (var index = 0; index < check.KeySources.Count; index++)
        {
            var part = row![index];
            if (part.IsObjectKey || RecorderValueCaptureAddress.HasBoundKey(part)) continue;
            var partIndex = index;
            var sources = new ComboBox
            {
                Name = $"RecorderStateKeySource{index}",
                MinWidth = 220,
                ItemsSource = check.KeySources[index].Cast<object>().Append($"Fixed key value: “{part.Value}”").ToArray(),
                SelectedIndex = -1
            };
            sources.SelectionChanged += (_, _) =>
            {
                row[partIndex] = part with
                {
                    ValueReference = (sources.SelectedItem as RecorderGridRowVariableOption)?.Reference,
                    IsFixedValue = sources.SelectedItem is string
                };
                Refresh();
            };
            keys.Children.Add(new TextBlock { Text = $"Row key · {part.ColumnName}", TextWrapping = TextWrapping.Wrap });
            keys.Children.Add(sources);
        }

        fields.Changed += Refresh;
        Refresh();
        add.Click += (_, _) =>
        {
            if (!add.IsEnabled || fields.Expected is not { } expected) return;
            var error = details.CaptureStateAssertion(selection, expected, fields.WaitForValue, row?.ToArray());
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
                new ScrollViewer { Content = keys, MaxHeight = 220, IsVisible = keys.Children.Count > 0 },
                validation,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { add, cancel } }
            }
        };
    }
}
