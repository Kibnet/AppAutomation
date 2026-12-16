using AppAutomation.Abstractions;
using AppAutomation.Avalonia.Headless.Automation;
using AppAutomation.Avalonia.Headless.Session;
using AppAutomation.Session.Contracts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DotnetDebug.AppAutomation.Authoring.Pages;
using Eremex.AvaloniaUI.Controls.Editors;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.Avalonia.Headless.Tests.Tests.UIAutomationTests;

[NotInParallel("DesktopUi")]
public sealed class HeadlessListCaptionTests
{
    [Test]
    [Arguments(0, false)]
    [Arguments(21, false)]
    [Arguments(-1, false)]
    [Arguments(21, true)]
    public async Task ListBoxWaitStopsAtTheFirstDisplayedMatchingNotification(int targetIndex, bool directBinding)
    {
        const string listId = "NotificationHistory";
        const string target = global::DotnetDebug.Avalonia.ListBoxWaitFixture.ExpectedMessage;
        using var session = DesktopAppSession.Launch(new HeadlessAppLaunchOptions
        {
            CreateMainWindow = () =>
            {
                var list = new ListBox();
                AutomationProperties.SetAutomationId(list, listId);
                if (directBinding)
                {
                    list.Height = 150;
                    list.DisplayMemberBinding = new Binding(nameof(Entry.Caption));
                    list.ItemsSource = Enumerable.Range(0, 32)
                        .Select(index => new Entry(index, index == targetIndex ? target : $"Warning {index}"))
                        .ToArray();
                }
                else global::DotnetDebug.Avalonia.ListBoxWaitFixture.Populate(list, targetIndex);
                return new Window { Width = 380, Height = 250, Content = list };
            }
        });
        var (list, panel) = HeadlessRuntime.Dispatch(() =>
        {
            var window = session.MainWindow;
            window.Show();
            var list = (ListBox)window.Content!;
            return (list, Measure(list, window));
        });
        if (targetIndex >= 0)
            await Assert.That(HeadlessRuntime.Dispatch(() => list.ContainerFromIndex(targetIndex) is not null))
                .IsEqualTo(targetIndex == 0);

        var page = new HistoryPage(new HeadlessControlResolver(session.MainWindow), listId);
        if (targetIndex >= 0)
        {
            page.WaitUntilListBoxContains(static candidate => candidate.History, target, timeoutMs: 3000);
            var revealed = HeadlessRuntime.Dispatch(() => panel.RevealedIndexes.ToArray());
            if (targetIndex == 0 || directBinding) await Assert.That(revealed).IsEmpty();
            else
            {
                await Assert.That(revealed).IsNotEmpty();
                await Assert.That(revealed.Max()).IsLessThanOrEqualTo(targetIndex);
            }
        }
        else
        {
            var failure = Assert.Throws<UiOperationException>(() =>
                page.WaitUntilListBoxContains(static candidate => candidate.History, target, timeoutMs: 1400));
            await Assert.That(failure.Message).Contains(target);
            await Assert.That(HeadlessRuntime.Dispatch(() => panel.RevealedIndexes.DefaultIfEmpty(-1).Max())).IsGreaterThan(5);
        }

        await Assert.That(HeadlessRuntime.Dispatch(() => list.SelectedIndex)).IsEqualTo(-1);
    }

    [Test]
    [Arguments(6, "Unique")]
    [Arguments(76, "Unique")]
    [Arguments(76, "InitiallyClosed")]
    [Arguments(76, "Duplicate")]
    [Arguments(76, "ReplacedOnReveal")]
    public async Task NativeComboProvesTheTargetBeforeInteracting(int count, string scenario)
    {
        using var session = DesktopAppSession.Launch(new HeadlessAppLaunchOptions
        {
            CreateMainWindow = static () => new Window
            {
                Width = 540, Height = 400, Content = global::DotnetDebug.Avalonia.LocalComboBoxFixture.CreateContent()
            }
        });
        var items = MakeItems(count);
        var target = items[^2];
        var (editor, initiallyOffscreen, panel) = HeadlessRuntime.Dispatch(() =>
        {
            var window = session.MainWindow;
            var editor = ((Panel)window.Content!).Children.OfType<ComboBoxEditor>().Single();
            editor.DisplayMember = nameof(Entry.Caption);
            editor.ValueMember = nameof(Entry.Id);
            editor.ItemsSource = items;
            editor.EditorValue = items[0].Id;
            editor.PopupMaxHeight = 220;
            if (scenario == "InitiallyClosed") editor.AutoComplete = true;
            window.Show();
            Settle(window);
            editor.IsPopupOpen = true;
            Settle(window);
            var list = ((Control)editor.PopupContent!).GetVisualDescendants().OfType<ListBox>()
                .Single(item => item.Name == "PART_ItemsSelector");
            var panel = Measure(list, window);
            if (scenario == "ReplacedOnReveal")
            {
                panel.Revealed = index =>
                {
                    if (index != target.Id) return;
                    panel.Revealed = null;
                    window.Dispatcher.Post(() => list.ItemsSource = items.Append(new Entry(200, target.Caption)).ToArray(),
                        DispatcherPriority.Send);
                };
            }
            var offscreen = list.ContainerFromIndex(target.Id) is null;
            if (scenario == "InitiallyClosed")
            {
                editor.IsPopupOpen = false;
                Settle(window);
                panel.RevealedIndexes.Clear();
            }
            return (editor, offscreen, panel);
        });
        await Assert.That(initiallyOffscreen).IsEqualTo(count > 6);
        var page = new LocalComboBoxPage(new HeadlessControlResolver(session.MainWindow), static _ => { });
        var requested = scenario == "Duplicate" ? "Twin" : target.Caption;

        if (scenario is "Duplicate" or "ReplacedOnReveal")
        {
            var failure = Assert.Throws<InvalidOperationException>(() => page.SelectComboItem(static p => p.Choice, requested));
            await Assert.That(failure.Message).Contains("multiple exact items");
            await Assert.That(HeadlessRuntime.Dispatch(() => editor.EditorValue)).IsEqualTo(items[0].Id);
            await Assert.That(HeadlessRuntime.Dispatch(() => editor.IsPopupOpen)).IsTrue();
        }
        else
        {
            page.SelectComboItem(static p => p.Choice, requested);
            await Assert.That(HeadlessRuntime.Dispatch(() => editor.SelectedItem)).IsSameReferenceAs(target);
            await Assert.That(HeadlessRuntime.Dispatch(() => editor.EditorValue)).IsEqualTo(target.Id);
            await Assert.That(HeadlessRuntime.Dispatch(() => editor.IsPopupOpen)).IsFalse();
        }

        var reveals = HeadlessRuntime.Dispatch(() => panel.RevealedIndexes.ToArray());
        Console.WriteLine($"Native ComboBox, {count} items, {scenario}: {reveals.Length} reveal requests [{string.Join(", ", reveals)}].");
        if (scenario == "InitiallyClosed")
        {
            // Opening and preparing the editor may reveal the original value. Neither phase
            // should navigate through unrelated rows to get to the requested value.
            await Assert.That(reveals.Where(index => index != items[0].Id && index != target.Id)).IsEmpty();
            await Assert.That(reveals.Count(index => index == target.Id)).IsLessThanOrEqualTo(4);
        }
        else await Assert.That(reveals.Length).IsLessThanOrEqualTo(scenario == "Duplicate" ? 0 : 4);
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task SearchListUsesItsActualCaptionOrTheLiveAccessibleName(bool useAccessibleAlias, bool inheritAliasStyle)
    {
        const string inputId = "CaptionSearchInput";
        const string listId = "CaptionSearchResults";
        var items = MakeItems(76);
        var target = items[^2] = items[^2] with { Alias = useAccessibleAlias ? "Accessible target" : null };
        var excluded = new Entry(-1, target.Caption, target.Alias);
        var source = items.Append(excluded).ToArray();
        MeasuredPanel? panel = null;
        ListBox? list = null;
        using var session = DesktopAppSession.Launch(new HeadlessAppLaunchOptions
        {
            CreateMainWindow = () =>
            {
                var input = new TextBox();
                panel = new MeasuredPanel();
                list = new ListBox
                {
                    Height = 150,
                    DisplayMemberBinding = new Binding(nameof(Entry.Caption)),
                    ItemsPanel = new FuncTemplate<Panel?>(() => panel)
                };
                AutomationProperties.SetAutomationId(input, inputId);
                AutomationProperties.SetAutomationId(list, listId);
                var window = new Window { Width = 540, Height = 400, Content = new StackPanel { Children = { input, list } } };
                window.Styles.Add(new Style(selector => selector.OfType<TextBlock>().Name("UnrelatedWatermark"))
                {
                    Setters = { new Setter(Visual.IsVisibleProperty, false) }
                });
                if (useAccessibleAlias)
                {
                    var styles = inheritAliasStyle ? window.Styles : list.Styles;
                    styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
                    {
                        Setters = { new Setter(AutomationProperties.NameProperty, new Binding(nameof(Entry.AccessibleCaption))) }
                    });
                }
                input.TextChanged += (_, _) => list.ItemsSource = input.Text == "available"
                    ? source.Where(row => row.Id >= 0).ToArray() : source;
                return window;
            }
        });
        HeadlessRuntime.Dispatch(() => { session.MainWindow.Show(); Settle(session.MainWindow); });
        var resolver = new HeadlessControlResolver(session.MainWindow).WithSearchPicker(nameof(SearchPage.Search),
            SearchPickerParts.ByAutomationIds(inputId, listId, resultsKind: SearchPickerResultsKind.ListBox, opensOnSearch: true));
        var page = new SearchPage(resolver, inputId);

        page.SearchAndSelect(static p => p.Search, "available", target.AccessibleCaption, timeoutMs: 6000);

        await Assert.That(HeadlessRuntime.Dispatch(() => list!.SelectedItem)).IsSameReferenceAs(target);
        await Assert.That(HeadlessRuntime.Dispatch(() => list!.Items.Count)).IsEqualTo(items.Length);
        var reveals = HeadlessRuntime.Dispatch(() => panel!.RevealedIndexes.Count);
        if (useAccessibleAlias) await Assert.That(reveals).IsGreaterThan(0);
        else await Assert.That(reveals).IsLessThanOrEqualTo(2);
    }

    [Test]
    public async Task TimedListSelectionStopsWhenCaptionRevealExceedsBudget()
    {
        const string listId = "CaptionDeadlineList";
        const int timeoutMs = 100;
        var items = MakeItems(76);
        using var session = DesktopAppSession.Launch(new HeadlessAppLaunchOptions
        {
            CreateMainWindow = () =>
            {
                var list = new ListBox
                {
                    ItemsSource = items,
                    DisplayMemberBinding = new Binding(nameof(Entry.Caption))
                    {
                        Converter = new FuncValueConverter<string, string>(caption => $"Shown {caption}")
                    }
                };
                AutomationProperties.SetAutomationId(list, listId);
                return new Window { Width = 350, Height = 200, Content = list };
            }
        });
        var (list, panel) = HeadlessRuntime.Dispatch(() =>
        {
            var window = session.MainWindow;
            window.Show();
            var list = (ListBox)window.Content!;
            var panel = Measure(list, window);
            panel.Revealed = _ =>
            {
                panel.Revealed = null;
                Thread.Sleep(timeoutMs * 2);
            };
            return (list, panel);
        });
        var control = new HeadlessControlResolver(session.MainWindow)
            .Resolve<ITimedSelectableListBoxControl>(new(listId, UiControlType.ListBox, listId));

        var failure = Assert.Throws<TimeoutException>(() => control.SelectItem($"Shown {items[^2].Caption}", timeoutMs));

        await Assert.That(failure.Message).Contains("list snapshot read");
        await Assert.That(HeadlessRuntime.Dispatch(() => list.SelectedIndex)).IsEqualTo(-1);
        await Assert.That(HeadlessRuntime.Dispatch(() => panel.RevealedIndexes.Distinct().Count())).IsLessThanOrEqualTo(1);
    }

    private static Entry[] MakeItems(int count) => Enumerable.Range(0, count)
        .Select(index => new Entry(index, index is 20 or 48 ? "Twin" : $"Option {index}")).ToArray();

    private static void Settle(Window window)
    {
        window.Dispatcher.RunJobs();
        window.UpdateLayout();
        window.Dispatcher.RunJobs();
    }

    private static MeasuredPanel Measure(ListBox list, Window window)
    {
        var panel = new MeasuredPanel();
        list.ItemsPanel = new FuncTemplate<Panel?>(() => panel);
        Settle(window);
        panel.RevealedIndexes.Clear();
        return panel;
    }

    private sealed record Entry(int Id, string Caption, string? Alias = null)
    {
        public string AccessibleCaption => Alias ?? Caption;
        public override string ToString() => "Model text, not the displayed caption";
    }

    private sealed class SearchPage(IUiControlResolver resolver, string inputId) : UiPage(resolver)
    {
        public ISearchPickerControl Search => Resolve<ISearchPickerControl>(new(nameof(Search), UiControlType.SearchPicker, inputId));
    }

    private sealed class HistoryPage(IUiControlResolver resolver, string listId) : UiPage(resolver)
    {
        public IListBoxControl History => Resolve<IListBoxControl>(new(nameof(History), UiControlType.ListBox, listId));
    }

    private sealed class MeasuredPanel : VirtualizingStackPanel
    {
        public List<int> RevealedIndexes { get; } = [];
        public Action<int>? Revealed { get; set; }

        protected override Control? ScrollIntoView(int index)
        {
            RevealedIndexes.Add(index);
            var result = base.ScrollIntoView(index);
            Revealed?.Invoke(index);
            return result;
        }
    }
}
