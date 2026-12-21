using AppAutomation.Recorder.Avalonia.SourceScanning;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace AppAutomation.Recorder.Avalonia.UI;

internal sealed partial class RecorderOverlay
{
    private Button _callMethodButton = null!;
    private MethodPicker? _methodPicker;

    private void InitializeMethodPicker()
    {
        _callMethodButton = this.GetControl<Button>("CallMethodButton");
        _callMethodButton.Click += (_, _) => _ = OpenMethodPickerAsync();
    }

    private void RefreshMethodPicker()
    {
        if (_session is not RecorderSession session)
        {
            _callMethodButton.IsVisible = false;
            return;
        }

        var blocked = session.MethodCallBlockedReason;
        _callMethodButton.IsVisible = session.HasAuthoringProject;
        _callMethodButton.IsEnabled = blocked is null && _activeStepEditDraft is null && _dragStepId is null;
        ToolTip.SetTip(_callMethodButton, blocked ?? "Добавить вызов метода следующим шагом.");
        if (_methodPicker is { } picker)
        {
            if (!ReferenceEquals(picker.Session, session) || picker.Target != session.MethodCallTarget)
                CloseMethodPicker(picker);
            else
            {
                picker.Results.IsEnabled = blocked is null;
                picker.RefreshHints?.Invoke();
            }
        }
    }

    internal async Task OpenMethodPickerAsync()
    {
        if (_session is not RecorderSession session || session.MethodCallBlockedReason is not null
            || _activeStepEditDraft is not null || _dragStepId is not null) return;
        if (_methodPicker is { } previous) CloseMethodPicker(previous, restoreFocus: false);

        var search = new TextBox { PlaceholderText = "Поиск по методу или классу" };
        var results = new ListBox { MaxHeight = 210, IsVisible = false };
        var title = new TextBlock { Text = "Вызвать метод…", FontWeight = FontWeight.SemiBold };
        var status = new TextBlock { Text = "Читаю методы выбранного класса…", TextWrapping = TextWrapping.Wrap };
        var hint = new TextBlock
        {
            Text = "Выбор добавит шаг без выполнения. Запустить разрешённый метод можно в списке шагов.",
            Foreground = GetBrush("RecorderMuted"),
            TextWrapping = TextWrapping.Wrap
        };
        var content = new StackPanel { Width = 390, Spacing = 6, Children = { title, search, status, results, hint } };
        AutomationProperties.SetAutomationId(content, "RecorderMethodPicker");
        AutomationProperties.SetAutomationId(search, "RecorderMethodSearch");
        AutomationProperties.SetAutomationId(results, "RecorderMethodResults");
        AutomationProperties.SetAutomationId(status, "RecorderMethodStatus");
        var picker = new MethodPicker(session, session.MethodCallTarget, results, new Flyout { Content = content });
        _methodPicker = picker;
        picker.Flyout.Closed += (_, _) => CloseMethodPicker(picker, hideFlyout: false);
        var token = picker.Cancellation.Token;
        picker.Flyout.ShowAt(_callMethodButton);
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_methodPicker, picker)) search.Focus();
        });

        void Choose(RecorderMethodChoice choice)
        {
            if (!ReferenceEquals(_methodPicker, picker)) return;
            if (session.TryAppendMethodCall(picker.Target, choice, out var error))
                CloseMethodPicker(picker);
            else
            {
                status.Text = error;
                status.IsVisible = true;
            }
        }

        content.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            CloseMethodPicker(picker);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        search.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up && results.ItemCount > 0)
            {
                var index = results.SelectedIndex;
                results.SelectedIndex = e.Key == Key.Down ? Math.Min(index + 1, results.ItemCount - 1)
                    : index < 0 ? results.ItemCount - 1 : Math.Max(index - 1, 0);
                results.ScrollIntoView(results.SelectedIndex);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && results.SelectedItem is ListBoxItem { Tag: RecorderMethodChoice choice })
            {
                Choose(choice);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        results.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            var choice = (e.Source as Button)?.Tag as RecorderMethodChoice
                ?? (results.SelectedItem as ListBoxItem)?.Tag as RecorderMethodChoice;
            if (choice is null) return;
            Choose(choice);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        AuthoringMethodCatalog catalog;
        try
        {
            catalog = await session.ReadMethodChoicesAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            catalog = new(string.Empty, [], exception.Message);
        }

        if (!ReferenceEquals(_methodPicker, picker) || picker.Target != session.MethodCallTarget) return;
        session.RememberMethodChoicesForJournal(catalog.Choices);
        if (session.StepCount > 1 && _activeStepEditDraft is null && _dragStepId is null) RenderStepJournal();

        if (catalog.ScenarioDisplayName.Length > 0) title.Text = $"Вызвать метод… · {catalog.ScenarioDisplayName}";
        if (catalog.Error is { } loadError)
        {
            status.Text = loadError;
            return;
        }
        if (catalog.Choices.Count == 0)
        {
            status.Text = "В этом классе нет доступных методов без параметров.";
            return;
        }

        var ambiguousTypeNames = catalog.Choices.GroupBy(static choice => choice.DeclaringName, StringComparer.Ordinal)
            .Where(static group => group.Select(static choice => choice.Reference.DeclaringType).Distinct().Skip(1).Any())
            .Select(static group => group.Key).ToHashSet(StringComparer.Ordinal);
        var journalRevision = session.MethodCallJournalRevision;
        var hints = BuildMethodHints(catalog.Choices, session.ReadMethodCallPositions());
        void Filter(RecordedMethodReference? selection = null)
        {
            var query = search.Text?.Trim() ?? string.Empty;
            var rows = catalog.Choices.Where(choice => choice.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || choice.Reference.DeclaringType.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(choice =>
            {
                var owner = ambiguousTypeNames.Contains(choice.DeclaringName)
                    ? choice.Reference.DeclaringType : choice.DeclaringName;
                var label = $"{choice.Name}()  ·  {owner}{(choice.Reference.ReturnsTask ? "  ·  async" : string.Empty)}";
                var button = new Button { Content = label, Tag = choice };
                if (hints.TryGetValue(choice.Reference, out var usage))
                {
                    button.Content = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new TextBlock { Text = label },
                            new TextBlock { Text = usage, Foreground = GetBrush("RecorderMuted"), TextWrapping = TextWrapping.Wrap }
                        }
                    };
                    AutomationProperties.SetName(button, $"{label}. {usage}");
                }
                AutomationProperties.SetAutomationId(button, $"RecorderMethod_{choice.Name}");
                button.Click += (_, _) => Choose(choice);
                return new ListBoxItem { Tag = choice, Content = button };
            }).ToArray();
            results.ItemsSource = rows;
            results.SelectedIndex = selection is null ? -1
                : Array.FindIndex(rows, row => row.Tag is RecorderMethodChoice choice && choice.Reference == selection);
            results.IsVisible = rows.Length > 0;
            status.IsVisible = rows.Length == 0;
            status.Text = "По этому запросу ничего не найдено.";
        }

        picker.RefreshHints = () =>
        {
            if (session.MethodCallJournalRevision == journalRevision) return;
            journalRevision = session.MethodCallJournalRevision;
            hints = BuildMethodHints(catalog.Choices, session.ReadMethodCallPositions());
            Filter(((results.SelectedItem as ListBoxItem)?.Tag as RecorderMethodChoice)?.Reference);
        };
        search.TextChanged += (_, _) => Filter();
        Filter();
    }

    private static Dictionary<RecordedMethodReference, string> BuildMethodHints(IReadOnlyList<RecorderMethodChoice> choices,
        IReadOnlyList<RecorderMethodCallPosition> calls)
    {
        var hints = new Dictionary<RecordedMethodReference, string>();
        if (calls.Count == 0) return hints;

        var catalog = choices.ToDictionary(static choice => choice.Reference);
        var positions = new Dictionary<RecordedMethodReference, int>();
        foreach (var call in calls)
        {
            positions.TryAdd(call.Reference, call.StepNumber);
            hints.TryAdd(call.Reference, $"Уже добавлен: шаг {call.StepNumber}");
        }

        foreach (var call in calls)
            if (catalog.TryGetValue(call.Reference, out var choice))
                foreach (var direct in choice.DirectCalls)
                    hints.TryAdd(direct, $"Входит в шаг {call.StepNumber}: {choice.Name}()");

        foreach (var choice in choices)
            foreach (var direct in choice.DirectCalls)
                if (positions.TryGetValue(direct, out var stepNumber))
                    hints.TryAdd(choice.Reference, $"Повторит вызов из шага {stepNumber}: {direct.Name}()");
        return hints;
    }

    private Dictionary<int, List<string>> ReadMethodStepWarnings()
    {
        var warnings = new Dictionary<int, List<string>>();
        if (_session is not RecorderSession { StepCount: > 1, MethodChoicesForJournal: { Count: > 0 } choices } session)
            return warnings;

        var stepNumbers = session.ReadMethodCallPositions().ToLookup(static call => call.Reference, static call => call.StepNumber);
        foreach (var choice in choices)
        {
            var steps = stepNumbers[choice.Reference].ToArray();
            if (steps.Length == 0) continue;
            if (steps.Length > 1)
            {
                Warn(steps[0], $"Повторный вызов {choice.Name}(): он есть и в шаге {steps[1]}.");
                foreach (var step in steps.Skip(1))
                    Warn(step, $"Повторный вызов {choice.Name}(): он есть и в шаге {steps[0]}.");
            }

            foreach (var direct in choice.DirectCalls)
            {
                if (direct == choice.Reference) continue;
                var separateSteps = stepNumbers[direct].ToArray();
                if (separateSteps.Length == 0) continue;
                foreach (var step in steps)
                    Warn(step, $"Вызывает {direct.Name}(), который также добавлен в шаге {separateSteps[0]}.");
                foreach (var step in separateSteps)
                    Warn(step, $"{direct.Name}() также вызывается внутри шага {steps[0]}: {choice.Name}().");
            }
        }
        return warnings;

        void Warn(int stepNumber, string warning)
        {
            if (!warnings.TryGetValue(stepNumber, out var messages)) warnings.Add(stepNumber, messages = []);
            messages.Add(warning);
        }
    }

    private void CloseMethodPicker(MethodPicker picker, bool restoreFocus = true, bool hideFlyout = true)
    {
        if (!ReferenceEquals(_methodPicker, picker)) return;
        _methodPicker = null;
        picker.Cancellation.Cancel();
        picker.Cancellation.Dispose();
        if (hideFlyout) picker.Flyout.Hide();
        if (restoreFocus) _callMethodButton.Focus();
    }

    internal Control? MethodPickerContentForTesting => _methodPicker?.Flyout.Content as Control;

    private sealed record MethodPicker(RecorderSession Session, string Target, ListBox Results, Flyout Flyout)
    {
        internal CancellationTokenSource Cancellation { get; } = new();
        internal Action? RefreshHints { get; set; }
    }
}
