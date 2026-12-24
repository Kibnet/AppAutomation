using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using AppAutomation.Abstractions;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DotnetDebug;
using Eremex.AvaloniaUI.Controls.Editors;
using Eremex.AvaloniaUI.Controls.Utils;

namespace DotnetDebug.Avalonia;

public partial class MainWindow : Window
{
    private static readonly TimeSpan DelayedStatusDelay = TimeSpan.FromSeconds(5);

    private const string FlaUiCalendarFallbackFixtureEnvironmentVariable =
        "APPAUTOMATION_FLAUI_CALENDAR_FALLBACK_FIXTURE";

    private readonly MainWindowViewModel _viewModel = new();
    private bool _flaUiCalendarFallbackInitialized;

    private enum ComputeMode
    {
        Gcd,
        Lcm,
        Min
    }

    private enum SeriesMode
    {
        Arithmetic,
        Reversed,
        Fibonacci
    }

    private static readonly char[] InputSeparators = [' ', '\t', '\r', '\n', ',', ';'];

    private readonly List<string> _computationHistory = [];
    private string _historyFilter = string.Empty;
    private int _delayedStatusRequestVersion;
    private readonly string _statusOwner = Guid.NewGuid().ToString("N");
    private long _statusRevision;

    public MainWindow()
    {
        InitializeComponent();
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_NATIVE_GRID_RUNTIME_FIXTURE") == "virtualized-search")
        {
            Content = VirtualizedSearchFixture.CreateContent();
            return;
        }
        if (Environment.GetEnvironmentVariable(LocalComboBoxFixture.EnvironmentVariable) == "1")
        {
            Content = LocalComboBoxFixture.CreateContent();
            return;
        }
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_NATIVE_GRID_RUNTIME_FIXTURE") == "row-set")
        {
            Content = GridRowSetFixture.CreateContent();
            return;
        }
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_NATIVE_GRID_RUNTIME_FIXTURE") == "closed-filter")
        {
            Content = ClosedFilterSelectionFixture.CreateContent();
            return;
        }
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_TEXT_ENTRY_FIXTURE") == "1")
        {
            Content = FocusedTextEntryFixture.CreateContent();
            return;
        }
        DataContext = _viewModel;
        AutomationProperties.SetAccessibilityView(DelayedStatusScope, AccessibilityView.Control);
        PublishDelayedStatus();
        if (Environment.GetEnvironmentVariable(GridSortFixture.EnvironmentVariable) is { Length: > 0 } gridSortStart)
        {
            var sortTab = GridSortFixture.CreateTab(gridSortStart);
            MainTabs.Items.Add(sortTab);
            MainTabs.SelectedItem = sortTab;
        }
        if (Environment.GetEnvironmentVariable(NamedItemSurfaceFixture.EnvironmentVariable) == "1")
        {
            var namedItemsTab = NamedItemSurfaceFixture.CreateTab();
            MainTabs.Items.Add(namedItemsTab);
            MainTabs.SelectedItem = namedItemsTab;
        }
        InitializeNativeGridRuntimeFixture();
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_NATIVE_GRID_RUNTIME_FIXTURE") == "presentation")
        {
            var presentationTab = new TabItem
            {
                Header = "Grid presentation", Content = GridPresentationFixture.CreateContent()
            };
            AutomationProperties.SetAutomationId(presentationTab, "GridPresentationTab");
            MainTabs.Items.Add(presentationTab);
            MainTabs.SelectedItem = presentationTab;
        }

        UpdateModeLabel(ComputeMode.Gcd, useAbsoluteValues: false, showSteps: false);
        StartDatePicker.SelectedDate = DateTime.Today;
        EndDatePicker.SelectedDate = DateTime.Today.AddDays(3);
        MixModeCombo.SelectedIndex = 0;
        _viewModel.SelectedMultiSelectItems.CollectionChanged += (_, _) => UpdateMultiSelectStatus();
        UpdateMultiSelectStatus();
        InitializeFlaUiCalendarFallbackFixture();
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_FLAUI_GRID_COMPOSITE_COMBO") == "1")
        {
            var column = ArmComplexDataGridControl.Columns.OfType<DataGridTemplateColumn>()
                .Single(static candidate => candidate.SortMemberPath == "State");
            column.CellEditingTemplate = new FuncDataTemplate<ArmDesktopGridRowViewModel>(
                (row, _) => CreateGridComboFixture(row!));
        }
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_FLAUI_GRID_NARROW_LAYOUT") == "1")
        {
            ArmComplexDataGridControl.Width = 420;
            ArmComplexDataGridControl.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
        }
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_FLAUI_GRID_PARTIAL_CELL") == "1")
        {
            var columns = ArmComplexDataGridControl.Columns;
            columns.Single(static column => column.SortMemberPath == "Value").DisplayIndex = columns.Count - 1;
            Width = 850;
            Height = 720;
        }
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_GRID_COLUMNS_CHANGE_ON_SELECTION") == "1")
        {
            var columns = ArmComplexDataGridControl.Columns;
            var valueColumn = columns.Single(static column => column.SortMemberPath == "Value");
            valueColumn.DisplayIndex = columns.Count - 1;
            var changed = false;
            ArmComplexDataGridControl.SelectionChanged += (_, _) =>
            {
                if (changed)
                {
                    return;
                }

                changed = true;
                foreach (var column in columns.Where(static column =>
                             column.SortMemberPath is "RequiredAmount" or "IsApproved"))
                {
                    column.IsVisible = false;
                }
                ArmComplexDataGridControl.UpdateLayout();
            };
        }
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_GRID_MULTILINE_TEXT") == "1")
        {
            var columns = ArmComplexDataGridControl.Columns;
            var value = columns.Single(static column => column.SortMemberPath == "Value");
            var index = columns.IndexOf(value);
            columns[index] = new DataGridTemplateColumn
            {
                Header = "Value", SortMemberPath = "Value", Width = new DataGridLength(180),
                CellTemplate = new FuncDataTemplate<ArmDesktopGridRowViewModel>((row, _) =>
                {
                    var display = new TextBlock();
                    display.Bind(TextBlock.TextProperty, new global::Avalonia.Data.Binding("Value"));
                    return display;
                }),
                CellEditingTemplate = new FuncDataTemplate<ArmDesktopGridRowViewModel>((row, _) =>
                {
                    var rejectUiaFocus = Environment.GetEnvironmentVariable("APPAUTOMATION_GRID_TEXT_UIA_FOCUS_FAILURE") == "1";
                    TextBox input = rejectUiaFocus
                        ? new CommitFocusTextBox(() => _viewModel.GridOpenMarker = "UIA text focus was refused")
                        : new TextBox();
                    input.AcceptsReturn = true;
                    input.Bind(TextBox.TextProperty, new global::Avalonia.Data.Binding("Value")
                        { Mode = global::Avalonia.Data.BindingMode.TwoWay });
                    AutomationProperties.SetAutomationId(input, "ArmGridMultilineEditor_Input");
                    if (rejectUiaFocus)
                    {
                        var trap = new Button { Content = "Focus retained within editor" };
                        trap.KeyDown += (_, key) =>
                        {
                            if (key.Key == global::Avalonia.Input.Key.Tab)
                            {
                                _viewModel.GridOpenMarker = "Tab was sent outside the text input";
                                key.Handled = true;
                            }
                        };
                        input.TextChanged += (_, _) =>
                        {
                            if (input.IsAttachedToVisualTree()) trap.Focus();
                        };
                        var panel = new StackPanel();
                        panel.Children.Add(input);
                        panel.Children.Add(trap);
                        return panel;
                    }
                    return input;
                })
            };
            if (Environment.GetEnvironmentVariable("APPAUTOMATION_GRID_REMOTE_COMMIT_TARGET") == "1")
            {
                columns.Single(static column => column.SortMemberPath == "IsApproved").DisplayIndex = columns.Count - 1;
                Width = 800;
                Height = 720;
            }
            if (Environment.GetEnvironmentVariable("APPAUTOMATION_GRID_COMMIT_TARGET_LEFT") == "1")
            {
                columns.Single(static column => column.SortMemberPath == "IsApproved").DisplayIndex = 0;
                columns.Single(static column => column.SortMemberPath == "Value").DisplayIndex = columns.Count - 1;
            }
            if (Environment.GetEnvironmentVariable("APPAUTOMATION_GRID_REORDER_ON_TEXT_COMMIT") == "1")
            {
                var moved = false;
                ArmComplexDataGridControl.CellEditEnded += (_, args) =>
                {
                    if (moved || args.Column.SortMemberPath != "Value" || args.EditAction != DataGridEditAction.Commit)
                        return;
                    moved = true;
                    Dispatcher.UIThread.Post(() => ArmComplexDataGridControl.ItemsSource = _viewModel.ArmGridRows
                        .OrderBy(static row => row.Key == "ARM-02" ? 0 : 1).ToArray());
                };
                ArmComplexDataGridControl.AddHandler(global::Avalonia.Input.InputElement.GotFocusEvent, (_, args) =>
                {
                    if (args.Source is Control target
                        && AutomationProperties.GetAutomationId(target) == "ArmGridRowCommitTarget"
                        && target.DataContext is ArmDesktopGridRowViewModel item)
                        _viewModel.GridOpenMarker = $"Commit focused row: {item.Key}";
                }, RoutingStrategies.Bubble);
            }
        }
        if (UsesOneClickGridComboFixture())
        {
            var column = ArmComplexDataGridControl.Columns.OfType<DataGridTemplateColumn>()
                .Single(static candidate => string.Equals(candidate.SortMemberPath, "State", StringComparison.Ordinal));
            column.CellTemplate = column.CellEditingTemplate;
            column.IsReadOnly = true;
        }
        InitializeNestedGridFixture();
    }

    private void InitializeNestedGridFixture()
    {
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_NESTED_GRID_OUTSIDE_VIEWPORT") != "1"
            || ArmComplexDataGridControl.Parent is not Grid parent)
        {
            return;
        }

        parent.Children.Remove(ArmComplexDataGridControl);
        var content = new StackPanel();
        content.Children.Add(new Border { Height = 550 });
        content.Children.Add(ArmComplexDataGridControl);
        var outerScroll = new ScrollViewer
        {
            Height = 190,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = content
        };
        AutomationProperties.SetAutomationId(outerScroll, "NestedGridOuterScroll");
        Grid.SetRow(outerScroll, 3);
        parent.Children.Add(outerScroll);

        string? lastPressedKey = null;
        var presses = 0;
        ArmComplexDataGridControl.AddHandler(
            global::Avalonia.Input.InputElement.PointerPressedEvent,
            (_, args) =>
            {
                if (args.Properties.PointerUpdateKind != global::Avalonia.Input.PointerUpdateKind.LeftButtonPressed)
                {
                    return;
                }

                var row = (args.Source as Control)?.GetVisualAncestors()
                    .OfType<DataGridRow>()
                    .FirstOrDefault();
                var key = (row?.DataContext as ArmDesktopGridRowViewModel)?.Key;
                if (key is null)
                {
                    return;
                }

                presses = string.Equals(lastPressedKey, key, StringComparison.Ordinal) ? presses + 1 : 1;
                lastPressedKey = key;
                if (presses == 2)
                {
                    _viewModel.GridOpenMarker = $"Opened row: {key}";
                }
            },
            RoutingStrategies.Bubble,
            handledEventsToo: true);
    }

    private Control CreateGridComboFixture(ArmDesktopGridRowViewModel row)
    {
        IReadOnlyList<string> options = _viewModel.ArmGridStateOptions;
        var input = new TextBox { Text = row.State, IsReadOnly = true };
        AutomationProperties.SetAutomationId(input, "GridCombo_Input");
        var open = new Button { Content = "▼" };
        AutomationProperties.SetAutomationId(open, "GridCombo_Open");
        var delayedResults = Environment.GetEnvironmentVariable("APPAUTOMATION_GRID_COMBO_DELAY_RESULTS") == "1";
        var list = new ListBox
        {
            ItemsSource = delayedResults ? Array.Empty<string>() : options,
            SelectedItem = delayedResults ? null : row.State
        };
        AutomationProperties.SetAutomationId(list, "GridCombo_Results");
        var popup = new Popup { Child = list, PlacementTarget = input, Placement = PlacementMode.Bottom };
        var pendingState = row.State;
        var requiresPointerCommit = Environment.GetEnvironmentVariable(
            "APPAUTOMATION_GRID_COMBO_REQUIRE_POINTER_COMMIT") == "1";
        open.Click += (_, _) =>
        {
            popup.IsOpen = !popup.IsOpen;
            if (popup.IsOpen && delayedResults)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(150).ConfigureAwait(false);
                    Dispatcher.UIThread.Post(() => list.ItemsSource = options);
                });
            }
        };
        list.SelectionChanged += (_, _) =>
        {
            if (requiresPointerCommit)
            {
                return;
            }

            if (list.SelectedItem is string selected)
            {
                pendingState = selected;
                row.State = selected;
                input.Text = selected;
                popup.IsOpen = false;
                input.Focus();
            }
        };
        if (requiresPointerCommit)
        {
            list.AddHandler(
                global::Avalonia.Input.InputElement.PointerReleasedEvent,
                (_, _) =>
                {
                    if (popup.IsOpen && list.SelectedItem is string selected)
                    {
                        pendingState = selected;
                        row.State = selected;
                        input.Text = selected;
                        popup.IsOpen = false;
                        input.Focus();
                    }
                },
                RoutingStrategies.Bubble,
                handledEventsToo: true);
        }
        input.KeyDown += (_, args) =>
        {
            if (args.Key is global::Avalonia.Input.Key.Enter or global::Avalonia.Input.Key.Tab)
            {
                row.State = pendingState;
            }
        };
        var panel = new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal };
        panel.Children.Add(input);
        panel.Children.Add(open);
        panel.Children.Add(popup);
        return panel;
    }

    private void OnDemoDataGridLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is DataGridRowViewModel row)
        {
            AutomationProperties.SetItemStatus(e.Row, row.HiddenIdentity);
        }
    }

    private void OnDemoDataGridDoubleTapped(object? sender, global::Avalonia.Input.TappedEventArgs e)
    {
        if (_viewModel.SelectedDataGridRow is { } row)
        {
            _viewModel.GridOpenMarker = $"Opened row: {row.Row}";
        }
    }

    private static void OnArmComplexDataGridLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is ArmDesktopGridRowViewModel row)
        {
            AutomationProperties.SetItemStatus(e.Row, row.Key);
        }
    }

    private void OnArmComplexGridCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        var popupEditor = e.EditingElement is PopupEditor directEditor
            ? directEditor
            : e.EditingElement.GetVisualDescendants().OfType<PopupEditor>().FirstOrDefault();
        var spinEditor = e.EditingElement is SpinEditor directSpinEditor
            ? directSpinEditor
            : e.EditingElement.GetVisualDescendants().OfType<SpinEditor>().FirstOrDefault();
        if (spinEditor?.RealEditor is Control numericInput)
        {
            ArmGridLastNumericInputText.Text = TryReadText(numericInput) ?? string.Empty;
        }

        if (popupEditor?.IsPopupOpen == true)
        {
            e.Cancel = true;
        }
    }

    private void OnSaveArmGridProductClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedArmGridRow is { } row)
        {
            row.IsProductEditable = false;
        }
    }

    private static string? TryReadText(Control control)
    {
        if (control is TextBox textBox)
        {
            return textBox.Text;
        }

        var property = control.GetType()
            .GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)
            .FirstOrDefault(static candidate =>
                string.Equals(candidate.Name, "Text", StringComparison.Ordinal)
                && candidate.CanRead
                && candidate.GetIndexParameters().Length == 0);
        return property?.GetValue(control) as string;
    }

    private void OnArmGridDateEditorLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not DateEditor dateEditor)
        {
            return;
        }

        ApplyTemplatesRecursively(dateEditor);
        if (dateEditor.PopupContent is Control popupContent)
        {
            ApplyTemplatesRecursively(popupContent);
        }

        if (dateEditor.RealEditor is Control input)
        {
            AutomationProperties.SetAutomationId(input, "ArmGridDateEditor_Input");
        }

        var openButton = EnumerateControls(dateEditor)
            .OfType<Button>()
            .FirstOrDefault(static button => string.Equals(
                button.Name,
                "PART_PopupOpenButton",
                StringComparison.Ordinal));
        if (openButton is not null)
        {
            AutomationProperties.SetAutomationId(openButton, "ArmGridDateEditor_OpenButton");
        }

        if (dateEditor.PopupContent is CalendarControl calendar)
        {
            AutomationProperties.SetAutomationId(calendar, "ArmGridDateEditor_Calendar");
        }
    }

    private void OnArmGridRequiredEditorLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not SpinEditor spinEditor)
        {
            return;
        }

        ApplyTemplatesRecursively(spinEditor);
        if (spinEditor.RealEditor is Control input)
        {
            AutomationProperties.SetAutomationId(input, "ArmGridRequiredEditor_Input");
            if (string.Equals(
                    Environment.GetEnvironmentVariable("APPAUTOMATION_FLAUI_GRID_DELAYED_NUMBER_FOCUS"),
                    "1",
                    StringComparison.Ordinal))
            {
                input.AddHandler(
                    global::Avalonia.Input.InputElement.PointerPressedEvent,
                    (_, args) =>
                    {
                        args.Handled = true;
                        ArmComplexDataGridControl.Focus();
                        DispatcherTimer.RunOnce(
                            () => input.Focus(),
                            TimeSpan.FromMilliseconds(150));
                    },
                    RoutingStrategies.Tunnel);
            }
        }
    }

    private static bool UsesOneClickGridComboFixture() => string.Equals(
        Environment.GetEnvironmentVariable("APPAUTOMATION_FLAUI_GRID_ONE_CLICK_COMBO"),
        "1",
        StringComparison.Ordinal);

    private static void OnArmGridStateEditorLoaded(object? sender, RoutedEventArgs e)
    {
        if (!UsesOneClickGridComboFixture() || sender is not ComboBox editor)
        {
            return;
        }

        var openings = 0;
        AutomationProperties.SetHelpText(editor, "Popup openings: 0");
        editor.DropDownOpened += (_, _) =>
            AutomationProperties.SetHelpText(editor, $"Popup openings: {++openings}");
    }

    private void InitializeFlaUiCalendarFallbackFixture()
    {
        FlaUiCalendarFallbackFixtureHost.IsVisible = string.Equals(
            Environment.GetEnvironmentVariable(FlaUiCalendarFallbackFixtureEnvironmentVariable),
            "1",
            StringComparison.Ordinal);
    }

    private void OnFlaUiCalendarFallbackFixtureLoaded(object? sender, RoutedEventArgs e)
    {
        if (_flaUiCalendarFallbackInitialized || sender is not DateEditor dateEditor)
        {
            return;
        }

        _flaUiCalendarFallbackInitialized = true;

        ApplyTemplatesRecursively(dateEditor);
        if (dateEditor.PopupContent is Control popupContent)
        {
            ApplyTemplatesRecursively(popupContent);
        }

        if (dateEditor.RealEditor is Control valueControl)
        {
            AutomationProperties.SetAutomationId(valueControl, "FlaUiCalendarFallbackValue");
        }

        var openButton = EnumerateControls(dateEditor)
            .OfType<Button>()
            .FirstOrDefault(static button => string.Equals(
                button.Name,
                "PART_PopupOpenButton",
                StringComparison.Ordinal));
        if (openButton is not null)
        {
            AutomationProperties.SetAutomationId(openButton, "FlaUiCalendarFallbackOpen");
        }

        if (dateEditor.PopupContent is CalendarControl calendar)
        {
            AutomationProperties.SetAutomationId(calendar, "FlaUiCalendarFallbackCalendar");
            calendar.SelectedDatesChanged += (_, _) => ApplyFlaUiCalendarFallbackDate(dateEditor, calendar);
        }
    }

    private static void ApplyFlaUiCalendarFallbackDate(DateEditor dateEditor, CalendarControl calendar)
    {
        if (calendar.SelectedDate is not { } selectedDate)
        {
            return;
        }

        dateEditor.EditorValue = selectedDate;
        if (dateEditor.ClosePopupCommand.CanExecute(PopupCloseMode.Apply))
        {
            dateEditor.ClosePopupCommand.Execute(PopupCloseMode.Apply);
        }
    }

    private static void ApplyTemplatesRecursively(Control root)
    {
        root.ApplyTemplate();
        foreach (var control in root.GetVisualDescendants().OfType<Control>())
        {
            control.ApplyTemplate();
        }
    }

    private static IEnumerable<Control> EnumerateControls(Control root)
    {
        yield return root;

        foreach (var control in root.GetVisualDescendants().OfType<Control>())
        {
            yield return control;
        }

        foreach (var control in root.GetLogicalDescendants().OfType<Control>())
        {
            yield return control;
        }
    }

    private void OnCalculateClick(object? sender, RoutedEventArgs e)
    {
        ClearMathError();
        ResultText.Text = string.Empty;
        StepsList.ItemsSource = Array.Empty<string>();

        var useAbsoluteValues = UseAbsoluteValuesCheck.IsChecked == true;
        var showSteps = ShowStepsCheck.IsChecked == true;
        var computeMode = ResolveComputeMode();

        UpdateModeLabel(computeMode, useAbsoluteValues, showSteps);

        if (!TryParseNumbers(NumbersInput.Text, useAbsoluteValues, out var numbers, out var errorMessage))
        {
            ErrorText.Text = errorMessage;
            return;
        }

        try
        {
            IReadOnlyList<string> stepLines;
            var resultText = computeMode switch
            {
                ComputeMode.Gcd => BuildMathResultGcd(numbers, out stepLines),
                ComputeMode.Lcm => BuildMathResultLcm(numbers, out stepLines),
                _ => BuildMathResultMin(numbers, out stepLines)
            };

            ResultText.Text = resultText;
            StepsList.ItemsSource = showSteps ? stepLines : Array.Empty<string>();

            _computationHistory.Add(BuildHistoryEntry(computeMode, numbers, resultText, useAbsoluteValues, showSteps));
            ApplyCurrentHistoryFilter();
        }
        catch (ArgumentException ex)
        {
            ErrorText.Text = ex.Message;
        }
    }

    private void OnApplyHistoryFilterClick(object? sender, RoutedEventArgs e)
    {
        _historyFilter = HistoryFilterInput.Text?.Trim() ?? string.Empty;
        ApplyCurrentHistoryFilter();
    }

    private void OnClearHistoryClick(object? sender, RoutedEventArgs e)
    {
        _computationHistory.Clear();
        _historyFilter = string.Empty;
        HistoryFilterInput.Text = string.Empty;
        ApplyCurrentHistoryFilter();
    }

    private void OnMultiSelectionEditorLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is PopupEditor popupEditor)
        {
            MultiSelectEditorAutomation.Apply(popupEditor, "MultiSelection");
        }
    }

    private void OnResetMultiSelectionClick(object? sender, RoutedEventArgs e) =>
        _viewModel.SelectedMultiSelectItems.Clear();

    private void UpdateMultiSelectStatus()
    {
        var selected = _viewModel.SelectedMultiSelectItems
            .Select(static item => item.Name)
            .OrderBy(static item => item, StringComparer.Ordinal)
            .ToArray();
        MultiSelectStatusLabel.Content = selected.Length == 0
            ? "Selected: none"
            : $"Selected: {string.Join(", ", selected)}";
    }

    private async void OnShowDelayedStatusClick(object? sender, RoutedEventArgs e)
    {
        var requestVersion = ++_delayedStatusRequestVersion;
        DelayedStatusHost.Children.Clear();
        PublishDelayedStatus();

        await Task.Delay(DelayedStatusDelay).ConfigureAwait(false);
        await Dispatcher.InvokeAsync(() => AddDelayedStatusLabel(requestVersion));
    }

    private void AddDelayedStatusLabel(int requestVersion)
    {
        if (requestVersion != _delayedStatusRequestVersion)
        {
            return;
        }

        var label = new Label
        {
            Name = "DelayedStatusLabel",
            Content = "Delayed status ready"
        };
        AutomationProperties.SetAutomationId(label, "DelayedStatusLabel");
        AutomationProperties.SetName(label, "Delayed status ready");
        DelayedStatusHost.Children.Add(label);
        PublishDelayedStatus();
    }

    private void PublishDelayedStatus()
    {
        var fact = DelayedStatusHost.Children.Count == 0
            ? UiStateFact.Absent("DelayedStatusLabel", UiControlType.Label)
            : UiStateFact.Visible("DelayedStatusLabel", DelayedStatusHost.Children[0].IsEffectivelyVisible, UiControlType.Label);
        var snapshot = new UiStateSnapshot("DelayedStatusScope", _statusOwner, ++_statusRevision, true, [fact]);
        AutomationProperties.SetItemStatus(ShowDelayedStatusButton, snapshot.ToAutomationValue());
        AutomationProperties.SetItemStatus(DelayedStatusScope, snapshot.Stamp);
    }

    private void OnBuildSeriesClick(object? sender, RoutedEventArgs e)
    {
        ClearSeriesError();
        SeriesResult.Content = string.Empty;
        SeriesList.ItemsSource = Array.Empty<string>();
        SeriesProgressBar.Value = 0;

        var mode = ResolveSeriesMode();
        var count = decimal.ToInt32(MixCountSpinner.Value ?? 8);
        var speed = Math.Max(1, (int)Math.Round(MixSpeedSlider.Value));
        var includeDetails = MixShowDetailsCheck.IsChecked == true;
        var useAdvanced = MixAdvancedToggle.IsChecked == true;
        var descending = MixDirectionDescendingRadio.IsChecked == true;

        var seedNumbers = ParseOptionalNumbers(MixInput.Text);
        var seed = seedNumbers.Count > 0 ? seedNumbers[0] : 1;
        var secondSeed = seedNumbers.Count > 1 ? seedNumbers[1] : Math.Min(seed, 0) + 1;

        var values = BuildSeries(mode, seed, secondSeed, count, speed, descending);
        var lines = BuildSeriesLines(values, includeDetails, useAdvanced);

        SeriesList.ItemsSource = includeDetails ? lines : Array.Empty<string>();
        SeriesResult.Content = $"Series[{mode}] count={values.Count} max={values.Max()} min={values.Min()}";
        SeriesProgressBar.Value = 100;
    }

    private void OnClearSeriesClick(object? sender, RoutedEventArgs e)
    {
        MixInput.Text = string.Empty;
        MixResultTextClear();
        MixCountSpinner.Value = 8;
        MixSpeedSlider.Value = 5;
        MixShowDetailsCheck.IsChecked = false;
        MixAdvancedToggle.IsChecked = false;
        MixDirectionAscendingRadio.IsChecked = true;
        MixModeCombo.SelectedIndex = 0;
    }

    private void OnToggleReadOnlyClick(object? sender, RoutedEventArgs e)
    {
        var readOnly = !ReadOnlyStateInput.IsReadOnly;
        ReadOnlyStateInput.IsReadOnly = readOnly;
        CompositeReadOnlyInput.IsReadOnly = readOnly;
        ReadOnlyStateToggleButton.Content = readOnly ? "Make editable" : "Make read-only";
    }

    private void OnDateDiffClick(object? sender, RoutedEventArgs e)
    {
        DateErrorText.Text = string.Empty;
        DateResult.Content = string.Empty;
        DateDiffList.ItemsSource = Array.Empty<string>();

        if (StartDatePicker.SelectedDate is not { } start || EndDatePicker.SelectedDate is not { } end)
        {
            DateErrorText.Text = "Both dates must be selected.";
            return;
        }

        var startDate = start.Date;
        var endDate = end.Date;
        if (endDate < startDate)
        {
            DateErrorText.Text = "End date should be greater than or equal to start date.";
            return;
        }

        var span = endDate - startDate;
        var weeks = span.Days / 7;

        DateResult.Content = $"Date difference = {span.Days} days ({weeks} weeks)";
        DateDiffList.ItemsSource = new List<string>
        {
            $"Start: {startDate:yyyy-MM-dd}",
            $"End: {endDate:yyyy-MM-dd}",
            $"Days: {span.Days}",
            $"Weeks: {weeks}",
            $"Leap: {(DateTime.IsLeapYear(startDate.Year) ? "Start year is leap" : "Start year is not leap")}"
        };
    }

    private void OnHierarchyTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateHierarchySelection();
    }

    private void OnClearTreeSelectionClick(object? sender, RoutedEventArgs e)
    {
        DemoTree.SelectedItem = null;
        UpdateHierarchySelection();
    }

    private void OnBuildGridClick(object? sender, RoutedEventArgs e)
    {
        var requestedRows = ParseInputAsNonNegativeInt(DataGridRowsInput.Text, defaultValue: 8);
        _viewModel.BuildGrid(requestedRows);
    }

    private void OnClearGridClick(object? sender, RoutedEventArgs e)
    {
        _viewModel.ClearGrid();
    }

    private void OnSelectGridRowClick(object? sender, RoutedEventArgs e)
    {
        if (!int.TryParse(DataGridSelectRowInput.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var selectedIndex))
        {
            _viewModel.DataGridErrorText = "Invalid row index.";
            return;
        }

        _viewModel.SelectRowByIndex(selectedIndex);
    }

    private void OnReadCalendarClick(object? sender, RoutedEventArgs e)
    {
        CalendarErrorText.Text = string.Empty;
        UpdateCalendarResultLabel();
    }

    private void OnSetCalendarDateClick(object? sender, RoutedEventArgs e)
    {
        CalendarErrorText.Text = string.Empty;
        if (!DateTime.TryParse(CalendarDateInput.Text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedDate)
            && !DateTime.TryParse(CalendarDateInput.Text, out parsedDate))
        {
            CalendarErrorText.Text = "Invalid date format. Use yyyy-MM-dd.";
            return;
        }

        DemoCalendar.SelectedDate = parsedDate.Date;
        UpdateCalendarResultLabel();
    }

    private void OnClearCalendarDateClick(object? sender, RoutedEventArgs e)
    {
        CalendarErrorText.Text = string.Empty;
        DemoCalendar.SelectedDate = null;
        UpdateCalendarResultLabel();
    }

    private void UpdateHierarchySelection()
    {
        var selectedText = ResolveTreeSelectionText(DemoTree.SelectedItem as TreeViewItem);
        if (selectedText is null)
        {
            HierarchyResultLabel.Content = "No node selected";
            HierarchySelectionList.ItemsSource = Array.Empty<string>();
            return;
        }

        var path = ResolveTreePath(DemoTree.SelectedItem as TreeViewItem);
        HierarchyResultLabel.Content = selectedText;
        var items = BuildHierarchyRows(selectedText, path);
        HierarchySelectionList.ItemsSource = items;
    }

    private static string? ResolveTreeSelectionText(TreeViewItem? selected)
    {
        var header = selected?.Header;
        if (header is null)
        {
            return null;
        }

        return header.ToString();
    }

    private static IReadOnlyList<string> BuildHierarchyRows(string selectedText, IEnumerable<string> path)
    {
        var rows = new List<string> { selectedText, $"Path length: {path.Count()}" };

        var parentPath = path as string[] ?? path.ToArray();
        rows.AddRange(parentPath.Select((node, index) => $"{new string(' ', index * 2)}{node}"));

        return rows;
    }

    private void ClearMathError()
    {
        ErrorText.Text = string.Empty;
    }

    private void ClearSeriesError()
    {
        SeriesErrorText.Text = string.Empty;
    }

    private void UpdateCalendarResultLabel()
    {
        CalendarResultLabel.Content = DemoCalendar.SelectedDate is { } date
            ? $"Selected: {date:yyyy-MM-dd}"
            : "No date selected";
    }

    private void MixResultTextClear()
    {
        SeriesResult.Content = string.Empty;
        SeriesList.ItemsSource = Array.Empty<string>();
        SeriesProgressBar.Value = 0;
    }

    private static string BuildMathResultGcd(IReadOnlyList<long> numbers, out IReadOnlyList<string> stepLines)
    {
        var gcdComputation = GcdCalculator.ComputeGcdWithSteps(numbers);
        stepLines = BuildGcdStepLines(gcdComputation);
        return $"GCD = {gcdComputation.Result}";
    }

    private static string BuildMathResultLcm(IReadOnlyList<long> numbers, out IReadOnlyList<string> stepLines)
    {
        var lcm = ComputeLcmWithSteps(numbers, out var steps);
        stepLines = steps;
        return $"LCM = {lcm}";
    }

    private static string BuildMathResultMin(IReadOnlyList<long> numbers, out IReadOnlyList<string> stepLines)
    {
        var min = ComputeMinWithSteps(numbers, out var steps);
        stepLines = steps;
        return $"MIN = {min}";
    }

    private static IReadOnlyList<string> BuildSeriesLines(IReadOnlyList<long> values, bool includeDetails, bool useAdvanced)
    {
        if (!includeDetails)
        {
            return Array.Empty<string>();
        }

        var lines = new List<string> { useAdvanced ? "Advanced mode on" : "Advanced mode off" };
        for (var i = 0; i < values.Count; i++)
        {
            lines.Add($"v{i + 1}: {values[i]}");
        }

        return lines;
    }

    private static List<long> ParseOptionalNumbers(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return [];
        }

        var values = input.Split(InputSeparators, StringSplitOptions.RemoveEmptyEntries);

        var parsed = new List<long>();
        foreach (var value in values)
        {
            if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            {
                parsed.Add(number);
            }
        }

        return parsed;
    }

    private static IReadOnlyList<long> BuildSeries(
        SeriesMode mode,
        long seed,
        long secondSeed,
        int count,
        int speed,
        bool descending)
    {
        var values = mode switch
        {
            SeriesMode.Reversed => BuildArithmeticSeries(seed, speed, count),
            SeriesMode.Fibonacci => BuildFibonacciSeries(seed, secondSeed, speed, count),
            _ => BuildArithmeticSeries(seed, speed, count)
        };

        if (descending)
        {
            var descendingValues = values.ToArray();
            Array.Reverse(descendingValues);
            return descendingValues;
        }

        return values;
    }

    private static List<long> BuildArithmeticSeries(long seed, int step, int count)
    {
        var list = new List<long>();
        var current = seed;
        for (var i = 0; i < count; i++)
        {
            list.Add(current);
            current += step;
        }

        return list;
    }

    private static List<long> BuildFibonacciSeries(long seed, long secondSeed, int speed, int count)
    {
        var list = new List<long> { seed, secondSeed };
        if (count <= 2)
        {
            return list.Take(count).ToList();
        }

        while (list.Count < count)
        {
            var prev = list[^1];
            var prevPrev = list[^2];
            var next = prev + prevPrev + speed;
            list.Add(next);
        }

        return list.Take(count).ToList();
    }

    private ComputeMode ResolveComputeMode()
    {
        var selectedText = OperationCombo.SelectedItem as string ?? OperationCombo.SelectedItem?.ToString();

        return selectedText?.Trim().ToUpperInvariant() switch
        {
            "LCM" => ComputeMode.Lcm,
            "MIN" => ComputeMode.Min,
            _ => ComputeMode.Gcd
        };
    }

    private SeriesMode ResolveSeriesMode()
    {
        var selectedText = MixModeCombo.SelectedItem as string ?? MixModeCombo.SelectedItem?.ToString() ?? "Arithmetic";

        return selectedText.Trim() switch
        {
            "Reversed" => SeriesMode.Reversed,
            "Fibonacci" => SeriesMode.Fibonacci,
            _ => SeriesMode.Arithmetic
        };
    }

    private static IEnumerable<string> ResolveTreePath(TreeViewItem? node)
    {
        if (node is null)
        {
            return Array.Empty<string>();
        }

        var path = new List<string>();
        var parent = node.Parent as TreeViewItem;
        while (parent is not null)
        {
            path.Add(parent.Header?.ToString() ?? "");
            parent = parent.Parent as TreeViewItem;
        }

        path.Reverse();
        path.Add(node.Header?.ToString() ?? string.Empty);
        return path.Where(static segment => !string.IsNullOrWhiteSpace(segment));
    }

    private static string BuildHistoryEntry(ComputeMode mode, IReadOnlyList<long> numbers, string resultText, bool useAbsoluteValues, bool showSteps)
    {
        return $"{mode.ToString().ToUpperInvariant()} | Input: {string.Join(' ', numbers)} | Result: {resultText} | Absolute: {(useAbsoluteValues ? "On" : "Off")} | Steps: {(showSteps ? "On" : "Off")}";
    }

    private static int ParseInputAsNonNegativeInt(string? text, int defaultValue)
    {
        if (int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            return Math.Max(1, value);
        }

        return defaultValue;
    }

    private void ApplyCurrentHistoryFilter()
    {
        var historyToShow = string.IsNullOrWhiteSpace(_historyFilter)
            ? _computationHistory.ToList()
            : _computationHistory.Where(item => item.Contains(_historyFilter, StringComparison.OrdinalIgnoreCase)).ToList();

        HistoryList.ItemsSource = historyToShow;
    }

    private void UpdateModeLabel(ComputeMode mode, bool useAbsoluteValues, bool showSteps)
    {
        var modeText = mode switch
        {
            ComputeMode.Lcm => "LCM",
            ComputeMode.Min => "MIN",
            _ => "GCD"
        };

        ModeLabel.Content = $"Mode: {modeText} | Absolute: {(useAbsoluteValues ? "On" : "Off")} | Steps: {(showSteps ? "On" : "Off")}";
    }

    private static long ComputeMinWithSteps(IReadOnlyList<long> numbers, out IReadOnlyList<string> stepLines)
    {
        var lines = new List<string>();
        var min = numbers[0];

        lines.Add($"Input: {string.Join(", ", numbers)}");
        for (var i = 1; i < numbers.Count; i++)
        {
            var current = numbers[i];
            if (current < min)
            {
                lines.Add($"Step {i}: min changed from {min} to {current}");
                min = current;
            }
            else
            {
                lines.Add($"Step {i}: keep {min} over {current}");
            }
        }

        lines.Add($"Minimum = {min}");
        stepLines = lines;
        return min;
    }

    private static long ComputeLcmWithSteps(IReadOnlyList<long> numbers, out IReadOnlyList<string> stepLines)
    {
        if (numbers.Count == 0)
        {
            throw new ArgumentException("At least one number is required.", nameof(numbers));
        }

        if (numbers.All(number => number == 0))
        {
            throw new ArgumentException("LCM is undefined for all zeros.");
        }

        var lines = new List<string>();
        var current = numbers[0];
        lines.Add($"Input: {string.Join(", ", numbers)}");

        for (var i = 1; i < numbers.Count; i++)
        {
            var next = numbers[i];
            lines.Add($"Step {i}: lcm({current}, {next})");

            if (current == 0 || next == 0)
            {
                lines.Add("  One value is 0, so lcm is 0.");
                current = 0;
                continue;
            }

            var pairGcd = GcdCalculator.ComputeGcd(current, next);
            if (pairGcd == 0)
            {
                throw new ArgumentException("LCM is undefined for all zeros.");
            }

            var pairLcm = checked(Math.Abs(current / pairGcd) * Math.Abs(next));
            lines.Add($"  gcd({current}, {next}) = {pairGcd}");
            lines.Add($"  lcm({current}, {next}) = {pairLcm}");
            current = pairLcm;
        }

        stepLines = lines;
        return current;
    }

    private static bool TryParseNumbers(string? input, bool useAbsoluteValues, out IReadOnlyList<long> numbers, out string errorMessage)
    {
        var parsed = new List<long>();
        errorMessage = string.Empty;
        numbers = parsed;

        if (string.IsNullOrWhiteSpace(input))
        {
            errorMessage = "Provide at least one integer.";
            numbers = Array.Empty<long>();
            return false;
        }

        var tokens = input.Split(InputSeparators, StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            if (!long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                errorMessage = $"Invalid integer: {token}";
                numbers = Array.Empty<long>();
                return false;
            }

            parsed.Add(useAbsoluteValues ? Math.Abs(value) : value);
        }

        if (parsed.Count == 0)
        {
            errorMessage = "Provide at least one integer.";
            numbers = Array.Empty<long>();
            return false;
        }

        numbers = parsed;
        return true;
    }

    private static IReadOnlyList<string> BuildGcdStepLines(GcdComputationResult computation)
    {
        var lines = new List<string>();

        for (var i = 0; i < computation.PairComputations.Count; i++)
        {
            var pair = computation.PairComputations[i];
            lines.Add($"Step {i + 1}: gcd({pair.Left}, {pair.Right}) = {pair.Result}");

            if (pair.Steps.Count == 0)
            {
                lines.Add("  No Euclidean divisions required.");
                continue;
            }

            foreach (var step in pair.Steps)
            {
                lines.Add($"  {step.Dividend} = {step.Divisor} * {step.Quotient} + {step.Remainder}");
            }
        }

        return lines;
    }

    private sealed class CommitFocusTextBox(Action onFocusRefused) : TextBox
    {
        protected override Type StyleKeyOverride => typeof(TextBox);

        protected override global::Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Peer(this);
        private void RefuseUiaFocus() => onFocusRefused();

        private sealed class Peer(CommitFocusTextBox owner) : global::Avalonia.Automation.Peers.TextBoxAutomationPeer(owner)
        {
            protected override void SetFocusCore() => owner.RefuseUiaFocus();
        }
    }

}
