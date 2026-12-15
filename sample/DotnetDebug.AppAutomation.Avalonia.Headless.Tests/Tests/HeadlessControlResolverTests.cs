using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using AppAutomation.Abstractions;
using AppAutomation.Avalonia.Headless.Automation;
using AppAutomation.Avalonia.Headless.Session;
using AppAutomation.Recorder.Avalonia;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DotnetDebug.AppAutomation.Authoring.Pages;
using DotnetDebug.AppAutomation.TestHost;
using Eremex.AvaloniaUI.Controls.Editors;
using Eremex.AvaloniaUI.Controls.Editors.Visuals;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.Avalonia.Headless.Tests.Tests.UIAutomationTests;

public sealed class HeadlessControlResolverTests
{
    [Test]
    [Arguments("en-US")]
    [Arguments("ru-RU")]
    [NotInParallel("DesktopUi")]
    public async Task RecorderReplaysExactSpinEditorInputAfterDisplayFormatting(string cultureName)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var result = HeadlessRuntime.Dispatch(() =>
        {
            var window = session.MainWindow;
            var previousCulture = CultureInfo.CurrentCulture;
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            try
            {
                const decimal expected = 12.3456m;
                var enteredText = expected.ToString(culture);
                var price = new PriceValue { Amount = 1m };
                var editor = new SpinEditor
                {
                    Mask = "############################0.############################",
                    MaskCulture = culture,
                    MaskUseAsDisplayFormat = false,
                    DisplayFormatString = "F2",
                    ShowEditorButtons = false
                };
                editor.Bind(SpinEditor.ValueProperty, new Binding(nameof(PriceValue.Amount))
                {
                    Source = price,
                    Mode = BindingMode.TwoWay
                });
                var outside = new TextBox();
                window.Content = new StackPanel { Children = { editor, outside } };
                window.Show();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                CultureInfo.CurrentCulture = culture;

                var input = editor.GetVisualDescendants().OfType<TextBox>().Single();
                AutomationProperties.SetAutomationId(input, "TestPrice_Input");
                using var recorder = (RecorderSession)AppAutomationRecorder.Attach(window, new() { ShowOverlay = false });
                recorder.Start();
                EnterAndCommit(enteredText);
                var committed = (editor.Value, price.Amount, input.Text);
                recorder.Stop();
                var step = recorder.StepJournal.Single();

                const string prefix = "Page.EnterText(static page => page.TestPrice_Input, ";
                if (!step.Preview.StartsWith(prefix, StringComparison.Ordinal) || !step.Preview.EndsWith(");", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Unexpected recorded command: {step.Preview}");
                var replayText = JsonSerializer.Deserialize<string>(step.Preview[prefix.Length..^2])!;
                price.Amount = 1m;
                var reset = editor.Value;
                EnterAndCommit(replayText);
                return (enteredText, committed, step.Preview, reset, Replayed: (editor.Value, price.Amount));

                void EnterAndCommit(string text)
                {
                    input.Focus();
                    Dispatcher.UIThread.RunJobs();
                    CultureInfo.CurrentCulture = culture;
                    window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                    window.KeyRelease(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
                    CultureInfo.CurrentCulture = culture;
                    window.KeyTextInput(text);
                    outside.Focus(); // Commit immediately, before Recorder's debounce.
                }
            }
            finally
            {
                CultureInfo.CurrentCulture = previousCulture;
            }
        });

        await Assert.That(result.committed.Value).IsEqualTo(12.3456m);
        await Assert.That(result.committed.Amount).IsEqualTo(12.3456m);
        await Assert.That(result.committed.Text).IsEqualTo(12.3456m.ToString("F2", CultureInfo.GetCultureInfo(cultureName)));
        await Assert.That(result.Preview).IsEqualTo($"Page.EnterText(static page => page.TestPrice_Input, \"{result.enteredText}\");");
        await Assert.That(result.reset).IsEqualTo(1m);
        await Assert.That(result.Replayed.Value).IsEqualTo(12.3456m);
        await Assert.That(result.Replayed.Amount).IsEqualTo(12.3456m);
    }

    private sealed class PriceValue : AvaloniaObject
    {
        public static readonly StyledProperty<decimal?> AmountProperty = AvaloniaProperty.Register<PriceValue, decimal?>(nameof(Amount));

        public decimal? Amount
        {
            get => GetValue(AmountProperty);
            set => SetValue(AmountProperty, value);
        }
    }

    [Test]
    [Arguments("template")]
    [Arguments("binding")]
    [Arguments("strings")]
    [Arguments("content-template")]
    [NotInParallel("DesktopUi")]
    public async Task StandardComboBoxSelectsAndReadsTheDisplayedCaption(string presentation)
    {
        const string target = "Second visible choice";
        Window? window = null;
        using var session = DesktopAppSession.Launch(new global::AppAutomation.Session.Contracts.HeadlessAppLaunchOptions
        {
            CreateMainWindow = () =>
            {
                var combo = new ComboBox { SelectedIndex = 0 };
                global::Avalonia.Automation.AutomationProperties.SetAutomationId(combo, "CaptionCombo");
                var choices = new[] { new CaptionChoice(1, "First visible choice"), new CaptionChoice(2, target) };
                combo.ItemsSource = presentation == "strings" ? choices.Select(choice => choice.Label).ToArray() : choices;
                var binding = new global::Avalonia.Data.Binding(nameof(CaptionChoice.Label));
                if (presentation == "binding")
                    combo.DisplayMemberBinding = binding;
                if (presentation == "template")
                    combo.ItemTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<CaptionChoice>((_, _) =>
                        new TextBlock { [!TextBlock.TextProperty] = binding });
                if (presentation == "content-template")
                    combo.ItemsSource = choices.Select(value => new ComboBoxItem
                    {
                        Content = value,
                        ContentTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<CaptionChoice>((_, _) =>
                            new TextBlock { [!TextBlock.TextProperty] = binding })
                    }).ToArray();
                return window = new Window { Width = 420, Height = 280, Content = combo };
            },
            DisposeCallback = () => HeadlessRuntime.Dispatch(() => window?.Close())
        });
        var comboBox = HeadlessRuntime.Dispatch(() =>
        {
            session.MainWindow.Show();
            session.MainWindow.UpdateLayout();
            return (ComboBox)session.MainWindow.Content!;
        });
        var page = new CaptionComboPage(new HeadlessControlResolver(session.MainWindow));
        page.SelectComboItem(static page => page.Choice, target);
        await Assert.That(page.Choice.SelectedItem?.Text).IsEqualTo(target);
        await Assert.That(HeadlessRuntime.Dispatch(() => comboBox.SelectedItem is CaptionChoice { Code: 2 }
            || comboBox.SelectedItem is ComboBoxItem { Content: CaptionChoice { Code: 2 } }
            || comboBox.SelectedItem is string label && label == target)).IsTrue();
    }

    private sealed record CaptionChoice(int Code, string Label);

    private sealed class CaptionComboPage(IUiControlResolver resolver) : UiPage(resolver)
    {
        public IComboBoxControl Choice => Resolve<IComboBoxControl>(new UiControlDefinition("Choice", UiControlType.ComboBox, "CaptionCombo"));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [NotInParallel("DesktopUi")]
    public async Task ClosedMultiSelectReadsNativeSelectionWithoutOpeningThePopup(bool filter)
    {
        const string root = "ClosedChoices";
        var values = new[] { new CaptionChoice(1, "Alpha"), new CaptionChoice(2, "Beta; extra"), new CaptionChoice(3, "Gamma") };
        var opened = 0;
        Window? window = null;
        using var session = DesktopAppSession.Launch(new global::AppAutomation.Session.Contracts.HeadlessAppLaunchOptions
        {
            CreateMainWindow = () =>
            {
                window = new Window
                {
                    Width = 420, Height = 280, Content = new StackPanel { Children = { CreateEditor(values[..2]) } }
                };
                window.DataTemplates.Add(new global::Avalonia.Controls.Templates.FuncDataTemplate<CaptionChoice>((choice, _) =>
                    new StackPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = choice?.Label },
                            new StackPanel { IsVisible = false, Children = { new TextBlock { Text = "Hidden label" } } }
                        }
                    }));
                return window;
            },
            DisposeCallback = () => HeadlessRuntime.Dispatch(() => window?.Close())
        });
        var panel = HeadlessRuntime.Dispatch(() =>
        {
            session.MainWindow.Show();
            session.MainWindow.UpdateLayout();
            return (StackPanel)session.MainWindow.Content!;
        });
        IUiControlResolver resolver = new HeadlessControlResolver(session.MainWindow);
        resolver = filter
            ? resolver.WithComboBoxFilter("Choices", ComboBoxFilterParts.ByAutomationIds(root, "ClosedOpen", "ClosedItems", "ClosedApply"))
            : resolver.WithMultiSelect("Choices", MultiSelectParts.ByAutomationIds(root, "ClosedOpen", "ClosedItems", "ClosedApply")
                with { DisplayValueLocator = "ClosedDisplay" });

        IMultiSelectControl Resolve() => filter
            ? resolver.Resolve<IComboBoxFilterControl>(new UiControlDefinition("Choices", UiControlType.ComboBoxFilter, root))
            : resolver.Resolve<IMultiSelectControl>(new UiControlDefinition("Choices", UiControlType.MultiSelect, root));

        await Assert.That(Resolve().SelectedItems).IsEquivalentTo(["Alpha", "Beta; extra"]);
        HeadlessRuntime.Dispatch(() =>
        {
            panel.Children[0] = CreateEditor([values[2]]);
            session.MainWindow.UpdateLayout();
        });
        await Assert.That(Resolve().SelectedItems).IsEquivalentTo(["Gamma"]);
        HeadlessRuntime.Dispatch(() =>
            ((Eremex.AvaloniaUI.Controls.Editors.ComboBoxEditor)panel.Children[0]).SelectedItems = Array.Empty<CaptionChoice>());
        await Assert.That(Resolve().SelectedItems).IsEmpty();
        HeadlessRuntime.Dispatch(() =>
        {
            object[] content =
            [
                new ComboBoxItem { Content = "Plain content" },
                new ComboBoxItem
                {
                    Content = values[1],
                    ContentTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<CaptionChoice>((_, _) =>
                        new TextBlock { Text = "Templated content" })
                }
            ];
            panel.Children[0] = CreateEditor(content, content);
            session.MainWindow.UpdateLayout();
        });
        await Assert.That(Resolve().SelectedItems).IsEquivalentTo(["Plain content", "Templated content"]);
        HeadlessRuntime.Dispatch(() =>
        {
            panel.Children[0] = CreateEditor([values[0]], values);
            session.MainWindow.UpdateLayout();
        });
        await Assert.That(Resolve().SelectedItems).IsEquivalentTo(["Alpha"]);
        HeadlessRuntime.Dispatch(() =>
        {
            object[] content = [new object()];
            panel.Children[0] = CreateEditor(content, content);
            session.MainWindow.UpdateLayout();
        });
        await Assert.That(() => Resolve().SelectedItems).Throws<NotSupportedException>();
        await Assert.That(opened).IsEqualTo(0);

        Eremex.AvaloniaUI.Controls.Editors.ComboBoxEditor CreateEditor(object[] selected, object[]? source = null)
        {
            var editor = new Eremex.AvaloniaUI.Controls.Editors.ComboBoxEditor
            {
                ItemsSource = source ?? values, DisplayMember = source is null ? nameof(CaptionChoice.Label) : string.Empty,
                SelectionMode = Eremex.AvaloniaUI.Controls.Editors.ItemSelectionMode.Multiple,
                Watermark = "Choose values", IsTextEditable = !filter, SelectedItems = selected.ToList()
            };
            if (filter) editor.DisplayTextConverter = new FilterCaptionConverter();
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(editor, root);
            editor.PropertyChanged += (_, change) =>
            {
                if (change.Property == Eremex.AvaloniaUI.Controls.Editors.PopupEditor.IsPopupOpenProperty && editor.IsPopupOpen)
                    opened++;
            };
            return editor;
        }
    }

    private sealed class FilterCaptionConverter : global::Avalonia.Data.Converters.IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => "Filter title";
        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task RecorderCapturesEffectiveGridRowSelectionAfterControlAndShiftClicks()
    {
        using var session = LaunchGridRowSetFixture(includeFilteredDuplicate: true);
        var catalog = new GridAutomationCatalog().Add(GridAutomationDefinition.ByAutomationIds(
                "ArmComplexDataGridControl", "ArmComplexDataGridControl", "ArmComplexDataGridControl")
            .WithColumns(GridColumnDefinition.Auto("Key")).IdentifyRowsBy("Key"));

        var captured = HeadlessRuntime.Dispatch(() =>
        {
            var window = session.MainWindow;
            window.Show();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var grid = ((Panel)window.Content!).Children.OfType<DataGrid>().Single();
            using var recorder = new RecorderSession(window, new AppAutomationRecorderOptions
            { ShowOverlay = false, GridAutomation = catalog });
            recorder.Start();
            Click("ROW-01", RawInputModifiers.None);
            var single = recorder.StepJournal.Single().Preview;
            Click("ROW-03", RawInputModifiers.Control, captureDuringPress: true);
            var control = recorder.StepJournal.Single().Preview;
            Click("ROW-04", RawInputModifiers.Shift);
            var shift = recorder.StepJournal.Single().Preview;
            var actual = grid.SelectedItems.Cast<object>().Select(static item => item.ToString()!).ToArray();
            Click("ROW-02", RawInputModifiers.None);
            var collapse = recorder.StepJournal.Single().Preview;
            Click("ROW-02", RawInputModifiers.None);
            var open = recorder.StepJournal.Single().Preview;
            return (single, control, shift, actual, collapse, open);

            void Click(string key, RawInputModifiers modifiers, bool captureDuringPress = false)
            {
                var row = grid.GetVisualDescendants().OfType<DataGridRow>()
                    .Single(candidate => candidate.DataContext?.ToString() == key);
                var point = row.TranslatePoint(new Point(30, row.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left, modifiers);
                if (captureDuringPress) _ = recorder.ExportPreview();
                window.MouseUp(point, MouseButton.Left, modifiers);
                Dispatcher.UIThread.RunJobs();
            }
        });

        await Assert.That(captured.single).Contains("Page.SelectGridRow(");
        await Assert.That(captured.control).Contains("Page.SelectGridRows(");
        await Assert.That(captured.control).Contains("ROW-01");
        await Assert.That(captured.control).Contains("ROW-03");
        await Assert.That(captured.control).DoesNotContain("ROW-02");
        await Assert.That(captured.shift).Contains("Page.SelectGridRows(");
        foreach (var key in captured.actual) await Assert.That(captured.shift).Contains(key);
        await Assert.That(System.Text.RegularExpressions.Regex.Matches(captured.shift, "GridRowSelector.ByCell").Count)
            .IsEqualTo(captured.actual.Length);
        await Assert.That(captured.collapse).Contains("Page.SelectGridRows(");
        await Assert.That(captured.open).Contains("Page.OpenGridRow(");
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task GridRowSetUsesTheCompleteNativeSelection()
    {
        using var session = LaunchGridRowSetFixture();
        var catalog = new GridAutomationCatalog().Add(GridAutomationDefinition.ByAutomationIds(
                "ArmComplexDataGridControl", "ArmComplexDataGridControl", "ArmComplexDataGridControl")
            .WithColumns(GridColumnDefinition.Auto("Key").ReadIdentityFromRow(GridRowAutomationProperty.Name))
            .IdentifyRowsBy("Key"));
        var page = new MainWindowPage(new HeadlessControlResolver(session.MainWindow).WithGridAutomation(catalog));
        var a = GridRowSelector.ByCell("Key", "ROW-02");
        var b = GridRowSelector.ByCell("Key", "ROW-12");
        var c = GridRowSelector.ByCell("Key", "ROW-14");
        var native = HeadlessRuntime.Dispatch(() =>
        {
            session.MainWindow.Show();
            session.MainWindow.UpdateLayout();
            return ((Panel)session.MainWindow.Content!).Children.OfType<DataGrid>().Single();
        });

        page.SelectGridRows(static candidate => candidate.ArmComplexDataGridControl, [a, b]);
        page.WaitUntilSelectedGridRowsEqual(static candidate => candidate.ArmComplexDataGridControl, [b, a]);
        await Assert.That(Selection()).IsEqualTo("ROW-02,ROW-12");
        var mismatch = Assert.Throws<TimeoutException>(() => page.WaitUntilSelectedGridRowsEqual(
            static candidate => candidate.ArmComplexDataGridControl, [b, c], timeoutMs: 250));
        await Assert.That(mismatch!.Message).Contains("Missing: [Key='ROW-14']");
        await Assert.That(mismatch.Message).Contains("extra: [Key='ROW-02']");
        Assert.Throws<InvalidOperationException>(() => page.SelectGridRows(static candidate => candidate.ArmComplexDataGridControl, [a, a]));
        Assert.Throws<InvalidOperationException>(() => page.SelectGridRows(static candidate => candidate.ArmComplexDataGridControl,
            [c, GridRowSelector.ByCell("Key", "MISSING")]));
        await Assert.That(Selection()).IsEqualTo("ROW-02,ROW-12");
        HeadlessRuntime.Dispatch(() => native.CollectionView.Filter = static item => item?.ToString() != "ROW-14");
        var beforeFilteredRequest = Selection();
        Assert.Throws<InvalidOperationException>(() =>
            page.SelectGridRows(static candidate => candidate.ArmComplexDataGridControl, [b, c]));
        await Assert.That(Selection()).IsEqualTo(beforeFilteredRequest);
        HeadlessRuntime.Dispatch(() => native.CollectionView.Filter = null);
        page.SelectGridRows(static candidate => candidate.ArmComplexDataGridControl, [c, b]);
        await Assert.That(Selection()).IsEqualTo("ROW-12,ROW-14");
        page.SelectGridRows(static candidate => candidate.ArmComplexDataGridControl, []);
        await Assert.That(Selection()).IsEmpty();

        string Selection() => HeadlessRuntime.Dispatch(() =>
            string.Join(",", native.SelectedItems.Cast<object>().Select(static item => item.ToString()).Order()));
    }

    private static DesktopAppSession LaunchGridRowSetFixture(bool includeFilteredDuplicate = false)
    {
        Window? window = null;
        return DesktopAppSession.Launch(new global::AppAutomation.Session.Contracts.HeadlessAppLaunchOptions
        {
            CreateMainWindow = () => window = new Window
            {
                Width = 520, Height = 360,
                Content = global::DotnetDebug.Avalonia.GridRowSetFixture.CreateContent(includeFilteredDuplicate)
            },
            DisposeCallback = () => HeadlessRuntime.Dispatch(() => window?.Close())
        });
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [NotInParallel("DesktopUi")]
    public async Task StandaloneComboAppliesTypedValueAndCloses(bool alreadyOpen)
    {
        using var session = DesktopAppSession.Launch(new global::AppAutomation.Session.Contracts.HeadlessAppLaunchOptions
        {
            CreateMainWindow = static () => new Window
            {
                Width = 520,
                Height = 360,
                Content = global::DotnetDebug.Avalonia.LocalComboBoxFixture.CreateContent()
            }
        });
        var lookups = new List<string>();
        var page = new LocalComboBoxPage(new HeadlessControlResolver(session.MainWindow), lookups.Add);
        var opened = 0;
        var lookupsBeforeOpen = 0;
        var editor = HeadlessRuntime.Dispatch(() =>
        {
            session.MainWindow.Show();
            session.MainWindow.UpdateLayout();
            session.MainWindow.Dispatcher.RunJobs();
            var combo = session.MainWindow.GetVisualDescendants()
                .OfType<Eremex.AvaloniaUI.Controls.Editors.ComboBoxEditor>().Single();
            if (alreadyOpen)
            {
                (combo.RealEditor as Control)?.Focus();
                combo.IsPopupOpen = true;
                session.MainWindow.Dispatcher.RunJobs();
            }
            combo.PropertyChanged += (_, change) =>
            {
                if (change.Property == Eremex.AvaloniaUI.Controls.Editors.PopupEditor.IsPopupOpenProperty && combo.IsPopupOpen)
                {
                    opened++;
                    lookupsBeforeOpen = lookups.Count(static id => id == "LocalChoice_Results");
                }
            };
            return combo;
        });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            page.SelectComboItem(static candidate => candidate.Choice, "Вариант B");
        }
        finally
        {
            Console.WriteLine($"Standalone ComboBox: {watch.ElapsedMilliseconds}ms; {string.Join(", ", lookups)}; " +
                HeadlessRuntime.Dispatch(() => $"selected={editor.SelectedItem}; value={editor.EditorValue}; open={editor.IsPopupOpen}"));
        }
        await Assert.That(HeadlessRuntime.Dispatch(() => editor.EditorValue)).IsEqualTo(
            global::DotnetDebug.Avalonia.LocalComboBoxFixture.Choice.Second);
        await Assert.That(HeadlessRuntime.Dispatch(() => editor.SelectedItem is
            global::DotnetDebug.Avalonia.LocalComboBoxFixture.Option { Value: global::DotnetDebug.Avalonia.LocalComboBoxFixture.Choice.Second }))
            .IsTrue();
        await Assert.That(HeadlessRuntime.Dispatch(() => editor.IsPopupOpen)).IsFalse();
        await Assert.That(page.Applied.Text).IsEqualTo("Second");
        await Assert.That(opened).IsEqualTo(alreadyOpen ? 0 : 1);
        await Assert.That(lookupsBeforeOpen).IsEqualTo(0);

        page.Choice.Expand();
        await Assert.That(HeadlessRuntime.Dispatch(() => editor.IsPopupOpen)).IsTrue();
        await Assert.That(page.Choice.Items.Select(item => item.Text).ToArray()).IsEquivalentTo(["Вариант A", "Вариант B"]);

        HeadlessRuntime.Dispatch(() =>
        {
            editor.IsPopupOpen = false;
            editor.Dispatcher.RunJobs();
            editor.ItemsSource = new[] { new global::DotnetDebug.Avalonia.LocalComboBoxFixture.Option(
                "Вариант A", global::DotnetDebug.Avalonia.LocalComboBoxFixture.Choice.First) };
            editor.Dispatcher.RunJobs();
        });
        page.Choice.Expand();
        await Assert.That(HeadlessRuntime.Dispatch(() => editor.IsPopupOpen)).IsTrue();
        await Assert.That(page.Choice.Items.Select(item => item.Text).ToArray()).IsEquivalentTo(["Вариант A"]);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [NotInParallel("DesktopUi")]
    public async Task GroupedNativeHeadersReadFullParentPathThroughTheConfiguredResolver(bool avaloniaGrid)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var rows = new[] { new HeaderContractRow("First", "42", 500), new HeaderContractRow("Second", "42", 1200) };
        void SetRows(Control control, HeaderContractRow[] items)
        {
            if (control is DataGrid native)
            {
                var view = new global::Avalonia.Collections.DataGridCollectionView(items);
                view.GroupDescriptions.Add(new global::Avalonia.Collections.DataGridPathGroupDescription("Customer"));
                view.GroupDescriptions.Add(new global::Avalonia.Collections.DataGridPathGroupDescription("Order"));
                native.ItemsSource = view;
            }
            else if (control is Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl custom)
            {
                custom.ItemsSource = items;
                custom.ExpandAllGroups();
            }
        }
        var grid = HeadlessRuntime.Dispatch(() =>
        {
            Control control;
            if (avaloniaGrid)
            {
                var native = new DataGrid { Width = 720, Height = 360, AutoGenerateColumns = false };
                foreach (var field in new[] { "Customer", "Order", "Quantity" })
                    native.Columns.Add(new DataGridTextColumn
                    {
                        Header = field,
                        Binding = new global::Avalonia.Data.Binding(field)
                    });
                control = native;
            }
            else
            {
                var custom = new Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl
                { Width = 720, Height = 360, AutoGenerateColumns = false, AutoExpandAllGroups = true, ShowGroupPanel = false };
                custom.Columns.Add(new Eremex.AvaloniaUI.Controls.DataGrid.GridColumn
                { FieldName = "Customer", Header = "Контрагент", SortIndex = 0, SortDirection = System.ComponentModel.ListSortDirection.Ascending });
                custom.Columns.Add(new Eremex.AvaloniaUI.Controls.DataGrid.GridColumn
                { FieldName = "Order", Header = "Номер заказа", SortIndex = 1, SortDirection = System.ComponentModel.ListSortDirection.Ascending });
                custom.Columns.Add(new Eremex.AvaloniaUI.Controls.DataGrid.GridColumn { FieldName = "Quantity", Header = "Количество", BandName = "VolumePlan" });
                custom.Columns.Add(new Eremex.AvaloniaUI.Controls.DataGrid.GridColumn { FieldName = "OtherQuantity", Header = "Количество", BandName = "CostPlan" });
                foreach (var name in new[] { "Volume", "Cost" })
                {
                    var band = new Eremex.AvaloniaUI.Controls.DataGrid.GridBand { BandName = name, Header = name };
                    band.Bands.Add(new Eremex.AvaloniaUI.Controls.DataGrid.GridBand { BandName = name + "Plan", Header = "План" });
                    custom.Bands.Add(band);
                }
                custom.CustomGroupValueDisplayText += (_, e) => e.DisplayText = $"{e.Column.Header}: {e.Value}";
                custom.GroupCount = 2;
                control = custom;
            }
            SetRows(control, rows);
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(control, "HeaderContractGrid");
            session.MainWindow.Content = control;
            session.MainWindow.Show();
            session.MainWindow.UpdateLayout();
            session.MainWindow.UpdateLayout();
            return control;
        });
        var catalog = new GridAutomationCatalog().Add(GridAutomationDefinition.ByAutomationIds(
                "HeaderContractGrid", "HeaderContractGrid", "HeaderContractGrid")
            .WithColumns(GridColumnDefinition.Map("CustomerLogical").FromField("Customer"),
                GridColumnDefinition.Map("Order").FromField("Order"), GridColumnDefinition.Map("Quantity").FromField("Quantity"))
            .IdentifyRowsBy("CustomerLogical", "Order"));
        var resolved = new HeadlessControlResolver(session.MainWindow).WithGridAutomation(catalog)
            .Resolve<IGridControl>(new UiControlDefinition("HeaderContractGrid", UiControlType.Grid, "HeaderContractGrid"));
        var address = GridHeaderSelector.Group("CustomerLogical", "Second").ThenGroup("Order", "42");
        string[] groupFields = ["CustomerLogical", "Order"];
        var availableHeader = GridHeaderKeyReader.CaptureFirst(resolved, groupFields);
        var recordedSecond = GridHeaderKeyReader.Capture(resolved, groupFields, 1, 2);
        await Assert.That(recordedSecond).IsEqualTo(address);
        await Assert.That(GridValueReader.ReadHeaderText(resolved, GridHeaderSelector.Column("Quantity")))
            .IsEqualTo(avaloniaGrid ? "Quantity" : "Количество");
        await Assert.That(GridValueReader.ReadHeaderText(resolved, address)).IsEqualTo(avaloniaGrid ? "42" : "Номер заказа: 42");
        HeadlessRuntime.Dispatch(() =>
        {
            SetRows(grid, [new HeaderContractRow("Second", "42", 1500), new HeaderContractRow("First", "42", 750)]);
            session.MainWindow.UpdateLayout();
        });
        var display = GridValueReader.ReadHeaderText(resolved, address);
        await Assert.That(avaloniaGrid ? display : TextValue.AfterFirstSeparator(display, ":")).IsEqualTo("42");
        await Assert.That(GridValueReader.ReadHeaderText(resolved, availableHeader)).IsEqualTo(avaloniaGrid ? "42" : "Номер заказа: 42");
        var nativeAddress = GridHeaderSelector.Group("Customer", "Second").ThenGroup("Order", "42");
        await Assert.That(GridHeaderSelector.FromAutomationValue(nativeAddress.ToAutomationValue())).IsEqualTo(nativeAddress);
        var unconfigured = new HeadlessControlResolver(session.MainWindow)
            .Resolve<IGridControl>(new UiControlDefinition("HeaderContractGrid", UiControlType.Grid, "HeaderContractGrid"));
        await Assert.That(GridValueReader.ReadCellNumber(unconfigured, GridRowSelector.ByCell("Customer", "Second").AndCell("Order", "42"), "Quantity"))
            .IsEqualTo(1500d);
        if (!avaloniaGrid)
        {
            await Assert.That(GridValueReader.ReadHeaderText(resolved, GridHeaderSelector.Band("Volume").ThenBand("VolumePlan"))).IsEqualTo("План");
            await Assert.That(GridValueReader.ReadHeaderText(resolved, GridHeaderSelector.Band("Cost").ThenBand("CostPlan"))).IsEqualTo("План");
            var row = GridRowSelector.ByCell("CustomerLogical", "Second").AndCell("Order", "42");
            await Assert.That(GridValueReader.ReadCellNumber(resolved, row, "Quantity")).IsEqualTo(1500d);
            await Assert.That(GridValueReader.ReadCellNumber(resolved, row, "OtherQuantity")).IsEqualTo(3000d);
            HeadlessRuntime.Dispatch(() =>
            {
                var headers = grid.GetVisualDescendants()
                    .OfType<Eremex.AvaloniaUI.Controls.DataGrid.Visuals.DataGridGroupRowControl>()
                    .Where(static header => header.IsEffectivelyVisible)
                    .OrderBy(header => header.TranslatePoint(default, grid)?.Y).ToArray();
                var target = headers.Last(static header => header.Level == 1);
                global::Avalonia.Automation.AutomationProperties.SetItemStatus(target, nativeAddress.ToAutomationValue());
                global::Avalonia.Automation.AutomationProperties.SetName(target, "Заказ: 42");
                foreach (var parent in headers.Where(static header => header.Level == 0)) parent.IsVisible = false;
            });
            await Assert.That(GridValueReader.ReadHeaderText(resolved, address)).IsEqualTo("Заказ: 42");
            await Assert.That(GridValueReader.ReadHeaderText(unconfigured, nativeAddress)).IsEqualTo("Заказ: 42");
        }

        // Another database: neither the recorded order nor its parent exists.
        var newRows = new[] { new HeaderContractRow("Other", "RU-other-1", 3100), new HeaderContractRow("Else", "RU-other-2", 4700) };
        HeadlessRuntime.Dispatch(() =>
        {
            // Remove the preceding synthetic publication before reusing native containers with other data.
            foreach (var header in grid.GetVisualDescendants().OfType<Eremex.AvaloniaUI.Controls.DataGrid.Visuals.DataGridGroupRowControl>())
            {
                header.ClearValue(global::Avalonia.Automation.AutomationProperties.ItemStatusProperty);
                header.ClearValue(global::Avalonia.Automation.AutomationProperties.NameProperty);
                header.ClearValue(Visual.IsVisibleProperty);
            }
            SetRows(grid, newRows);
            session.MainWindow.UpdateLayout();
        });
        var newHeader = GridHeaderKeyReader.Capture(resolved, groupFields, 0, 2);
        var newSecond = GridHeaderKeyReader.Capture(resolved, groupFields, 1, 2, distinctFrom: [newHeader]);
        await Assert.That(new[] { newHeader.Path.Last().Value!, newSecond.Path.Last().Value! })
            .IsEquivalentTo(["RU-other-1", "RU-other-2"]);
        Assert.Throws<InvalidOperationException>(() => GridHeaderKeyReader.Capture(resolved, groupFields, 0, 2, distinctFrom: [newHeader]));
        Assert.Throws<InvalidOperationException>(() => GridHeaderKeyReader.Capture(resolved, groupFields, 0, 1));
        await Assert.That(newHeader.Path.Last().Value).IsNotEqualTo("42");
        var newText = GridValueReader.ReadHeaderText(resolved, newHeader);
        var secondText = GridValueReader.ReadHeaderText(resolved, newSecond);
        await Assert.That(avaloniaGrid ? newText : TextValue.AfterFirstSeparator(newText, ":")).IsEqualTo(newHeader.Path.Last().Value);
        await Assert.That(avaloniaGrid ? secondText : TextValue.AfterFirstSeparator(secondText, ":")).IsEqualTo(newSecond.Path.Last().Value);
        var availableRow = GridRowKeyReader.CaptureFirst(resolved);
        var otherAvailableRow = GridRowKeyReader.CaptureFirst(resolved, excludingRows: [availableRow]);
        await Assert.That(otherAvailableRow.Conditions.Select(static part => part.Value).ToArray())
            .IsNotEquivalentTo(availableRow.Conditions.Select(static part => part.Value).ToArray());
        var quantity = GridValueReader.ReadCellNumber(resolved, availableRow, "Quantity");
        var otherQuantity = GridValueReader.ReadCellNumber(resolved, otherAvailableRow, "Quantity");
        HeadlessRuntime.Dispatch(() => { SetRows(grid, newRows.Reverse().ToArray()); session.MainWindow.UpdateLayout(); });
        await Assert.That(GridValueReader.ReadCellNumber(resolved, availableRow, "Quantity")).IsEqualTo(quantity);
        await Assert.That(GridValueReader.ReadCellNumber(resolved, otherAvailableRow, "Quantity")).IsEqualTo(otherQuantity);
        await Assert.That(GridValueReader.ReadHeaderText(resolved, newHeader)).IsEqualTo(newText);

        HeadlessRuntime.Dispatch(() =>
        {
            if (grid is DataGrid native)
                ((global::Avalonia.Collections.DataGridCollectionView)native.CollectionView).Filter =
                    item => item is HeaderContractRow { Quantity: > 4000 };
            else
                ((Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl)grid).FilterString = "[Quantity] > 4000";
            session.MainWindow.UpdateLayout();
            grid.Dispatcher.RunJobs();
        });
        var filteredRow = GridRowKeyReader.CaptureFirst(resolved);
        await Assert.That(filteredRow.Conditions.Single(part => part.ColumnName == "Order").Value).IsEqualTo("RU-other-2");
        Assert.Throws<TimeoutException>(() =>
            GridRowKeyReader.CaptureFirst(resolved, excludingRows: [filteredRow], timeoutMs: 150));

        HeadlessRuntime.Dispatch(() =>
        {
            if (grid is DataGrid native)
                ((global::Avalonia.Collections.DataGridCollectionView)native.CollectionView).Filter = null;
            else
                ((Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl)grid).FilterString = null;
            session.MainWindow.UpdateLayout();
            grid.Dispatcher.RunJobs();
        });
        var restoredRow = GridRowKeyReader.CaptureFirst(resolved, excludingRows: [filteredRow]);
        await Assert.That(restoredRow.Conditions.Single(part => part.ColumnName == "Order").Value).IsEqualTo("RU-other-1");

        if (grid is not Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl scrollableGrid) return;
        var scrollRows = Enumerable.Range(0, 29)
            .Select(index => new HeaderContractRow(index < 24 ? "North" : "South", $"RU-{index:D2}", index + 1)).ToArray();
        HeadlessRuntime.Dispatch(() =>
        {
            SetRows(scrollableGrid, scrollRows);
            session.MainWindow.UpdateLayout();
            scrollableGrid.Dispatcher.RunJobs();
            session.MainWindow.UpdateLayout();
        });
        string[] parentFields = ["CustomerLogical"];
        await Assert.That(GridHeaderKeyReader.Capture(resolved, parentFields, 0, 1))
            .IsEqualTo(GridHeaderSelector.Group("CustomerLogical", "North"));

        HeadlessRuntime.Dispatch(() =>
        {
            var viewport = scrollableGrid.GetVisualDescendants().OfType<ScrollViewer>().Single(viewer =>
                ReferenceEquals(viewer.TemplatedParent, scrollableGrid) && viewer.Extent.Height > viewer.Viewport.Height);
            // The first southern data row is preceded by its customer and order headers.
            var southGroupIndex = scrollableGrid.GetVisibleRowIndexByRowIndex(24) - 2;
            viewport.SetCurrentValue(ScrollViewer.OffsetProperty,
                new Vector(viewport.Offset.X, Math.Min(southGroupIndex, viewport.Extent.Height - viewport.Viewport.Height)));
            scrollableGrid.Dispatcher.RunJobs();
            session.MainWindow.UpdateLayout();
        });
        await Assert.That(GridHeaderKeyReader.CaptureFirst(resolved, parentFields))
            .IsEqualTo(GridHeaderSelector.Group("CustomerLogical", "South"));
        var wrongViewport = Assert.Throws<InvalidOperationException>(() => GridHeaderKeyReader.Capture(resolved, parentFields, 0, 1));
        await Assert.That(wrongViewport!.Message).Contains("not at a proven start");

        HeadlessRuntime.Dispatch(() =>
        {
            using var recorder = new RecorderSession(session.MainWindow, new AppAutomationRecorderOptions
            {
                ShowOverlay = false, GridAutomation = catalog,
                Validation = new RecorderValidationOptions { ValidateRuntimeTargets = false, CaptureInvalidSteps = true }
            }, validationRootProvider: () => scrollableGrid, attachWindowHandlers: false);
            var header = scrollableGrid.GetVisualDescendants().OfType<Eremex.AvaloniaUI.Controls.DataGrid.Visuals.DataGridGroupRowControl>()
                .Single(candidate => candidate.IsEffectivelyVisible && candidate.GroupValue as string == "South");
            RecorderCheckTargetSelection? selection = null;
            recorder.CheckTargetSelected += (_, e) => selection = e.Selection;
            recorder.Start();
            recorder.BeginCheckTargetSelection();
            recorder.SelectCheckTargetForTesting(header);
            ((IRecorderCheckpointSessionDetails)recorder).CaptureCheckpoint(selection!, "customer");
            var step = recorder.StepJournal.Single();
            if (step.CanPersist || !step.StatusMessage.Contains("not proven from the start", StringComparison.Ordinal))
                throw new InvalidOperationException($"A scrolled group must not become a relative checkpoint: {step.Preview}");
        });
    }

    public sealed record HeaderContractRow(string Customer, string Order, double Quantity)
    {
        public double OtherQuantity => Quantity * 2;
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task GroupedEditableGridChecksEveryFieldHeaderAndLaterRowWithoutRecordedKeys()
    {
        using var app = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var rows = Enumerable.Range(0, 100).Select(index => new FullGridContractRow(index)).ToArray();
        var fields = new (string Name, string Caption, GridCellValueKind Kind)[]
        {
            ("OrderNumber", "Номер заказа", GridCellValueKind.Text), ("MarketProductName", "Продукт", GridCellValueKind.Text),
            ("IsRequest", "Заявка", GridCellValueKind.Boolean), ("ProductionStatus", "🏭 Произв.", GridCellValueKind.Selection),
            ("ShipmentStatus", "🚚 Отгр.", GridCellValueKind.Selection), ("RequiredVolume", "Объем", GridCellValueKind.Number),
            ("ShippedVolume", "Объем отгруженного", GridCellValueKind.Number), ("UnitPrice", "Цена за единицу", GridCellValueKind.Number),
            ("Cost", "Общая стоимость", GridCellValueKind.Number), ("PriceSaveStatus", "Сохранение цены", GridCellValueKind.Text),
            ("CustomerName", "Контрагент", GridCellValueKind.Text), ("CreatedByLogin", "Автор", GridCellValueKind.Text),
            ("ContactPersonName", "Контактное лицо", GridCellValueKind.Text), ("OrderExternalId", "Внешний номер заказа", GridCellValueKind.Text),
            ("OrderSpecialRequirements", "Комментарий заказа", GridCellValueKind.Text), ("PreferencesForProduction", "Требования к производству", GridCellValueKind.Text),
            ("OrderCreatedAt", "Дата создания заказа", GridCellValueKind.Date), ("ActuallyShippedAt", "Фактическая дата отгрузки", GridCellValueKind.Date),
            ("ReadyDate", "Дата готовности", GridCellValueKind.DateTime), ("DeliveryAddressName", "Адрес доставки", GridCellValueKind.Text),
            ("UpdatedAt", "Дата последнего изменения", GridCellValueKind.Date), ("PlannedToDeliverFromTo", "Дата отгрузки", GridCellValueKind.Text)
        };
        string[] groupedFields = ["CustomerName", "OrderNumber", "OrderSpecialRequirements", "DeliveryAddressName"];
        var catalog = new GridAutomationCatalog().Add(GridAutomationDefinition.ByAutomationIds("FullContractGrid", "FullContractGrid", "FullContractGrid")
            .WithColumns(new[] { GridColumnDefinition.Auto("Id").ReadIdentityFromRow(GridRowAutomationProperty.ItemStatus) }
                .Concat(fields.Select(field => field.Kind == GridCellValueKind.DateTime
                    ? GridColumnDefinition.Auto(field.Name).AtRuntime(field.Caption).AsValue(field.Kind).FormatWith("dd.MM.yyyy HH:mm", "ru-RU")
                    : GridColumnDefinition.Auto(field.Name).AtRuntime(field.Caption).AsValue(field.Kind))).ToArray())
            .IdentifyRowsBy("Id"));
        var grid = HeadlessRuntime.Dispatch(() =>
        {
            var native = new Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl { AutoExpandAllGroups = true, ShowGroupedColumns = false, RowMinHeight = 31 };
            foreach (var field in fields)
            {
                var column = new Eremex.AvaloniaUI.Controls.DataGrid.GridColumn { FieldName = field.Name, Header = field.Caption, Width = new GridLength(160) };
                if (field.Kind == GridCellValueKind.Selection)
                    column.EditorProperties = new Eremex.AvaloniaUI.Controls.Editors.ComboBoxEditorProperties
                    { ItemsSource = new[] { "Запланирован", "Готов", "Частично отгружен", "Отгружен" } };
                else if (field.Name is "ShippedVolume" or "UnitPrice")
                    column.EditorProperties = new Eremex.AvaloniaUI.Controls.Editors.SpinEditorProperties { Minimum = 0 };
                else if (field.Kind == GridCellValueKind.DateTime)
                {
                    column.ReadOnly = true;
                    column.EditorProperties = new Eremex.AvaloniaUI.Controls.Editors.TextEditorProperties
                    { DisplayFormatString = "dd.MM.yyyy HH:mm" };
                }
                native.Columns.Add(column);
            }
            for (var index = 0; index < groupedFields.Length; index++)
            {
                native.Columns[groupedFields[index]].SortIndex = index;
                native.Columns[groupedFields[index]].SortDirection = System.ComponentModel.ListSortDirection.Ascending;
            }
            native.GroupCount = groupedFields.Length;
            native.CustomGroupValueDisplayText += (_, e) => e.DisplayText = $"{e.Column.Header}: {e.Value}";
            native.ItemsSource = rows;
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(native, "FullContractGrid");
            app.MainWindow.Width = 1100;
            app.MainWindow.Height = 650;
            app.MainWindow.Content = native;
            app.MainWindow.Show();
            app.MainWindow.UpdateLayout();
            return native;
        });
        var counts = HeadlessRuntime.Dispatch(() =>
        {
            using var recorder = new RecorderSession(app.MainWindow, new AppAutomationRecorderOptions
            {
                ShowOverlay = false,
                GridAutomation = catalog,
                Validation = new RecorderValidationOptions { ValidateSelectors = true, ValidateRuntimeTargets = false }
            }, validationRootProvider: () => grid, attachWindowHandlers: false);
            var details = (IRecorderCheckpointSessionDetails)recorder;
            RecorderCheckTargetSelection? selection = null;
            recorder.CheckTargetSelected += (_, e) => selection = e.Selection;
            recorder.Start();
            var cellsChecked = 0;
            var groupsChecked = 0;
            var columnsChecked = 0;
            var copyFactory = new RecorderStepFactory(new AppAutomationRecorderOptions { GridAutomation = catalog }, app.MainWindow);
            RecordedActionKind[] readActions = [RecordedActionKind.AssertValue, RecordedActionKind.CaptureCheckpoint, RecordedActionKind.CaptureCopiedValue];
            void RecordRead(RecordedActionKind action)
            {
                if (action == RecordedActionKind.AssertValue) details.CaptureCurrentValueAssertion(selection!);
                else if (action == RecordedActionKind.CaptureCheckpoint) details.CaptureCheckpoint(selection!, "cellValue");
                else
                {
                    var copied = new RecorderCopiedValueOption(Guid.NewGuid(), "copiedCell", RecorderValueKind.Text, "FullContractGrid", string.Empty);
                    var result = copyFactory.TryCreateCopiedValueStep(selection!.ValueSnapshot, copied);
                    if (!result.Success) throw new InvalidOperationException(result.Message);
                    recorder.AddRecordedStepForTesting(result.Step!);
                }
                var preview = recorder.ExportPreview();
                if (recorder.StepCount != 1 || recorder.PersistableStepCount != 1
                    || !preview.Contains("GridValueReader.Read", StringComparison.Ordinal))
                {
                    var target = selection?.ValueSnapshot?.Prototype;
                    throw new InvalidOperationException($"{action} on {target?.GridTargetColumnName} at position {target?.GridCapturedRowPosition} did not create one persistable read: {preview}");
                }
            }
            foreach (var header in grid.GetVisualDescendants().OfType<Eremex.AvaloniaUI.Controls.DataGrid.Visuals.DataGridGroupRowControl>()
                .Where(static header => header.IsEffectivelyVisible).ToArray())
            {
                foreach (var action in readActions)
                {
                    recorder.Clear();
                    recorder.BeginCheckTargetSelection();
                    recorder.SelectCheckTargetForTesting(header);
                    if (selection?.ValueSnapshot?.Prototype.GridHeader is null)
                        throw new InvalidOperationException(selection?.ValueDescriptionError ?? "Group header was not captured.");
                    RecordRead(action);
                    if (recorder.ExportPreview().Contains("GridHeaderSelector.Group(", StringComparison.Ordinal))
                        throw new InvalidOperationException("Group capture leaked a recorded path value.");
                }
                groupsChecked++;
            }
            foreach (var rowIndex in new[] { 0, 9, 99 })
                foreach (var field in fields.Where(field => !groupedFields.Contains(field.Name, StringComparer.Ordinal)))
                {
                    var column = grid.Columns[field.Name];
                    grid.FocusedItem = rows[rowIndex];
                    grid.FocusedColumn = column;
                    grid.Focus();
                    app.MainWindow.UpdateLayout();
                    grid.Dispatcher.RunJobs();
                    app.MainWindow.UpdateLayout();
                    global::Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    if (rowIndex == 0)
                    {
                        var heading = grid.GetVisualDescendants().OfType<Eremex.AvaloniaUI.Controls.DataControl.Visuals.ColumnHeaderControl>()
                            .First(header => header.IsEffectivelyVisible && header.Column is Eremex.AvaloniaUI.Controls.DataGrid.GridColumn headerColumn
                                && headerColumn.FieldName == field.Name);
                        foreach (var action in readActions)
                        {
                            recorder.Clear();
                            recorder.BeginCheckTargetSelection();
                            recorder.SelectCheckTargetForTesting(heading);
                            if (selection?.ValueSnapshot?.Prototype.GridHeader is not { Kind: GridHeaderKind.Column } headerAddress
                                || headerAddress.Path.Single().Name != field.Name)
                                throw new InvalidOperationException($"Column header '{field.Name}' was not captured: {selection?.ValueDescriptionError}");
                            RecordRead(action);
                            if (recorder.ExportPreview().Contains("GridRowSelector.ByCell(", StringComparison.Ordinal))
                                throw new InvalidOperationException($"Column header '{field.Name}' was incorrectly recorded as a data row.");
                        }
                        columnsChecked++;
                    }
                    var cell = grid.GetVisualDescendants().OfType<Eremex.AvaloniaUI.Controls.DataControl.Visuals.CellControl>()
                        .FirstOrDefault(control => control.IsEffectivelyVisible
                            && control.DataContext is Eremex.AvaloniaUI.Controls.DataControl.Visuals.CellData data
                            && ReferenceEquals(data.Row, rows[rowIndex])
                            && data.Column is Eremex.AvaloniaUI.Controls.DataGrid.GridColumn cellColumn && cellColumn.FieldName == field.Name)
                        ?? throw new InvalidOperationException($"Cell '{field.Name}' of row {rowIndex + 1} was not materialized.");
                    var cellOrigin = cell.TranslatePoint(default, grid)
                        ?? throw new InvalidOperationException("The cell has no position in its grid.");
                    var visibleCell = new Rect(cellOrigin, cell.Bounds.Size).Intersect(new Rect(grid.Bounds.Size));
                    if (visibleCell.Width <= 0 || visibleCell.Height <= 0)
                        throw new InvalidOperationException($"Cell '{field.Name}' of row {rowIndex + 1} is outside the viewport.");
                    var point = grid.TranslatePoint(visibleCell.Center, app.MainWindow)!.Value;
                    foreach (var action in readActions)
                    {
                        recorder.Clear();
                        recorder.BeginCheckTargetSelection();
                        recorder.SelectCheckTargetAtForTesting(cell, app.MainWindow, point);
                        if (selection?.ValueSnapshot is null) throw new InvalidOperationException($"{field.Name}: {selection?.ValueDescriptionError}");
                        if (field.Kind == GridCellValueKind.DateTime)
                        {
                            var expected = rows[rowIndex].ReadyDate is { } date
                                ? date.AddTicks(-(date.Ticks % TimeSpan.TicksPerMinute)) : (DateTime?)null;
                            if (selection.ValueSnapshot.Description.ValueKind != RecorderValueKind.DateTime
                                || selection.ValueSnapshot.Prototype.DateValue != expected)
                                throw new InvalidOperationException("The date-time checkpoint lost its date or minute precision.");
                        }
                        if (selection.ValueSnapshot.Prototype.GridTargetColumnName != field.Name)
                            throw new InvalidOperationException($"Check selected a different field instead of '{field.Name}'.");
                        if (selection.ValueSnapshot.Prototype.GridRowConditions?.Single().Value != rows[rowIndex].Id.ToString())
                            throw new InvalidOperationException($"Check selected a different row instead of row {rowIndex + 1}.");
                        RecordRead(action);
                        var preview = recorder.ExportPreview();
                        if (preview.Contains("GridRowSelector.ByCell(", StringComparison.Ordinal))
                            throw new InvalidOperationException($"{field.Name}: recorded row key leaked in {action}.");
                        if (action != RecordedActionKind.AssertValue
                            && !preview.Contains($"GridRowKeyReader.Capture(Page.FullContractGrid, {rowIndex})", StringComparison.Ordinal))
                            throw new InvalidOperationException($"{field.Name}: {action} lost current data row position {rowIndex}: {preview}");
                        cellsChecked++;
                    }
                }
            return (cellsChecked, groupsChecked, columnsChecked);
        });
        await Assert.That(counts.cellsChecked).IsEqualTo((fields.Length - groupedFields.Length) * 3 * 3);
        await Assert.That(counts.groupsChecked).IsEqualTo(groupedFields.Length);
        await Assert.That(counts.columnsChecked).IsEqualTo(fields.Length - groupedFields.Length);
        var resolved = new HeadlessControlResolver(app.MainWindow).WithGridAutomation(catalog)
            .Resolve<IGridControl>(new UiControlDefinition("FullContractGrid", UiControlType.Grid, "FullContractGrid"));
        var captured = new List<GridRowSelector>();
        for (var index = 0; index < rows.Length; index++) captured.Add(GridRowKeyReader.CaptureFirst(resolved, excludingRows: captured));
        await Assert.That(captured.Select(key => key.Conditions.Single().Value).Distinct(StringComparer.Ordinal).Count()).IsEqualTo(rows.Length);
        await Assert.That(captured.Select(key => key.Conditions.Single().Value).ToArray())
            .IsEquivalentTo(rows.Select(static row => row.Id.ToString()).ToArray());
        var first = captured[0];
        var product = GridValueReader.ReadCellText(resolved, first, "MarketProductName");
        var firstRow = rows.Single(row => row.Id.ToString() == first.Conditions.Single().Value);
        var firstDateTime = firstRow.ReadyDate is { } dateTime
            ? dateTime.AddTicks(-(dateTime.Ticks % TimeSpan.TicksPerMinute)) : (DateTime?)null;
        await Assert.That(GridValueReader.ReadCellDateTime(resolved, first, "ReadyDate")).IsEqualTo(firstDateTime);
        HeadlessRuntime.Dispatch(() => { grid.ItemsSource = rows.Reverse().ToArray(); app.MainWindow.UpdateLayout(); });
        await Assert.That(GridValueReader.ReadCellText(resolved, first, "MarketProductName")).IsEqualTo(product);
        var playbackRows = Enumerable.Range(200, 100).Select(index => new FullGridContractRow(index)).ToArray();
        HeadlessRuntime.Dispatch(() =>
        {
            grid.ItemsSource = playbackRows;
            grid.FocusedItem = playbackRows[0];
            grid.Focus();
            app.MainWindow.UpdateLayout();
            grid.Dispatcher.RunJobs();
            app.MainWindow.UpdateLayout();
        });
        var playbackFirst = GridRowKeyReader.Capture(resolved, 0);
        var playbackLater = GridRowKeyReader.Capture(resolved, 99, distinctFrom: [playbackFirst]);
        await Assert.That(GridValueReader.ReadCellText(resolved, playbackFirst, "MarketProductName")).IsEqualTo("Product 200");
        await Assert.That(GridValueReader.ReadCellText(resolved, playbackLater, "MarketProductName")).IsEqualTo("Product 299");
    }

    public sealed record FullGridContractRow(int Index)
    {
        [System.ComponentModel.DataAnnotations.Key] public Guid Id { get; } = Guid.NewGuid();
        public string CustomerName => "Customer";
        public string OrderNumber => "CurrentOrder";
        public string OrderSpecialRequirements => "Requirements";
        public string DeliveryAddressName => "Address";
        public string MarketProductName => $"Product {Index}";
        public bool IsRequest => Index % 2 == 0;
        public string ProductionStatus => "Запланирован";
        public string ShipmentStatus => "Частично отгружен";
        public double RequiredVolume => 1000 + Index;
        public double ShippedVolume => 997 + Index;
        public double UnitPrice => 182;
        public double Cost => RequiredVolume * UnitPrice;
        public string PriceSaveStatus => "Saved";
        public string CreatedByLogin => "Author";
        public string ContactPersonName => "Contact";
        public string OrderExternalId => "ExternalOrder";
        public string PreferencesForProduction => "Production requirements";
        public DateTime OrderCreatedAt => new(2026, 10, 29);
        public DateTime? ActuallyShippedAt => Index % 2 == 0 ? new DateTime(2026, 10, 29) : null;
        public DateTime? ReadyDate => Index % 2 == 0 ? new DateTime(2026, 11, 3, 16, 21, 47).AddTicks(12345) : null;
        public DateTime UpdatedAt => new(2026, 10, 29);
        public string PlannedToDeliverFromTo => "29.10.2026 - 30.10.2026";
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task ShellNavigationActivatesHiddenPaneThroughRealMenuFlyout()
    {
        const string flag = "APPAUTOMATION_SHELL_OVERFLOW_FIXTURE";
        var previous = Environment.GetEnvironmentVariable(flag);
        Environment.SetEnvironmentVariable(flag, "1");
        try
        {
            using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
            HeadlessRuntime.Dispatch(() =>
            {
                session.MainWindow.Show();
                session.MainWindow.UpdateLayout();
                session.MainWindow.Dispatcher.RunJobs();
            });
            var resolver = new HeadlessControlResolver(session.MainWindow).WithShellNavigation("ArmShellNavigation",
                ShellNavigationParts.ByAutomationIds("ArmShellNavigationList", "ArmShellPaneTabs", "ArmShellActivePaneLabel",
                    ShellNavigationSourceKind.ListBox) with
                { OverflowButtonLocator = "ArmShellOverflowButton", OverflowMenuLocator = "ArmShellOverflowMenu", FallbackToName = false });
            var page = new MainWindowPage(resolver);
            page.SelectTabItem(static candidate => candidate.ArmDesktopTabItem);
            page.OpenOrActivateShellPane(static candidate => candidate.ArmShellNavigation, "Reports");
            page.ActivateShellPane(static candidate => candidate.ArmShellNavigation, "Reports");
            await Assert.That(page.ArmShellNavigation.ActivePaneName).IsEqualTo("Reports");
            await Assert.That(resolver.Resolve<ILabelControl>(new UiControlDefinition("Counter", UiControlType.Label,
                "ArmShellOverflowCounter")).Text).IsEqualTo("1:1");
        }

        finally { Environment.SetEnvironmentVariable(flag, previous); }
    }


    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [NotInParallel("DesktopUi")]
    public async Task MultilineGridText_CommitsExactValueBeforeTheNextNumericEdit(bool remoteCommitTarget)
    {
        const string multilineVariable = "APPAUTOMATION_GRID_MULTILINE_TEXT";
        const string targetVariable = "APPAUTOMATION_GRID_REMOTE_COMMIT_TARGET";
        var previousMultiline = Environment.GetEnvironmentVariable(multilineVariable);
        var previousTarget = Environment.GetEnvironmentVariable(targetVariable);
        Environment.SetEnvironmentVariable(multilineVariable, "1");
        Environment.SetEnvironmentVariable(targetVariable, remoteCommitTarget ? "1" : null);
        try
        {
            using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
            HeadlessRuntime.Dispatch(() => session.MainWindow.Show());
            var page = new MainWindowPage(new HeadlessControlResolver(session.MainWindow)
                .WithGridAutomation(global::DotnetDebug.AppAutomation.Configuration.SampleGridAutomation
                    .CreateMultilineFixtureCatalog(remoteCommitTarget)));
            page.SelectTabItem(static candidate => candidate.DataGridTabItem);
            var row = GridRowSelector.ByCell("Key", "ARM-02");
            const string text = "Box with a label";
            page.EditGridCellText(static candidate => candidate.ArmComplexDataGridControl, row, "Value", text);
            await Assert.That(GridValueReader.ReadCellText(page.ArmComplexDataGridControl, row, "Value"))
                .IsEqualTo(text);
            page.EditGridCellNumber(static candidate => candidate.ArmComplexDataGridControl, row, "RequiredAmount", 1500);
            await Assert.That(GridValueReader.ReadCellNumber(page.ArmComplexDataGridControl, row, "RequiredAmount"))
                .IsEqualTo(1500d);
            await Assert.That(GridValueReader.ReadCellText(page.ArmComplexDataGridControl, row, "Value"))
                .IsEqualTo(text);
            await Assert.That(GridValueReader.ReadCellText(page.ArmComplexDataGridControl,
                GridRowSelector.ByCell("Key", "ARM-01"), "Value")).IsEqualTo("Value-1");
        }
        finally
        {
            Environment.SetEnvironmentVariable(multilineVariable, previousMultiline);
            Environment.SetEnvironmentVariable(targetVariable, previousTarget);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [NotInParallel("DesktopUi")]
    public async Task SearchHistory_ReopensAfterClearWithOrWithoutInputFocus(bool inputAlreadyFocused)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var applied = 0;
        var history = new List<string>();
        var controls = HeadlessRuntime.Dispatch(() =>
        {
            var input = new TextBox { Width = 240 };
            var search = new Button { Content = "Search" };
            var items = new StackPanel();
            var root = new Border { Child = items, Width = 240 };
            var popup = new global::Avalonia.Controls.Primitives.Popup { Child = root, PlacementTarget = input };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(input, "HistoryInput");
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(search, "RunSearch");
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(root, "HistoryRoot");
            input.GotFocus += (_, _) => popup.IsOpen = history.Count > 0;
            input.PointerReleased += (_, _) => popup.IsOpen = history.Count > 0;
            search.Click += (_, _) =>
            {
                if (!string.IsNullOrEmpty(input.Text) && !history.Contains(input.Text))
                {
                    var value = input.Text;
                    history.Add(value);
                    var item = new Button { Content = value };
                    global::Avalonia.Automation.AutomationProperties.SetAutomationId(item, "HistoryItem");
                    item.Click += (_, _) => { applied++; input.Text = value; popup.IsOpen = false; };
                    items.Children.Add(item);
                }
                popup.IsOpen = false;
            };
            var panel = new StackPanel();
            panel.Children.Add(input);
            panel.Children.Add(search);
            panel.Children.Add(popup);
            session.MainWindow.Content = panel;
            session.MainWindow.Show();
            session.MainWindow.Dispatcher.RunJobs();
            return (Input: input, Search: search, Popup: popup);
        });
        var resolver = new HeadlessControlResolver(session.MainWindow).WithSearchControl(
            "ArmTableSearch", SearchControlParts.ByAutomationIds(
                "HistoryInput", "HistoryItem", searchButtonAutomationId: "RunSearch",
                historyRootAutomationId: "HistoryRoot"));
        var page = new MainWindowPage(resolver);
        page.EnterSearch(static candidate => candidate.ArmTableSearch, "saved-order");
        page.ClearSearch(static candidate => candidate.ArmTableSearch);
        HeadlessRuntime.Dispatch(() =>
        {
            if (!inputAlreadyFocused) controls.Search.Focus();
        });
        await Assert.That(HeadlessRuntime.Dispatch(() => controls.Popup.IsOpen)).IsFalse();
        page.ApplySearchFromHistory(static candidate => candidate.ArmTableSearch, "saved-order");
        await Assert.That(page.ArmTableSearch.Text).IsEqualTo("saved-order");
        await Assert.That(page.ArmTableSearch.IsHistoryOpen).IsFalse();
        await Assert.That(applied).IsEqualTo(1);
        page.ClearSearch(static candidate => candidate.ArmTableSearch);
        page.ApplySearchFromHistory(static candidate => candidate.ArmTableSearch, "saved-order");
        await Assert.That(applied).IsEqualTo(2);
        await Assert.That(history).IsEquivalentTo(["saved-order"]);
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task DisabledCustomSingleSelect_ReadsCurrentPublishedValue()
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var editor = HeadlessRuntime.Dispatch(() =>
        {
            var control = new global::Avalonia.Controls.Border { IsEnabled = false };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(control, "ReadOnlySelection");
            global::Avalonia.Automation.AutomationProperties.SetName(control, "Ready for production");
            session.MainWindow.Content = control;
            session.MainWindow.Show();
            session.MainWindow.Dispatcher.RunJobs();
            return control;
        });
        var resolver = new HeadlessControlResolver(session.MainWindow).WithSingleSelect(
            "ReadOnlySelection",
            SingleSelectParts.ByAutomationIds(
                "ReadOnlySelection",
                "UnavailableResults",
                selectedValueAutomationId: "ReadOnlySelection",
                resultsKind: SingleSelectResultsKind.ListBox) with
            { FallbackToName = false });
        var selection = resolver.Resolve<IComboBoxControl>(new UiControlDefinition(
            "ReadOnlySelection", UiControlType.ComboBox, "ReadOnlySelection"));

        await Assert.That(selection.IsEnabled).IsEqualTo(false);
        await Assert.That(selection.SelectedItem?.Text).IsEqualTo("Ready for production");

        HeadlessRuntime.Dispatch(() =>
            global::Avalonia.Automation.AutomationProperties.SetName(editor, "Released"));
        await Assert.That(selection.SelectedItem?.Text).IsEqualTo("Released");

        HeadlessRuntime.Dispatch(() =>
            global::Avalonia.Automation.AutomationProperties.SetName(editor, string.Empty));
        await Assert.That(selection.SelectedItem).IsNull();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [NotInParallel("DesktopUi")]
    public async Task FlyoutButtonInvocationTogglesDetachedPanelAvailability(bool isDropDownButton)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        global::Avalonia.Controls.Flyout? flyout = null;
        HeadlessRuntime.Dispatch(() =>
        {
            var items = new global::Avalonia.Controls.ListBox
            {
                ItemsSource = new[] { "Alpha", "Beta" },
                SelectionMode = global::Avalonia.Controls.SelectionMode.Multiple
            };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(items, "FilterItems");
            var panel = new global::Avalonia.Controls.Border
            {
                Child = items
            };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(panel, "FilterPanel");
            flyout = new global::Avalonia.Controls.Flyout { Content = panel };
            global::Avalonia.Controls.Button button = isDropDownButton
                ? new global::Avalonia.Controls.DropDownButton()
                : new global::Avalonia.Controls.Button();
            button.Content = "Filters";
            button.Flyout = flyout;
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(button, "FilterButton");
            session.MainWindow.Content = button;
        });
        var resolver = new HeadlessControlResolver(session.MainWindow);
        var buttonControl = resolver.Resolve<IButtonControl>(new UiControlDefinition(
            "FilterButton", UiControlType.Button, "FilterButton"));

        buttonControl.Invoke();

        await Assert.That(HeadlessRuntime.Dispatch(() => flyout!.IsOpen)).IsEqualTo(true);
        var panelControl = resolver.Resolve<IUiControlAvailability>(new UiControlDefinition(
            "FilterPanel", UiControlType.AutomationElement, "FilterPanel"));
        await Assert.That(panelControl.AutomationId).IsEqualTo("FilterPanel");
        await Assert.That(panelControl.IsAvailable).IsEqualTo(true);

        buttonControl.Invoke();

        await Assert.That(HeadlessRuntime.Dispatch(() => flyout!.IsOpen)).IsEqualTo(false);
        await Assert.That(panelControl.IsAvailable).IsEqualTo(false);

        buttonControl.Invoke();

        await Assert.That(HeadlessRuntime.Dispatch(() => flyout!.IsOpen)).IsEqualTo(true);
        await Assert.That(panelControl.IsAvailable).IsEqualTo(true);

        var page = new MainWindowPage(resolver.WithComboBoxFilter(
            "ArmStatusFilter",
            ComboBoxFilterParts.ByAutomationIds(
                "FilterButton", "FilterButton", "FilterItems", applyButtonAutomationId: "FilterButton")));
        page.ArmStatusFilter.SetSelectedItems(["Alpha", "Beta"]);
        page.WaitUntilSelectedItemsEqual(static candidate => candidate.ArmStatusFilter, ["Alpha", "Beta"], timeoutMs: 250);
        page.ArmStatusFilter.Apply();
        await Assert.That(HeadlessRuntime.Dispatch(() => flyout!.IsOpen)).IsEqualTo(false);
    }

    [Test]
    [Arguments("Closed", null)]
    [Arguments("pending", "ambiguous")]
    [Arguments("Missing", "not found")]
    [NotInParallel("DesktopUi")]
    public async Task ConfirmedFilterValidatesOnlyRequestedCaptions(string requested, string? expectedError)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        HeadlessRuntime.Dispatch(() => session.MainWindow.Show());
        var resolver = new HeadlessControlResolver(session.MainWindow).WithComboBoxFilter(
            "ArmStatusFilter",
            ComboBoxFilterParts.ByAutomationIds("ArmStatusFilter", "ArmStatusFilter_OpenButton",
                "ArmStatusFilter_Results", "ArmStatusFilter_ApplyButton", "ArmStatusFilter_CancelButton"));
        var page = new MainWindowPage(resolver);
        page.SelectTabItem(static candidate => candidate.ArmDesktopTabItem);
        HeadlessRuntime.Dispatch(() =>
        {
            var desktop = session.MainWindow.GetVisualDescendants().OfType<global::DotnetDebug.Avalonia.ArmDesktopControl>().Single();
            desktop.ArmStatusFilterItems.Add(new("Pending"));
        });

        page.WaitUntilSelectedItemsEqual(static candidate => candidate.ArmStatusFilter, ["Open"]);
        if (expectedError is null)
        {
            page.ApplyFilterSelection(static candidate => candidate.ArmStatusFilter, [requested]);
        }
        else
        {
            // A valid value is requested first, but no part of the set may be applied.
            var error = Assert.Throws<UiOperationException>(() =>
                page.ApplyFilterSelection(static candidate => candidate.ArmStatusFilter, ["Closed", requested]));
            await Assert.That(error.InnerException?.Message).Contains(expectedError);
            await Assert.That(error.InnerException?.Message).Contains(requested, StringComparison.OrdinalIgnoreCase);
        }

        var filter = page.ArmStatusFilter;
        var expected = expectedError is null ? requested : "Open";
        using (Assert.Multiple())
        {
            await Assert.That(filter.IsOpen).IsEqualTo(expectedError is not null);
            await Assert.That(filter.SelectedItems).IsEquivalentTo([expected]);
            await Assert.That(page.ArmStatusFilterStatusLabel.Text).IsEqualTo($"Filter: {expected}");
            await Assert.That(filter.Items.Count(static item => item == "Pending")).IsEqualTo(2);
        }
    }

    [Test]
    [Arguments(6)]
    [Arguments(76)]
    [NotInParallel("DesktopUi")]
    public async Task MultiSelectItemsSurface_ChangesOnlyRequiredRowsInNativePopup(int itemCount)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        const string id = "ArmStatusFilter";
        var rows = Enumerable.Range(0, itemCount)
            .Select(index => new NativeFilterChoice(index, index is 20 or 48 ? "Twin" : $"Option {index}")).ToArray();
        var isLong = itemCount > 6;
        NativeFilterChoice[] initial = [rows[0], rows[isLong ? 68 : 1]];
        var target = rows[^2];
        var editor = HeadlessRuntime.Dispatch(() =>
        {
            var control = new ComboBoxEditor
            {
                Width = 260, PopupMaxHeight = 220, SelectionMode = ItemSelectionMode.Multiple, IsTextEditable = false,
                DisplayMember = nameof(NativeFilterChoice.Caption), ItemsSource = rows, SelectedItems = initial.ToList(),
                DisplayTextConverter = new global::Avalonia.Data.Converters.FuncValueConverter<object, string>(_ => "Closed summary")
            };
            AutomationProperties.SetAutomationId(control, id);
            session.MainWindow.Width = 540;
            session.MainWindow.Height = 400;
            session.MainWindow.Content = new StackPanel { Children = { control } };
            session.MainWindow.Show();
            session.MainWindow.Dispatcher.RunJobs();
            session.MainWindow.UpdateLayout();
            SetPartId(control, "PART_PopupOpenButton", "_OpenButton");
            return control;
        });
        var page = new MainWindowPage(new HeadlessControlResolver(session.MainWindow).WithComboBoxFilter(id,
            ComboBoxFilterParts.ByAutomationIds(id, id + "_OpenButton", id + "_Results", id + "_ApplyButton", id + "_CancelButton")));
        var filter = page.ArmStatusFilter;
        var (popup, list) = Open();
        await Assert.That(HeadlessRuntime.Dispatch(() => list.ContainerFromIndex(target.Id) is null)).IsEqualTo(isLong);
        var layouts = 0;
        var scrolls = 0;
        HeadlessRuntime.Dispatch(() =>
        {
            list.LayoutUpdated += (_, _) => layouts++;
            list.GetVisualDescendants().OfType<ScrollViewer>().Single().ScrollChanged += (_, args) =>
            {
                if (args.OffsetDelta.Y != 0) scrolls++;
            };
        });

        if (isLong)
        {
            foreach (var (badCaption, diagnostic) in new[] { ("twin", "ambiguous"), ("Missing", "not found") })
            {
                var error = Assert.Throws<UiOperationException>(() =>
                    page.ApplyFilterSelection(static p => p.ArmStatusFilter, [target.Caption, badCaption]));
                await Assert.That(error.InnerException?.Message).Contains(diagnostic);
                await Assert.That(ReadPendingIds(popup)).IsEquivalentTo(initial.Select(row => row.Id));
                await Assert.That(ReadCommittedIds()).IsEquivalentTo(initial.Select(row => row.Id));
            }
        }

        var before = ReadCounters();
        await Assert.That(filter.Items).IsEquivalentTo(rows.Select(row => row.Caption));
        var stopwatch = Stopwatch.StartNew();
        filter.SetSelectedItems([target.Caption]);
        var elapsed = stopwatch.Elapsed.TotalMilliseconds;
        var afterSelection = ReadCounters();
        await Assert.That(filter.SelectedItems).IsEquivalentTo([target.Caption]);
        var afterRead = ReadCounters();
        await Assert.That(afterRead.scrolls).IsEqualTo(afterSelection.scrolls);
        await Assert.That(afterRead.scrolls - before.scrolls).IsLessThanOrEqualTo(isLong ? 6 : 0);
        if (isLong) await Assert.That(afterRead.layouts - before.layouts).IsLessThanOrEqualTo(24);
        filter.SetSelectedItems([target.Caption]);
        await Assert.That(ReadCounters().scrolls).IsEqualTo(afterRead.scrolls);
        Console.WriteLine($"{itemCount} items: selection {elapsed:F1} ms, offsets {afterRead.scrolls - before.scrolls}, "
            + $"layout events {afterRead.layouts - before.layouts}.");
        await Assert.That(ReadPendingIds(popup)).IsEquivalentTo([target.Id]);
        await Assert.That(ReadCommittedIds()).IsEquivalentTo(initial.Select(row => row.Id));

        filter.Cancel();
        _ = Open();
        page.CancelFilterSelection(static p => p.ArmStatusFilter, [target.Caption]);
        await Assert.That(ReadCommittedIds()).IsEquivalentTo(initial.Select(row => row.Id));

        if (isLong)
            HeadlessRuntime.Dispatch(() => { editor.SelectedItems = new[] { rows[20], rows[48] }.ToList(); });
        _ = Open();
        page.ApplyFilterSelection(static p => p.ArmStatusFilter, [target.Caption]);
        await Assert.That(filter.IsOpen).IsFalse();
        await Assert.That(ReadCommittedIds()).IsEquivalentTo([target.Id]);
        _ = Open();
        page.ApplyFilterSelection(static p => p.ArmStatusFilter, []);
        await Assert.That(ReadCommittedIds()).IsEmpty();

        if (isLong)
        {
            HeadlessRuntime.Dispatch(() => { editor.SelectedItems = initial.ToList(); });
            var (_, currentList) = Open();
            HeadlessRuntime.Dispatch(() => currentList.SelectionChanged += ReplaceItems);
            var changed = Assert.Throws<UiOperationException>(() =>
                page.ApplyFilterSelection(static p => p.ArmStatusFilter, [target.Caption]));
            await Assert.That(changed.InnerException?.Message).Contains("changed after selection started");
            await Assert.That(filter.IsOpen).IsTrue();
            await Assert.That(ReadCommittedIds()).IsEquivalentTo(initial.Select(row => row.Id));

            void ReplaceItems(object? sender, SelectionChangedEventArgs args)
            {
                currentList.SelectionChanged -= ReplaceItems;
                currentList.ItemsSource = rows.Reverse().ToArray();
            }
        }

        int[] ReadCommittedIds() => HeadlessRuntime.Dispatch(() => editor.SelectedItems!.Cast<NativeFilterChoice>()
            .Select(row => row.Id).ToArray());
        static int[] ReadPendingIds(ComboBoxPopupControl source) => HeadlessRuntime.Dispatch(() =>
            source.GetSelectedItems()!.Cast<NativeFilterChoice>().Select(row => row.Id).ToArray());
        (int layouts, int scrolls) ReadCounters() => HeadlessRuntime.Dispatch(() => (layouts, scrolls));

        (ComboBoxPopupControl popup, ListBox list) Open()
        {
            filter.Open();
            return HeadlessRuntime.Dispatch(() =>
            {
                session.MainWindow.Dispatcher.RunJobs();
                session.MainWindow.UpdateLayout();
                var content = (ComboBoxPopupControl)editor.PopupContent!;
                var items = content.GetVisualDescendants().OfType<ListBox>().Single(candidate => candidate.Name == "PART_ItemsSelector");
                AutomationProperties.SetAutomationId(items, id + "_Results");
                if (items.Styles.Count == 0)
                {
                    items.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
                    {
                        Setters = { new Setter(AutomationProperties.NameProperty, new Binding(nameof(NativeFilterChoice.Caption))) }
                    });
                }
                var popupRoot = TopLevel.GetTopLevel(items)!;
                SetPartId(popupRoot, "PART_OkButton", "_ApplyButton");
                SetPartId(popupRoot, "PART_CancelButton", "_CancelButton");
                return (content, items);
            });
        }

        static void SetPartId(Control root, string partName, string suffix) => AutomationProperties.SetAutomationId(
            root.GetVisualDescendants().OfType<Button>().Single(button => button.Name == partName), id + suffix);
    }

    private sealed record NativeFilterChoice(int Id, string Caption);

    [Test]
    [Arguments("prefix", 2, "ORDER-02")]
    [Arguments("reordered", 21, null)]
    [Arguments("sorted-view", 38, "ORDER-21")]
    [Arguments("sorted-view", 0, null)]
    [Arguments("duplicate-during-capture", 0, null)]
    [NotInParallel("DesktopUi")]
    public async Task VirtualizedGridUsesOnlyProvenCurrentViewOrder(
        string scenario,
        int position,
        string? expectedKey)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var rows = Enumerable.Range(0, 60)
            .Select(index => new VirtualOrderRow($"ORDER-{index:D2}"))
            .ToArray();
        var host = HeadlessRuntime.Dispatch(() =>
        {
            var grid = new VirtualOrdersGrid
            {
                ItemsSource = rows,
                CollectionView = scenario == "sorted-view" ? rows.Reverse().ToArray() : null,
                Width = 240,
                Height = 90
            };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(grid, "VirtualOrdersGrid");
            var visibleRows = scenario is "prefix" or "duplicate-during-capture"
                ? rows.Take(3)
                : new[] { rows[22], rows[21], rows[20] };
            foreach (var row in visibleRows)
            {
                grid.Children.Add(new global::Avalonia.Controls.Border
                {
                    DataContext = row,
                    Width = 240,
                    Height = 30,
                    Child = new global::Avalonia.Controls.TextBlock { Text = row.Key }
                });
            }

            session.MainWindow.Content = grid;
            grid.Measure(new Size(240, 90));
            grid.Arrange(new Rect(0, 0, 240, 90));
            return grid;
        });
        var catalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds(
                    "VirtualOrdersGrid", "VirtualOrdersGrid", "VirtualOrdersGrid")
                .WithColumns(GridColumnDefinition.Map("Key").FromField("Key"))
                .IdentifyRowsBy("Key"));
        var resolver = new HeadlessControlResolver(session.MainWindow).WithGridAutomation(catalog);
        var gridControl = resolver.Resolve<IGridControl>(new UiControlDefinition(
            "VirtualOrdersGrid", UiControlType.Grid, "VirtualOrdersGrid"));

        if (scenario == "duplicate-during-capture")
            HeadlessRuntime.Dispatch(() => host.ItemsAfterNextRead = [.. rows, new VirtualOrderRow(rows[0].Key)]);

        if (expectedKey is null)
        {
            var failure = Assert.Throws<InvalidOperationException>(() =>
                GridRowKeyReader.Capture(gridControl, position));
            await Assert.That(failure.Message).Contains(scenario == "duplicate-during-capture" ? "non-unique runtime key"
                : $"cannot prove the displayed position {position}");
            return;
        }

        var selector = GridRowKeyReader.Capture(gridControl, position);
        await Assert.That(selector.Conditions.Single().Value).IsEqualTo(expectedKey);
    }

    private sealed record VirtualOrderRow(string Key);

    private sealed record VirtualOrderColumn(string FieldName);

    private sealed class VirtualOrdersGrid : global::Avalonia.Controls.StackPanel
    {
        private IReadOnlyList<VirtualOrderRow> _items = [];
        public IReadOnlyList<VirtualOrderRow>? ItemsAfterNextRead { get; set; }
        public IReadOnlyList<VirtualOrderRow> ItemsSource
        {
            get
            {
                var previous = _items;
                // Publish a new view after the initial snapshot, without depending on dispatcher timing.
                if (ItemsAfterNextRead is { } next)
                {
                    _items = next;
                    CollectionView = next;
                    ItemsAfterNextRead = null;
                }
                return previous;
            }
            init => _items = value;
        }

        public IReadOnlyList<VirtualOrderRow>? CollectionView { get; set; }

        public IReadOnlyList<VirtualOrderColumn> Columns { get; } =
            [new VirtualOrderColumn("Key")];

    }

    [Test]
    [NotInParallel("DesktopUi")]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CompositeFilterReadsRenderedValueFromItsLogicalRoot(bool staleEmptyInput)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        HeadlessRuntime.Dispatch(() =>
        {
            var content = new global::Avalonia.Controls.StackPanel();
            if (staleEmptyInput)
                content.Children.Add(new global::Avalonia.Controls.TextBox { Text = string.Empty });
            content.Children.Add(new global::Avalonia.Controls.TextBlock { Text = "ООО Тест" });
            var editor = new global::Avalonia.Controls.Border { Child = content };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(editor, "FilterEditor");
            session.MainWindow.Content = editor;
        });
        var resolver = new HeadlessControlResolver(session.MainWindow)
            .WithComboBoxFilter(
                "ArmStatusFilter",
                ComboBoxFilterParts.ByAutomationIds("FilterEditor", "FilterOpen", "FilterResults"));
        var page = new MainWindowPage(resolver);

        page.WaitUntilTextEquals(static candidate => candidate.ArmStatusFilter, "ООО Тест", timeoutMs: 250);
        await Assert.That(UiControlText.Read(page.ArmStatusFilter)).IsEqualTo("ООО Тест");
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task CompositeFilterReadsExplicitDisplayPartWithoutChangingGenericText()
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        HeadlessRuntime.Dispatch(() =>
        {
            var root = new global::Avalonia.Controls.StackPanel();
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(root, "FilterEditor");
            var value = new global::Avalonia.Controls.TextBlock { Text = "Pending" };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(value, "FilterDisplay");
            root.Children.Add(value);
            root.Children.Add(new global::Avalonia.Controls.TextBlock { Text = "Additional text" });
            session.MainWindow.Content = root;
        });
        var baseResolver = new HeadlessControlResolver(session.MainWindow);
        var generic = baseResolver.Resolve<IReadableTextControl>(new UiControlDefinition(
            "FilterEditor", UiControlType.AutomationElement, "FilterEditor"));
        var resolver = baseResolver.WithComboBoxFilter(
            "ArmStatusFilter",
            ComboBoxFilterParts.ByAutomationIds(
                "FilterEditor", "FilterOpen", "FilterResults", displayValueAutomationId: "FilterDisplay"));
        var page = new MainWindowPage(resolver);

        using (Assert.Multiple())
        {
            await Assert.That(generic.Text).IsEmpty();
            await Assert.That(UiControlText.Read(page.ArmStatusFilter)).IsEqualTo("Pending");
        }
    }


    [Test]
    [Arguments(-1)]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [NotInParallel("DesktopUi")]
    public async Task NotificationParts_AreReadOnlyInsideVisibleOwningRoot(int partCount)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        HeadlessRuntime.Dispatch(() =>
        {
            var host = new global::Avalonia.Controls.StackPanel();
            var outside = new global::Avalonia.Controls.Label { Content = "Outside message" };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(outside, "ArmNotificationText");
            host.Children.Add(outside);
            var sameNameRoot = new global::Avalonia.Controls.StackPanel();
            global::Avalonia.Automation.AutomationProperties.SetName(sameNameRoot, "ArmNotification");
            host.Children.Add(sameNameRoot);
            foreach (var visible in new[] { true, false })
            {
                var root = new global::Avalonia.Controls.StackPanel { IsVisible = visible };
                global::Avalonia.Automation.AutomationProperties.SetAutomationId(root, "ArmNotification");
                for (var i = 0; i < (visible ? partCount : 1); i++)
                {
                    var label = new global::Avalonia.Controls.Label { Content = visible ? "Own message" : "Hidden message" };
                    global::Avalonia.Automation.AutomationProperties.SetAutomationId(label, "ArmNotificationText");
                    root.Children.Add(label);
                }

                if (visible && partCount == 1)
                {
                    var sameNamePart = new global::Avalonia.Controls.Label { Content = "Decoy message" };
                    global::Avalonia.Automation.AutomationProperties.SetName(sameNamePart, "ArmNotificationText");
                    root.Children.Add(sameNamePart);
                }

                if (!visible || partCount >= 0)
                {
                    host.Children.Add(root);
                }
            }

            session.MainWindow.Content = host;
        });
        var resolver = new HeadlessControlResolver(session.MainWindow)
            .WithNotification("ArmNotification", NotificationControlParts.ByAutomationIds("ArmNotificationText"));
        var page = new MainWindowPage(resolver);
        var notification = page.ArmNotification;
        if (partCount is -1 or 1)
        {
            await Assert.That(notification.Text).IsEqualTo(partCount == -1 ? string.Empty : "Own message");
        }
        else
        {
            var exception = await Assert.That(() => notification.Text).Throws<UiControlResolutionException>();
            await Assert.That(exception.Failure).IsEqualTo(partCount == 0
                ? UiControlResolutionFailure.NotFound : UiControlResolutionFailure.Ambiguous);
            await Assert.That(exception.Message).Contains("inside its notification root");
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    [NotInParallel("DesktopUi")]
    public async Task ResolveButton_IsEnabledTracksCommand(bool parentEnabled)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var command = new EnableableCommand();
        var button = HeadlessRuntime.Dispatch(() =>
        {
            var control = new global::Avalonia.Controls.Button
            {
                Command = command,
                Content = new global::Avalonia.Controls.TextBlock { Text = "Saved_value" }
            };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(control, "ActionButton");
            session.MainWindow.Content = new global::Avalonia.Controls.StackPanel
            {
                IsEnabled = parentEnabled,
                Children = { control }
            };
            return control;
        });
        var resolver = new HeadlessControlResolver(session.MainWindow);
        var resolvedButton = resolver.Resolve<IButtonControl>(new UiControlDefinition(
            "ActionButton", UiControlType.Button, "ActionButton"));
        await Assert.That(((IReadableTextControl)resolvedButton).Text).IsEqualTo("Saved_value");

        foreach (var canExecute in new[] { false, true, false })
        {
            HeadlessRuntime.Dispatch(() => command.SetCanExecute(canExecute));

            using (Assert.Multiple())
            {
                await Assert.That(HeadlessRuntime.Dispatch(() => button.IsEnabled)).IsTrue();
                await Assert.That(resolvedButton.IsEnabled).IsEqualTo(canExecute && parentEnabled);
            }
        }
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task ResolveControls_IsEnabledTracksDisabledAncestor()
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var controls = HeadlessRuntime.Dispatch(() =>
        {
            var button = new global::Avalonia.Controls.Button();
            var input = new global::Avalonia.Controls.TextBox();
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(button, "ActionButton");
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(input, "ValueInput");
            var ancestor = new global::Avalonia.Controls.Border
            {
                Child = new global::Avalonia.Controls.StackPanel { Children = { button, input } }
            };
            session.MainWindow.Content = ancestor;
            return (Ancestor: ancestor, Button: button, Input: input);
        });
        var resolver = new HeadlessControlResolver(session.MainWindow);
        var resolvedButton = resolver.Resolve<IButtonControl>(new UiControlDefinition(
            "ActionButton", UiControlType.Button, "ActionButton"));
        var resolvedInput = resolver.Resolve<ITextBoxControl>(new UiControlDefinition(
            "ValueInput", UiControlType.TextBox, "ValueInput"));

        foreach (var enabled in new[] { false, true, false })
        {
            HeadlessRuntime.Dispatch(() => { controls.Ancestor.IsEnabled = enabled; });

            using (Assert.Multiple())
            {
                await Assert.That(HeadlessRuntime.Dispatch(() => controls.Button.IsEnabled)).IsTrue();
                await Assert.That(HeadlessRuntime.Dispatch(() => controls.Input.IsEnabled)).IsTrue();
                await Assert.That(resolvedButton.IsEnabled).IsEqualTo(enabled);
                await Assert.That(resolvedInput.IsEnabled).IsEqualTo(enabled);
            }
        }
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [NotInParallel("DesktopUi")]
    public async Task ScopedLookup_RequiresOneMatchInsideScope(int matchCount)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var insideClicks = 0;
        var outsideClicks = 0;
        HeadlessRuntime.Dispatch(() =>
        {
            var scope = new global::Avalonia.Controls.StackPanel { Name = "SelectedScope" };
            global::Avalonia.Automation.AutomationProperties.SetName(scope, "SelectedScope");
            for (var index = 0; index < matchCount; index++)
            {
                var button = new global::Avalonia.Controls.Button { Name = "RepeatedItem" };
                global::Avalonia.Automation.AutomationProperties.SetName(button, "RepeatedItem");
                button.Click += (_, _) => insideClicks++;
                scope.Children.Add(button);
            }

            var outside = new global::Avalonia.Controls.Button { Name = "RepeatedItem" };
            global::Avalonia.Automation.AutomationProperties.SetName(outside, "RepeatedItem");
            outside.Click += (_, _) => outsideClicks++;
            session.MainWindow.Content = new global::Avalonia.Controls.StackPanel
            {
                Children = { scope, outside }
            };
            return true;
        });
        var resolver = new HeadlessControlResolver(session.MainWindow);
        var definition = new UiControlDefinition("SelectedButton", UiControlType.Button,
            "RepeatedItem", UiLocatorKind.Name)
        {
            Scope = new UiControlScope("SelectedScope", UiLocatorKind.Name)
        };

        var dialog = resolver.WithDialog("SelectedDialog",
            new DialogControlParts("Message", "RepeatedItem", LocatorKind: UiLocatorKind.Name))
            .Resolve<IDialogControl>(definition with { PropertyName = "SelectedDialog", ControlType = UiControlType.Dialog });
        Action[] lookups = [() => _ = resolver.Resolve<IButtonControl>(definition), () => dialog.Complete()];
        foreach (var lookup in lookups)
        {
            if (matchCount == 1)
            {
                lookup();
                continue;
            }

            UiControlResolutionException? failure = null;
            try { lookup(); }
            catch (UiControlResolutionException exception) { failure = exception; }
            await Assert.That(failure?.Failure).IsEqualTo(matchCount == 0
                ? UiControlResolutionFailure.NotFound : UiControlResolutionFailure.Ambiguous);
        }

        var clicks = HeadlessRuntime.Dispatch(() => (Inside: insideClicks, Outside: outsideClicks));
        await Assert.That(clicks.Inside).IsEqualTo(matchCount == 1 ? 1 : 0);
        await Assert.That(clicks.Outside).IsEqualTo(0);
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task Resolve_DoesNotFallbackToName_ForAutomationIdLocator_WhenDisabled()
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var resolver = new HeadlessControlResolver(session.MainWindow);
        var definition = new UiControlDefinition(
            "MathTabByName",
            UiControlType.TabItem,
            "Math",
            UiLocatorKind.AutomationId,
            FallbackToName: false);

        Exception? exception = null;
        try
        {
            resolver.Resolve<IUiControl>(definition);
        }
        catch (Exception ex)
        {
            exception = ex;
        }

        await Assert.That(exception is InvalidOperationException).IsEqualTo(true);
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task SelectTabItem_ByStableTabItemControl_SelectsHeadlessTab()
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var page = new MainWindowPage(new HeadlessControlResolver(session.MainWindow));

        page
            .SelectTabItem(static candidate => candidate.ControlMixTabItem)
            .WaitUntilIsSelected(static candidate => candidate.ControlMixTabItem);

        await Assert.That(page.ControlMixTabItem.IsSelected).IsEqualTo(true);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [NotInParallel("DesktopUi")]
    public async Task SelectListBoxItem_ByCapability_SelectsHeadlessItem(bool useAutomationName)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var entries = Enumerable.Range(1, 24).Select(index => new DisplayListEntry($"Item {index}")).ToArray();
        var list = HeadlessRuntime.Dispatch(() =>
        {
            var control = new global::Avalonia.Controls.ListBox
            {
                Height = 100,
                ItemsSource = entries,
                ItemTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<DisplayListEntry>((entry, _) =>
                {
                    var text = new global::Avalonia.Controls.TextBlock
                    {
                        Text = useAutomationName ? "Visual decoration" : entry?.Caption
                    };
                    if (useAutomationName)
                    {
                        global::Avalonia.Automation.AutomationProperties.SetName(text, entry?.Caption);
                    }

                    return text;
                })
            };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(control, "ItemList");
            session.MainWindow.Content = control;
            session.MainWindow.Show();
            session.MainWindow.Dispatcher.RunJobs();
            session.MainWindow.UpdateLayout();
            return control;
        });
        var selectableList = new HeadlessControlResolver(session.MainWindow).Resolve<ISelectableListBoxControl>(
            new UiControlDefinition("ItemList", UiControlType.ListBox, "ItemList"));

        await Assert.That(selectableList.Items.Select(item => item.Text).ToArray())
            .IsEquivalentTo(entries.Select(entry => (string?)entry.Caption).ToArray());
        selectableList.SelectItem("Item 24");
        HeadlessRuntime.Dispatch(() => { list.ScrollIntoView(0); list.UpdateLayout(); });

        using (Assert.Multiple())
        {
            await Assert.That(selectableList.SelectedItemText).IsEqualTo("Item 24");
            await Assert.That(HeadlessRuntime.Dispatch(() => list.SelectedItem)).IsSameReferenceAs(entries[23]);
        }

        HeadlessRuntime.Dispatch(() => { list.ItemsSource = entries.Append(new DisplayListEntry("Item 24")).ToArray(); });
        var duplicate = Assert.Throws<InvalidOperationException>(() => selectableList.SelectItem("Item 24"));
        var exactDuplicate = Assert.Throws<InvalidOperationException>(() =>
            ((IExactSelectableListBoxControl)selectableList).SelectItemExact("Item 24"));
        await Assert.That(duplicate.Message).Contains("ambiguous");
        await Assert.That(exactDuplicate.Message).Contains("ambiguous");
        await Assert.That(HeadlessRuntime.Dispatch(() => list.SelectedItem)).IsSameReferenceAs(entries[23]);
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task MultiSelectItemsSurface_UsesComboBoxAsZeroOrOneValueSet()
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var resolver = new HeadlessControlResolver(session.MainWindow);
        var items = resolver.Resolve<IMultiSelectItemsControl>(new UiControlDefinition(
            "OperationFilterItems",
            UiControlType.ComboBox,
            "OperationCombo"));

        items.SetSelectedItems(["LCM"]);
        var selected = items.SelectedItems;
        items.SetSelectedItems([]);

        using (Assert.Multiple())
        {
            await Assert.That(selected).IsEquivalentTo(["LCM"]);
            await Assert.That(items.SelectedItems).IsEmpty();
        }
    }

    [Test]
    [Arguments(0, false)]
    [Arguments(34, false)]
    [Arguments(58, false)]
    [Arguments(58, true)]
    [NotInParallel("DesktopUi")]
    public async Task MultiSelectItemsSurface_UsesRenderedListCaptionsForObjectItems(int checkboxItemCount, bool captionOnAttachment)
    {
        var checkboxRows = checkboxItemCount > 0;
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var entries = checkboxRows
            ? Enumerable.Range(0, checkboxItemCount).Select(index => new DisplayListEntry(index == 11 ? "Экспорт" : $"Customer {index + 1:00}")).ToArray()
            : [new DisplayListEntry("Customer A"), new DisplayListEntry("Customer B")];
        if (captionOnAttachment) entries[1].IsChecked = true;
        var selectionStarted = false;
        var revisitedUnchangedRow = false;
        var list = HeadlessRuntime.Dispatch(() =>
        {
            var control = new global::Avalonia.Controls.ListBox
            {
                Height = checkboxItemCount == 34 ? 450 : 150,
                Width = 360,
                ItemsSource = entries,
                SelectionMode = checkboxRows ? SelectionMode.Multiple : SelectionMode.Single,
                AutoScrollToSelectedItem = true
            };
            control.ItemTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<DisplayListEntry>((entry, _) =>
            {
                if (checkboxRows)
                {
                    var checkBox = new global::Avalonia.Controls.CheckBox
                    {
                        Content = captionOnAttachment ? "Loading" : entry?.Caption
                    };
                    AutomationProperties.SetName(checkBox, captionOnAttachment ? "Loading" : entry?.Caption);
                    if (captionOnAttachment)
                        checkBox.AttachedToVisualTree += (_, _) =>
                        {
                            if (selectionStarted && ReferenceEquals(entry, entries[entries.Length / 2]))
                                revisitedUnchangedRow = true;
                            checkBox.Content = entry?.Caption;
                            AutomationProperties.SetName(checkBox, entry?.Caption);
                        };
                    checkBox.Bind(global::Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty,
                        new global::Avalonia.Data.Binding(nameof(DisplayListEntry.IsChecked))
                        { Source = entry, Mode = global::Avalonia.Data.BindingMode.TwoWay });
                    checkBox.PropertyChanged += (_, args) =>
                    {
                        if (args.Property != global::Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty
                            || !checkBox.IsAttachedToVisualTree()) return;
                        if (captionOnAttachment && ReferenceEquals(entry, entries[0]) && checkBox.IsChecked == true)
                            selectionStarted = true;
                        var index = Array.IndexOf(entries, entry);
                        if (checkBox.IsChecked == true) control.Selection.Select(index);
                        else control.Selection.Deselect(index);
                    };
                    return checkBox;
                }
                var text = new global::Avalonia.Controls.TextBlock { Text = entry?.Caption };
                AutomationProperties.SetName(text, entry?.Caption);
                return text;
            });
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(control, "CustomerResults");
            session.MainWindow.Content = new global::Avalonia.Controls.StackPanel
            {
                Children =
                {
                    new global::Avalonia.Controls.ListBox { ItemsSource = new[] { "Service item" }, Height = 40 },
                    control
                }
            };
            session.MainWindow.Show();
            session.MainWindow.Dispatcher.RunJobs();
            session.MainWindow.UpdateLayout();
            return control;
        });
        var items = new HeadlessControlResolver(session.MainWindow).Resolve<IMultiSelectItemsControl>(
            new UiControlDefinition("CustomerResults", UiControlType.ListBox, "CustomerResults"));

        if (checkboxRows)
            await Assert.That(HeadlessRuntime.Dispatch(() => list.GetRealizedContainers().Count())).IsLessThan(entries.Length);
        IReadOnlyList<string> available;
        if (checkboxItemCount == 34)
        {
            await Assert.That(HeadlessRuntime.Dispatch(() => list.ContainerFromIndex(11) is not null)).IsTrue();
            available = items.SetSelectedItemsAndGetAvailableItems(["Экспорт"]);
            await Assert.That(entries[11].IsChecked).IsTrue();
            await Assert.That(HeadlessRuntime.Dispatch(() => list.SelectedItems!.Cast<object>().Single()))
                .IsSameReferenceAs(entries[11]);
            await Assert.That(items.SelectedItems).IsEquivalentTo(["Экспорт"]);
        }
        else
        {
            available = items.Items;
        }
        if (checkboxRows)
        {
            items.SetSelectedItems([entries[0].Caption]);
            if (captionOnAttachment)
            {
                await Assert.That(revisitedUnchangedRow).IsFalse();
                await Assert.That(entries[1].IsChecked).IsFalse();
            }
            await Assert.That(items.SelectedItems).IsEquivalentTo([entries[0].Caption]);
        }
        var expected = checkboxRows ? new[] { entries[0].Caption, entries[entries.Length / 2].Caption, entries[^1].Caption } : ["Customer B"];
        items.SetSelectedItems(expected);

        using (Assert.Multiple())
        {
            await Assert.That(available).IsEquivalentTo(entries.Select(entry => entry.Caption));
            await Assert.That(items.SelectedItems).IsEquivalentTo(expected);
            if (!checkboxRows)
                await Assert.That(HeadlessRuntime.Dispatch(() => list.SelectedItem)).IsSameReferenceAs(entries[1]);
            else
                await Assert.That(entries.Where(entry => entry.IsChecked).Select(entry => entry.Caption)).IsEquivalentTo(expected);
        }
        if (checkboxRows)
        {
            items.SetSelectedItems(available);
            await Assert.That(items.SelectedItems).IsEquivalentTo(available);
        }
        items.SetSelectedItems([]);
        await Assert.That(items.SelectedItems).IsEmpty();
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task MultiSelectItemsSurface_UsesRenderedCheckBoxCaptionsForObjectItems()
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var entries = new[] { new DisplayListEntry("Not canceled"), new DisplayListEntry("Canceled") };
        HeadlessRuntime.Dispatch(() =>
        {
            var panel = new global::Avalonia.Controls.StackPanel();
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(panel, "CancelResults");
            foreach (var entry in entries)
            {
                panel.Children.Add(new global::Avalonia.Controls.CheckBox
                {
                    Content = entry,
                    ContentTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<DisplayListEntry>((value, _) =>
                        new global::Avalonia.Controls.TextBlock { Text = value?.Caption })
                });
            }

            session.MainWindow.Content = panel;
            session.MainWindow.Show();
            session.MainWindow.Dispatcher.RunJobs();
            session.MainWindow.UpdateLayout();
        });
        var items = new HeadlessControlResolver(session.MainWindow).Resolve<IMultiSelectItemsControl>(
            new UiControlDefinition("CancelResults", UiControlType.ListBox, "CancelResults"));

        var available = items.Items;
        items.SetSelectedItems(["Not canceled"]);

        using (Assert.Multiple())
        {
            await Assert.That(available).IsEquivalentTo(["Not canceled", "Canceled"]);
            await Assert.That(items.SelectedItems).IsEquivalentTo(["Not canceled"]);
        }
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task ResolveAvaloniaDataGrid_ByAutomationId_ReadsBoundRowsAndCells()
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var page = new MainWindowPage(new HeadlessControlResolver(session.MainWindow));

        page
            .SelectTabItem(static candidate => candidate.DataGridTabItem)
            .EnterText(static candidate => candidate.DataGridRowsInput, "5")
            .ClickButton(static candidate => candidate.BuildGridButton)
            .WaitUntilNameEquals(static candidate => candidate.GridResultLabel, "Grid rows: 5")
            .WaitUntilGridRowsAtLeast(static candidate => candidate.DemoDataGrid, 5)
            .WaitUntilGridCellEquals(
                static candidate => candidate.DemoDataGrid,
                GridRowSelector.ByCell("Row", "R3"),
                "Value",
                "13")
            .WaitUntilGridCellEquals(
                static candidate => candidate.DemoDataGrid,
                GridRowSelector.ByCell("Row", "R3"),
                "Parity",
                "Odd");

        using (Assert.Multiple())
        {
            await Assert.That(page.DemoDataGrid is IAddressableGridControl).IsTrue();
            await Assert.That(page.DemoDataGrid is IGridColumnMetadataControl).IsTrue();
            await Assert.That(page.DemoDataGrid.Rows.Count).IsGreaterThanOrEqualTo(5);
            await Assert.That(page.DemoDataGrid.GetRowByIndex(2)!.Cells[0].Value).IsEqualTo("R3");
            await Assert.That(page.DemoDataGrid.GetRowByIndex(2)!.Cells[1].Value).IsEqualTo("13");
            await Assert.That(page.DemoDataGrid.GetRowByIndex(2)!.Cells[2].Value).IsEqualTo("Odd");
        }
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task OpenGridRow_DoubleTapsTheResolvedVisualRow()
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        HeadlessRuntime.Dispatch(() =>
        {
            session.MainWindow.Show();
            session.MainWindow.Dispatcher.RunJobs();
            session.MainWindow.UpdateLayout();
        });
        var page = new MainWindowPage(new HeadlessControlResolver(session.MainWindow));

        page
            .SelectTabItem(static candidate => candidate.DataGridTabItem)
            .EnterText(static candidate => candidate.DataGridRowsInput, "3")
            .ClickButton(static candidate => candidate.BuildGridButton)
            .WaitUntilGridRowsAtLeast(static candidate => candidate.DemoDataGrid, 3)
            .OpenGridRow(static candidate => candidate.DemoDataGrid, GridRowSelector.ByCell("Row", "R2"));

        await Assert.That(page.GridOpenMarkerLabel.Text).IsEqualTo("Opened row: R2");
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    [NotInParallel("DesktopUi")]
    public async Task CompositeGridCombo_ChangesSelectedValueInsteadOfOnlyInputText(
        bool delayedResults,
        bool requiresPointerCommit)
    {
        const string fixtureVariable = "APPAUTOMATION_FLAUI_GRID_COMPOSITE_COMBO";
        var previous = Environment.GetEnvironmentVariable(fixtureVariable);
        const string delayVariable = "APPAUTOMATION_GRID_COMBO_DELAY_RESULTS";
        var previousDelay = Environment.GetEnvironmentVariable(delayVariable);
        const string confirmationVariable = "APPAUTOMATION_GRID_COMBO_REQUIRE_POINTER_COMMIT";
        var previousConfirmation = Environment.GetEnvironmentVariable(confirmationVariable);
        Environment.SetEnvironmentVariable(fixtureVariable, "1");
        Environment.SetEnvironmentVariable(delayVariable, delayedResults ? "1" : null);
        Environment.SetEnvironmentVariable(confirmationVariable, requiresPointerCommit ? "1" : null);
        try
        {
            using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
            HeadlessRuntime.Dispatch(() =>
            {
                session.MainWindow.Show();
                session.MainWindow.Dispatcher.RunJobs();
                session.MainWindow.UpdateLayout();
            });
            var catalog = CreateCompositeGridComboCatalog();
            var page = new MainWindowPage(
                new HeadlessControlResolver(session.MainWindow).WithGridAutomation(catalog));
            page.SelectTabItem(static candidate => candidate.DataGridTabItem);

            page.SelectGridCellComboItem(
                static candidate => candidate.ArmComplexDataGridControl,
                GridRowSelector.ByCell("Key", "ARM-02"),
                "State",
                "Closed");

            await Assert.That(GridValueReader.ReadCellText(
                page.ArmComplexDataGridControl,
                GridRowSelector.ByCell("Key", "ARM-02"),
                "State")).IsEqualTo("Closed");
            await Assert.That(GridValueReader.ReadCellText(
                page.ArmComplexDataGridControl,
                GridRowSelector.ByCell("Key", "ARM-01"),
                "State")).IsEqualTo("Open");
            var committedState = HeadlessRuntime.Dispatch(() =>
                ((global::DotnetDebug.Avalonia.MainWindowViewModel)session.MainWindow.DataContext!)
                    .ArmGridRows.Single(static row => row.Key == "ARM-02").State);
            await Assert.That(committedState).IsEqualTo("Closed");
        }
        finally
        {
            Environment.SetEnvironmentVariable(fixtureVariable, previous);
            Environment.SetEnvironmentVariable(delayVariable, previousDelay);
            Environment.SetEnvironmentVariable(confirmationVariable, previousConfirmation);
        }
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task CompositeGridCombo_RejectsMissingOptionWithoutWritingReadOnlyInput()
    {
        const string fixtureVariable = "APPAUTOMATION_FLAUI_GRID_COMPOSITE_COMBO";
        var previous = Environment.GetEnvironmentVariable(fixtureVariable);
        Environment.SetEnvironmentVariable(fixtureVariable, "1");
        try
        {
            using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
            var textChanges = 0;
            HeadlessRuntime.Dispatch(() =>
            {
                session.MainWindow.Show();
                var grid = session.MainWindow.FindControl<DataGrid>("ArmComplexDataGridControl")!;
                grid.PreparingCellForEdit += (_, args) =>
                {
                    var input = args.EditingElement.GetVisualDescendants().OfType<TextBox>().Single();
                    input.TextChanged += (_, _) =>
                    {
                        if (input.Text != "Pending") textChanges++;
                    };
                };
            });
            var page = new MainWindowPage(new HeadlessControlResolver(session.MainWindow)
                .WithGridAutomation(CreateCompositeGridComboCatalog()));
            page.SelectTabItem(static candidate => candidate.DataGridTabItem);
            Exception? failure = null;
            try
            {
                page.SelectGridCellComboItem(static candidate => candidate.ArmComplexDataGridControl,
                    GridRowSelector.ByCell("Key", "ARM-02"), "State", "Missing option", timeoutMs: 1000);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            await Assert.That(failure).IsNotNull();
            await Assert.That(textChanges).IsEqualTo(0);
            await Assert.That(GridValueReader.ReadCellText(page.ArmComplexDataGridControl,
                GridRowSelector.ByCell("Key", "ARM-02"), "State")).IsEqualTo("Pending");
        }
        finally
        {
            Environment.SetEnvironmentVariable(fixtureVariable, previous);
        }
    }

    [Test]
    [Arguments("ARM-01", "Новый", "Запланирован", false, false, false, false)]
    [Arguments("ARM-02", "Новый", "Готов", false, false, false, false)]
    [Arguments("ARM-03", "Новый", "Запланирован", true, false, false, false)]
    [Arguments("ARM-02", "Готов", "Новый", false, false, false, false)]
    [Arguments("ARM-02", "Новый", "Готов", false, true, false, false)]
    [Arguments("ARM-02", "Новый", "Готов", false, false, true, false)]
    [Arguments("ARM-01", "🚚 ⚪ Не отгружен", "🚚 🟡 Частично отгружен", false, false, false, true)]
    [Arguments("ARM-03", "🚚 ⚪ Не отгружен", "🚚 🟡 Частично отгружен", true, false, false, true)]
    [Arguments("ARM-02", "🚚 🟡 Частично отгружен", "🚚 ⚪ Не отгружен", false, false, false, true)]
    [Arguments("ARM-02", "🚚 ⚪ Не отгружен", "🚚 🟡 Частично отгружен", false, true, false, true)]
    [NotInParallel("DesktopUi")]
    public async Task NativeCompositeGridCombo_CommitsTypedValueAndRowThroughUiParts(
        string rowKey, string initial, string expected, bool afterNavigation, bool cancel, bool expireDuringSelection, bool enumItems)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var rows = Enumerable.Range(0, 3).Select(index => enumItems
            ? (object)new EnumGridRow($"ARM-{index + 1:00}", ShipmentValue(initial))
            : new global::DotnetDebug.Avalonia.ArmDesktopGridRowViewModel(index, "Value", initial, "Red")).ToArray();
        static string KeyOf(object row) => row is EnumGridRow typed ? typed.Key
            : ((global::DotnetDebug.Avalonia.ArmDesktopGridRowViewModel)row).Key;
        static string StateOf(object row) => row is EnumGridRow typed ? ShipmentText(typed.State)
            : ((global::DotnetDebug.Avalonia.ArmDesktopGridRowViewModel)row).State;
        Eremex.AvaloniaUI.Controls.Editors.ComboBoxEditor? selectedEditor = null;
        Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl? nativeGrid = null;
        var keyboardSelections = 0;
        var timedInteractions = 0;
        var popupOpens = 0;
        var valueInputs = 0;
        var declaredValueInput = enumItems && afterNavigation;
        HeadlessRuntime.Dispatch(() =>
        {
            var grid = new Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl
            { ItemsSource = rows, AllowEditing = true, Height = 300 };
            nativeGrid = grid;
            if (declaredValueInput)
                grid.AddHandler(global::Avalonia.Input.InputElement.KeyDownEvent, (_, key) =>
                {
                    if (key.Key == global::Avalonia.Input.Key.Enter) key.Handled = true;
                }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(grid, "ArmComplexDataGridControl");
            grid.Columns.Add(new Eremex.AvaloniaUI.Controls.DataGrid.GridColumn
            { Header = "Key", FieldName = "Key", ReadOnly = true });
            grid.Columns.Add(new Eremex.AvaloniaUI.Controls.DataGrid.GridColumn
            {
                Header = "State",
                FieldName = "State",
                EditorProperties = new Eremex.AvaloniaUI.Controls.Editors.ComboBoxEditorProperties
                {
                    ItemsSource = enumItems
                        ? new Eremex.AvaloniaUI.Controls.Common.EnumItemsSource { EnumType = typeof(ShipmentState) }
                        : new[] { "Новый", "Запланирован", "Готов" }
                }
            });
            grid.ShownEditor += (_, args) =>
            {
                if (args.Editor is not Eremex.AvaloniaUI.Controls.Editors.ComboBoxEditor editor) return;
                selectedEditor = editor;
                editor.PropertyChanged += (_, change) =>
                {
                    if (change.Property == Eremex.AvaloniaUI.Controls.Editors.PopupEditor.IsPopupOpenProperty
                        && editor.IsPopupOpen)
                    {
                        popupOpens++;
                    }
                };
                editor.AddHandler(global::Avalonia.Input.InputElement.KeyDownEvent, (_, key) =>
                {
                    if (key.Key == global::Avalonia.Input.Key.Enter) keyboardSelections++;
                    if (key.Key is global::Avalonia.Input.Key.Down or global::Avalonia.Input.Key.Up)
                    {
                        if (expireDuringSelection && ++timedInteractions == 1) Thread.Sleep(1100);
                    }
                }, global::Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
                var registeredInputs = new HashSet<Control>();
                editor.TemplateApplied += (_, _) => ConfigureParts();
                editor.LayoutUpdated += (_, _) => ConfigureParts();
                ConfigureParts();

                void ConfigureParts()
                {
                    if (editor.RealEditor is Control input)
                    {
                        global::Avalonia.Automation.AutomationProperties.SetAutomationId(input, "GridCombo_Input");
                        if (declaredValueInput && input is global::Avalonia.Controls.TextBox text
                            && registeredInputs.Add(input))
                            text.TextChanged += (_, _) =>
                            {
                                var item = editor.ItemsSource?.Cast<Eremex.AvaloniaUI.Controls.Common.EnumMemberInfo>()
                                    .SingleOrDefault(item => item.Name == text.Text);
                                if (item is null) return;
                                valueInputs++;
                                editor.SelectedItem = item;
                                editor.EditorValue = item.Id;
                            };
                    }
                    var open = editor.GetVisualDescendants().OfType<Control>()
                        .FirstOrDefault(static part => part.Name == "PART_PopupOpenButton");
                    if (open is not null)
                        global::Avalonia.Automation.AutomationProperties.SetAutomationId(open, "GridCombo_Open");
                    if (editor.PopupContent is Control popup)
                    {
                        var results = popup.GetVisualDescendants().OfType<ListBox>()
                            .Prepend(popup as ListBox).FirstOrDefault(static part => part?.Name == "PART_ItemsSelector");
                        if (results is not null)
                            global::Avalonia.Automation.AutomationProperties.SetAutomationId(results, "GridCombo_Results");
                    }
                }
            };
            var gridTab = new TabItem { Header = "Grid", Content = grid };
            var otherTab = new TabItem { Header = "Other", Content = new TextBlock { Text = "Other view" } };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(gridTab, "DataGridTabItem");
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(otherTab, "ArmDesktopTabItem");
            session.MainWindow.Content = new TabControl { ItemsSource = new[] { gridTab, otherTab }, SelectedIndex = 0 };
            session.MainWindow.Show();
            session.MainWindow.UpdateLayout();
        });
        var catalog = new GridAutomationCatalog().Add(GridAutomationDefinition.ByAutomationIds(
                "ArmComplexDataGridControl", "ArmComplexDataGridControl", "ArmComplexDataGridControl")
            .WithColumns(GridColumnDefinition.Auto("Key"),
                GridColumnDefinition.Auto("State").AsValue(GridCellValueKind.Selection)
                    .EditWith(GridCellEditorKind.ComboBox, new GridCellEditorParts(
                        Input: new GridRelativeLocator("GridCombo_Input"),
                        Results: new GridRelativeLocator("GridCombo_Results", GridRelativeLocatorScope.DetachedPopup),
                        OpenButton: new GridRelativeLocator("GridCombo_Open"))))
            .IdentifyRowsBy("Key"));
        var page = new MainWindowPage(new HeadlessControlResolver(session.MainWindow).WithGridAutomation(catalog));
        if (afterNavigation)
            page.SelectTabItem(static candidate => candidate.ArmDesktopTabItem)
                .SelectTabItem(static candidate => candidate.DataGridTabItem);
        if (expireDuringSelection)
        {
            Exception? failure = null;
            try
            {
                page.SelectGridCellComboItem(static candidate => candidate.ArmComplexDataGridControl,
                    GridRowSelector.ByCell("Key", rowKey), "State", expected, timeoutMs: 1000);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            await Assert.That(failure).IsNotNull();
            await Assert.That(timedInteractions).IsEqualTo(1);
            await Assert.That(keyboardSelections).IsEqualTo(0);
            await Assert.That(HeadlessRuntime.Dispatch(() => rows.All(row => StateOf(row) == initial))).IsTrue();
            await Assert.That(HeadlessRuntime.Dispatch(() => nativeGrid?.ActiveEditor is null)).IsTrue();
            return;
        }
        page.SelectGridCellComboItem(static candidate => candidate.ArmComplexDataGridControl,
            GridRowSelector.ByCell("Key", rowKey), "State", expected,
            commitMode: cancel ? GridCellEditCommitMode.Cancel : GridCellEditCommitMode.Commit);
        if (!cancel)
        {
            await Assert.That(HeadlessRuntime.Dispatch(() => selectedEditor?.EditorValue))
                .IsEqualTo(enumItems ? (object)ShipmentValue(expected) : expected);
            if (!enumItems)
                await Assert.That(HeadlessRuntime.Dispatch(() => selectedEditor?.SelectedItem?.ToString())).IsEqualTo(expected);
        }
        if (cancel) await Assert.That(keyboardSelections).IsEqualTo(0);
        if (declaredValueInput)
        {
            await Assert.That(valueInputs > 0).IsTrue();
            await Assert.That(keyboardSelections).IsEqualTo(0);
        }
        await Assert.That(popupOpens).IsEqualTo(1);
        await Assert.That(HeadlessRuntime.Dispatch(() => nativeGrid?.ActiveEditor is null)).IsTrue();
        page.SelectTabItem(static candidate => candidate.ArmDesktopTabItem)
            .SelectTabItem(static candidate => candidate.DataGridTabItem);
        await Assert.That(GridValueReader.ReadCellText(page.ArmComplexDataGridControl,
            GridRowSelector.ByCell("Key", rowKey), "State")).IsEqualTo(cancel ? initial : expected);
        await Assert.That(HeadlessRuntime.Dispatch(() => StateOf(rows.Single(row => KeyOf(row) == rowKey))))
            .IsEqualTo(cancel ? initial : expected);
        await Assert.That(HeadlessRuntime.Dispatch(() => rows.Where(row => KeyOf(row) != rowKey).All(row => StateOf(row) == initial)))
            .IsTrue();

        var secondRow = KeyOf(rows.First(row => KeyOf(row) != rowKey));
        var nextState = enumItems ? ShipmentText(ShipmentState.Shipped)
            : expected == "Готов" ? "Запланирован" : "Готов";
        page.SelectGridCellComboItem(static candidate => candidate.ArmComplexDataGridControl,
            GridRowSelector.ByCell("Key", secondRow), "State", nextState);
        await Assert.That(GridValueReader.ReadCellText(page.ArmComplexDataGridControl,
            GridRowSelector.ByCell("Key", secondRow), "State")).IsEqualTo(nextState);
        await Assert.That(GridValueReader.ReadCellText(page.ArmComplexDataGridControl,
            GridRowSelector.ByCell("Key", rowKey), "State")).IsEqualTo(cancel ? initial : expected);
        await Assert.That(HeadlessRuntime.Dispatch(() => nativeGrid?.ActiveEditor is null)).IsTrue();
    }

    public enum ShipmentState
    {
        [System.ComponentModel.DataAnnotations.Display(Name = "🚚 ⚪ Не отгружен")] NotShipped,
        [System.ComponentModel.DataAnnotations.Display(Name = "🚚 🟡 Частично отгружен")] PartiallyShipped,
        [System.ComponentModel.DataAnnotations.Display(Name = "🚚 🟢 Отгружен")] Shipped
    }

    public sealed class EnumGridRow(string key, ShipmentState state)
    {
        [System.ComponentModel.DataAnnotations.Key] public string Key { get; } = key;
        public ShipmentState State { get; set; } = state;
    }

    private static string ShipmentText(ShipmentState value) => value switch
    {
        ShipmentState.NotShipped => "🚚 ⚪ Не отгружен",
        ShipmentState.PartiallyShipped => "🚚 🟡 Частично отгружен",
        _ => "🚚 🟢 Отгружен"
    };

    private static ShipmentState ShipmentValue(string text) => Enum.GetValues<ShipmentState>()
        .Single(value => ShipmentText(value) == text);

    private static GridAutomationCatalog CreateCompositeGridComboCatalog() => new GridAutomationCatalog().Add(
        GridAutomationDefinition.ByAutomationIds(
                "ArmComplexDataGridControl", "ArmComplexDataGridControl", "ArmComplexDataGridControl")
            .WithColumns(
                GridColumnDefinition.Auto("Key").ReadIdentityFromRow(GridRowAutomationProperty.ItemStatus),
                GridColumnDefinition.Auto("State").AsValue(GridCellValueKind.Selection)
                    .EditWith(GridCellEditorKind.ComboBox, new GridCellEditorParts(
                        Input: new GridRelativeLocator("GridCombo_Input"),
                        Results: new GridRelativeLocator("GridCombo_Results", GridRelativeLocatorScope.DetachedPopup),
                        OpenButton: new GridRelativeLocator("GridCombo_Open", GridRelativeLocatorScope.GridRoot))))
            .IdentifyRowsBy("Key"));

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [NotInParallel("DesktopUi")]
    public async Task NestedGridOpenRow_IgnoresContainersWithoutRowContext(bool clippedWideRow)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var first = new VisualGridTestRow("ROW-A");
        var second = new VisualGridTestRow("ROW-B");
        var targetPresses = 0;
        var opened = new List<string>();
        var rowWidth = 0d;
        var deliveredX = 0d;
        HeadlessRuntime.Dispatch(() =>
        {
            var grid = new VisualGridTestHost { ItemsSource = [first, second] };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(grid, "NestedGrid");
            grid.Children.Add(new global::Avalonia.Controls.Border
            {
                Width = 300,
                Height = 30,
                Background = global::Avalonia.Media.Brushes.Transparent,
                DataContext = null
            });
            grid.Children.Add(new global::Avalonia.Controls.Border
            {
                Width = 300,
                Height = 30,
                Background = global::Avalonia.Media.Brushes.Transparent,
                DataContext = new VisualGridRowContext(first)
            });
            var target = new global::Avalonia.Controls.Border
            {
                Width = clippedWideRow ? 2419 : 300,
                Height = 30,
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left,
                Background = global::Avalonia.Media.Brushes.Transparent,
                DataContext = new VisualGridRowContext(second)
            };
            target.AddHandler(
                global::Avalonia.Input.InputElement.PointerPressedEvent,
                (_, pointer) =>
                {
                    targetPresses++;
                    deliveredX = pointer.GetPosition(session.MainWindow).X;
                },
                global::Avalonia.Interactivity.RoutingStrategies.Bubble);
            target.DoubleTapped += (_, _) => opened.Add(second.Key);
            grid.Children.Add(clippedWideRow
                ? new Border
                {
                    Child = target,
                    Width = 320,
                    Height = 30,
                    ClipToBounds = true,
                    HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left
                }
                : target);
            session.MainWindow.Content = grid;
            session.MainWindow.Show();
            session.MainWindow.Dispatcher.RunJobs();
            session.MainWindow.UpdateLayout();
            rowWidth = target.Bounds.Width;
        });
        var catalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("NestedGrid", "NestedGrid", "NestedGrid")
                .WithColumns(GridColumnDefinition.Auto("Key"))
                .IdentifyRowsBy("Key"));
        var gridControl = new HeadlessControlResolver(session.MainWindow)
            .WithGridAutomation(catalog)
            .Resolve<IGridControl>(new UiControlDefinition(
                "NestedGrid", UiControlType.Grid, "NestedGrid"));

        ((IAddressableGridControl)gridControl).OpenRow(
            GridRowSelector.ByCell("Key", "ROW-B"), 5000);

        await Assert.That(targetPresses).IsEqualTo(2);
        await Assert.That(opened).IsEquivalentTo(new[] { "ROW-B" });
        if (clippedWideRow)
        {
            await Assert.That(rowWidth).IsGreaterThan(2000d);
            await Assert.That(deliveredX).IsLessThan(320d);
        }
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task NestedGridOutsideViewport_CapturesAndOpensStableRow()
    {
        const string fixtureVariable = "APPAUTOMATION_NESTED_GRID_OUTSIDE_VIEWPORT";
        var previous = Environment.GetEnvironmentVariable(fixtureVariable);
        Environment.SetEnvironmentVariable(fixtureVariable, "1");
        try
        {
            using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
            HeadlessRuntime.Dispatch(() =>
            {
                session.MainWindow.Show();
                session.MainWindow.Dispatcher.RunJobs();
                session.MainWindow.UpdateLayout();
            });
            var page = new MainWindowPage(new HeadlessControlResolver(session.MainWindow)
                .WithGridAutomation(DotnetDebug.AppAutomation.Configuration.SampleGridAutomation.CreateHeadlessCatalog()));
            page.SelectTabItem(static candidate => candidate.DataGridTabItem);

            var row = GridRowKeyReader.Capture(page.ArmComplexDataGridControl, 0);
            page.OpenGridRow(static candidate => candidate.ArmComplexDataGridControl, row);

            using (Assert.Multiple())
            {
                await Assert.That(row.Conditions.Single().Value).IsEqualTo("ARM-01");
                await Assert.That(page.GridOpenMarkerLabel.Text).IsEqualTo("Opened row: ARM-01");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(fixtureVariable, previous);
        }
    }

    [Test]
    [Arguments(1, false, false)]
    [Arguments(47, false, false)]
    [Arguments(1, true, false)]
    [Arguments(63, false, true)]
    [NotInParallel("DesktopUi")]
    public async Task OpenGridRow_DoubleClicksTheStableNativeRowAfterVirtualization(
        int index, bool reverseSort, bool focusTargetBeforeOpening)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var rows = Enumerable.Range(0, 64).Select(i => new VisualGridTestRow($"ROW-{i:00}")).ToArray();
        var opened = new List<string>();
        var native = HeadlessRuntime.Dispatch(() =>
        {
            var grid = new Eremex.AvaloniaUI.Controls.DataGrid.DataGridControl
            {
                ItemsSource = rows,
                Height = 180,
                Width = 300,
                ShowGroupPanel = false,
                SelectionMode = Eremex.AvaloniaUI.Controls.DataControl.RowSelectionMode.Multiple,
                AutoScrollToFocusedRow = false,
                AllowEditing = false
            };
            AutomationProperties.SetAutomationId(grid, "VirtualizedGrid");
            grid.Columns.Add(new Eremex.AvaloniaUI.Controls.DataGrid.GridColumn
            {
                FieldName = nameof(VisualGridTestRow.Key),
                Header = "Key",
                SortIndex = 0,
                SortDirection = System.ComponentModel.ListSortDirection.Ascending
            });
            grid.RowClick += (_, args) =>
            {
                if (args.ClickCount == 2 && grid.GetSourceItemByRowIndex(args.RowIndex) is VisualGridTestRow row)
                    opened.Add(row.Key);
            };
            session.MainWindow.Content = grid;
            session.MainWindow.Show();
            session.MainWindow.Dispatcher.RunJobs();
            session.MainWindow.UpdateLayout();
            return grid;
        });
        var catalog = new GridAutomationCatalog().Add(
            GridAutomationDefinition.ByAutomationIds("VirtualizedGrid", "VirtualizedGrid", "VirtualizedGrid")
                .WithColumns(GridColumnDefinition.Auto(nameof(VisualGridTestRow.Key)))
                .IdentifyRowsBy(nameof(VisualGridTestRow.Key)));
        var gridControl = new HeadlessControlResolver(session.MainWindow).WithGridAutomation(catalog)
            .Resolve<IGridControl>(new UiControlDefinition("VirtualizedGrid", UiControlType.Grid, "VirtualizedGrid"));
        var selector = index == 1
            ? GridRowKeyReader.Capture(gridControl, index)
            : GridRowSelector.ByCell(nameof(VisualGridTestRow.Key), rows[index].Key);
        var (isRealized, currentIndex, focusedIndex) = HeadlessRuntime.Dispatch(() =>
        {
            if (reverseSort)
            {
                native.Columns[0].SortDirection = System.ComponentModel.ListSortDirection.Descending;
                native.Dispatcher.RunJobs();
                session.MainWindow.UpdateLayout();
            }

            if (focusTargetBeforeOpening)
            {
                native.FocusedRowIndex = native.FindRowByItem(rows[index]);
                native.Dispatcher.RunJobs();
                session.MainWindow.UpdateLayout();
            }

            return (native.GetVisualDescendants()
                    .OfType<Eremex.AvaloniaUI.Controls.DataGrid.Visuals.DataGridRowControl>()
                    .Any(row => ReferenceEquals(row.DataContext, rows[index])),
                native.FindRowByItem(rows[index]), native.FocusedRowIndex);
        });
        await Assert.That(currentIndex).IsEqualTo(reverseSort ? 63 - index : index);
        await Assert.That(isRealized).IsEqualTo(index == 1 && !reverseSort);
        if (focusTargetBeforeOpening) await Assert.That(focusedIndex).IsEqualTo(index);

        ((IAddressableGridControl)gridControl).OpenRow(selector, 5000);

        await Assert.That(opened).IsEquivalentTo(new[] { rows[index].Key });
    }

    private sealed record VisualGridTestRow(string Key);

    private sealed record VisualGridRowContext(VisualGridTestRow Row);

    private sealed record VisualGridTestColumn(string FieldName);

    private sealed class VisualGridTestHost : global::Avalonia.Controls.StackPanel
    {
        public object[] ItemsSource { get; set; } = [];

        public VisualGridTestColumn[] Columns { get; } = [new("Key")];
    }

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task OpenGridRow_RejectsAnOccludedRowInsteadOfReportingGestureSuccess()
    {
        var overlayPresses = 0;
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        HeadlessRuntime.Dispatch(() =>
        {
            session.MainWindow.Show();
            session.MainWindow.Dispatcher.RunJobs();
            session.MainWindow.UpdateLayout();
        });
        var page = new MainWindowPage(new HeadlessControlResolver(session.MainWindow));
        page
            .SelectTabItem(static candidate => candidate.DataGridTabItem)
            .EnterText(static candidate => candidate.DataGridRowsInput, "3")
            .ClickButton(static candidate => candidate.BuildGridButton)
            .WaitUntilGridRowsAtLeast(static candidate => candidate.DemoDataGrid, 3);

        HeadlessRuntime.Dispatch(() =>
        {
            var originalContent = (global::Avalonia.Controls.Control)session.MainWindow.Content!;
            session.MainWindow.Content = null;
            var root = new global::Avalonia.Controls.Grid();
            root.Children.Add(originalContent);
            var overlay = new global::Avalonia.Controls.Border
            {
                Background = global::Avalonia.Media.Brushes.Transparent,
                IsHitTestVisible = true
            };
            overlay.PointerPressed += (_, _) => overlayPresses++;
            root.Children.Add(overlay);
            session.MainWindow.Content = root;
            session.MainWindow.Dispatcher.RunJobs();
            session.MainWindow.UpdateLayout();
        });

        var failure = Assert.Throws<InvalidOperationException>(() =>
            ((IAddressableGridControl)page.DemoDataGrid).OpenRow(
                GridRowSelector.ByCell("Row", "R2"), 5000));
        await Assert.That(failure.Message).Contains("occluded");
        await Assert.That(overlayPresses).IsEqualTo(0);
        await Assert.That(page.GridOpenMarkerLabel.Text).IsNotEqualTo("Opened row: R2");
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    [NotInParallel("DesktopUi")]
    public async Task ReadGridCell_WaitsForStableRowAfterSourceReload(bool captureRowKey, bool localizedColumns)
    {
        using var session = DesktopAppSession.Launch(DotnetDebugAppLaunchHost.CreateHeadlessLaunchOptions());
        var host = HeadlessRuntime.Dispatch(() =>
        {
            var grid = new DelayedRowsGrid(localizedColumns);
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(grid, "DelayedRowsGrid");
            session.MainWindow.Content = grid;
            session.MainWindow.Show();
            return grid;
        });
        var catalog = new GridAutomationCatalog().Add(GridAutomationDefinition.ByAutomationIds("DelayedRowsGrid", "DelayedRowsGrid", "DelayedRowsGrid")
            .WithColumns(
                GridColumnDefinition.Map("Key").FromField("Key").AtRuntime(localizedColumns ? "Имя" : "Key"),
                GridColumnDefinition.Map("Value").FromField("RawValue").DisplayValueFrom("Value")
                    .AtRuntime(localizedColumns ? "Значение" : "Value"))
            .IdentifyRowsBy("Key"));
        var gridControl = new HeadlessControlResolver(session.MainWindow).WithGridAutomation(catalog).Resolve<IGridControl>(
            new UiControlDefinition("DelayedRowsGrid", UiControlType.Grid, "DelayedRowsGrid"));

        var value = GridValueReader.ReadCellText(
            gridControl,
            captureRowKey ? GridRowKeyReader.Capture(gridControl, 0) : GridRowSelector.ByCell("Key", "K1"),
            "Value");

        using (Assert.Multiple())
        {
            await Assert.That(value).IsEqualTo("Loaded");
            await Assert.That(host.ReadCount).IsGreaterThan(1);
        }
        var addressable = (IAddressableGridControl)gridControl;
        var row = GridRowSelector.ByCell("Key", "K1").AndCell("Value", "Loaded");
        await Assert.That(addressable.ResolveRow(row, 250).State).IsEqualTo(GridRowResolutionState.Unique);
        await Assert.That(addressable.CopyCell(new GridCellAddress(row, "Value"), 250)).IsEqualTo("Loaded");
        var native = new HeadlessControlResolver(session.MainWindow).Resolve<IGridControl>(
            new UiControlDefinition("DelayedRowsGrid", UiControlType.Grid, "DelayedRowsGrid"));
        var before = host.ColumnReadCount;
        var found = ((IGridColumnMetadataControl)native).TryGetColumnIndex("RawValue", out var columnIndex);
        await Assert.That(found).IsTrue();
        await Assert.That(columnIndex).IsEqualTo(1);
        await Assert.That(host.ColumnReadCount - before).IsEqualTo(1);
    }

    private sealed class DelayedRowsGrid(bool localizedColumns) : global::Avalonia.Controls.StackPanel
    {
        private readonly List<DelayedGridRow> _rows = [];
        private bool _loadScheduled;

        public int ReadCount { get; private set; }
        public int ColumnReadCount { get; private set; }

        private readonly IReadOnlyList<DelayedGridColumn> _columnDefinitions =
            [new("Key", localizedColumns ? "Имя" : "Key"), new("RawValue", localizedColumns ? "Значение" : "Value")];

        public IReadOnlyList<DelayedGridColumn> Columns
        {
            get { ColumnReadCount++; return _columnDefinitions; }
        }

        public IEnumerable<DelayedGridRow> CollectionView => _rows;

        public IEnumerable<DelayedGridRow> ItemsSource
        {
            get
            {
                ReadCount++;
                if (!_loadScheduled)
                {
                    _loadScheduled = true;
                    Dispatcher.Post(() =>
                    {
                        var row = new DelayedGridRow("K1", "Loaded");
                        _rows.Add(row);
                        Children.Add(new Border { DataContext = row, Height = 30 });
                        UpdateLayout();
                    }, global::Avalonia.Threading.DispatcherPriority.Background);
                }

                return _rows;
            }
        }
    }

    private sealed record DelayedGridColumn(string FieldName, string Header);

    private sealed record DelayedGridRow(string Key, string Value)
    {
        public string RawValue => $"Raw {Key}";
    }

    private sealed class DisplayListEntry(string caption)
    {
        public string Caption { get; } = caption;

        public bool IsChecked { get; set; }
    }

    private sealed class EnableableCommand : global::System.Windows.Input.ICommand
    {
        private bool _canExecute;

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => _canExecute;

        public void Execute(object? parameter) => throw new InvalidOperationException("This test only reads availability.");

        public void SetCanExecute(bool value)
        {
            _canExecute = value;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
