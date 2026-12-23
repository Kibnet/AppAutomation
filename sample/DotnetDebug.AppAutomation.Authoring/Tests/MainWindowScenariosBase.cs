using System;
using System.Linq;
using AppAutomation.Abstractions;
using AppAutomation.TUnit;
using DotnetDebug.AppAutomation.Authoring.Pages;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.Authoring.Tests.UIAutomationTests;

public abstract partial class MainWindowScenariosBase<TSession> : UiTestBase<TSession, MainWindowPage>
    where TSession : class, IUiTestSession
{
    private const string SystemClipboardE2eEnvironmentVariable = "APPAUTOMATION_SYSTEM_CLIPBOARD_E2E";

    private void SelectMathTab() => Page.SelectTabItem(static page => page.MathTabItem);

    protected void CalculateExample()
    {
        SelectMathTab();
        Page.EnterText(p => p.NumbersInput, "48 18 30");
        Page.SelectComboItem(p => p.OperationCombo, "GCD");
        Page.ClickButton(p => p.CalculateButton);
        Page.WaitUntilNameEquals(p => p.ResultText, "GCD = 6");
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task ReadOnlyState_TracksTransitionsWhileEnabled()
    {
        Page.SelectTabItem(static page => page.ControlMixTabItem);

        await Assert.That(Page.ReadOnlyStateInput.IsEnabled).IsTrue();
        await Assert.That(Page.CompositeReadOnlyInput.IsEnabled).IsTrue();
        await Assert.That(Page.CompositeReadOnlyDate.SelectedDate).IsEqualTo(new DateTime(2026, 10, 14));
        await Assert.That(Page.ReadOnlyStateInput.IsReadOnly).IsFalse();
        await Assert.That(Page.CompositeReadOnlyInput.IsReadOnly).IsFalse();
        await Assert.That(Page.CompositeReadOnlyDate.IsReadOnly).IsFalse();

        Page.ClickButton(static page => page.ReadOnlyStateToggleButton);
        _ = UiWait.Until(
            () => UiControlText.Read(Page.ReadOnlyStateToggleButton),
            caption => caption == "Make editable",
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5) },
            "The read-only state toggle did not switch to read-only mode.");

        await Assert.That(Page.ReadOnlyStateInput.IsEnabled).IsTrue();
        await Assert.That(Page.CompositeReadOnlyInput.IsEnabled).IsTrue();
        await Assert.That(Page.ReadOnlyStateInput.IsReadOnly).IsTrue();
        await Assert.That(Page.CompositeReadOnlyInput.IsReadOnly).IsTrue();
        await Assert.That(Page.CompositeReadOnlyDate.IsReadOnly).IsTrue();

        Page.ClickButton(static page => page.ReadOnlyStateToggleButton);
        _ = UiWait.Until(
            () => UiControlText.Read(Page.ReadOnlyStateToggleButton),
            caption => caption == "Make read-only",
            new UiWaitOptions { Timeout = TimeSpan.FromSeconds(5) },
            "The read-only state toggle did not return to editable mode.");

        await Assert.That(Page.ReadOnlyStateInput.IsReadOnly).IsFalse();
        await Assert.That(Page.CompositeReadOnlyInput.IsReadOnly).IsFalse();
        await Assert.That(Page.CompositeReadOnlyDate.IsReadOnly).IsFalse();
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task Checkpoint_ReadsTheSameLogicalValueWithoutRequiredIntermediateActions()
    {
        Page.EnterText(static page => page.NumbersInput, "checkpoint value");
        var valueAtCheckpoint = Page.NumbersInput.Text;

        await Assert.That(Page.NumbersInput.Text).IsEqualTo(valueAtCheckpoint);

        Page.SearchAndSelect(static page => page.HistoryOperationPicker, "GCD", "GCD");
        var selectedItemAtCheckpoint = Page.HistoryOperationPicker.SelectedItemText;

        await Assert.That(Page.HistoryOperationPicker.SelectedItemText).IsEqualTo(selectedItemAtCheckpoint);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task DisplayedNumericText_ReadsCurrentValueAfterUserChangesIt()
    {
        SelectMathTab();
        Page.EnterText(static page => page.NumbersInput, "1 200 руб.");
        await Assert.That(NumericDisplayValueReader.Read(Page.NumbersInput)).IsEqualTo(1200d);

        Page.EnterText(static page => page.NumbersInput, "500 руб.");
        await Assert.That(NumericDisplayValueReader.Read(Page.NumbersInput)).IsEqualTo(500d);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task TypedNumericCheckpoint_MultipliesSpinnerQuantityByDecimalPrice()
    {
        Page.SelectTabItem(static page => page.ControlMixTabItem);
        Page.SetSpinnerValue(static page => page.MixCountSpinner, 2);
        var quantity = Page.MixCountSpinner.Value;

        SelectMathTab();
        Page.EnterText(static page => page.NumbersInput, "182,50 руб.");
        var priceText = Page.NumbersInput.Text;
        var price = NumericText.ParseDecimal(priceText);
        Page.EnterText(static page => page.NumbersInput, "365,00 руб.");

        await Assert.That(NumericDisplayValueReader.ReadDecimal(Page.NumbersInput))
            .IsEqualTo(NumericValue.ToDecimal(quantity) * price);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task TypedNumericCheckpoints_SumTwoPositionProducts()
    {
        Page.SelectTabItem(static page => page.ControlMixTabItem);
        Page.SetSpinnerValue(static page => page.MixCountSpinner, 2);
        var quantity1 = Page.MixCountSpinner.Value;
        Page.SetSpinnerValue(static page => page.MixCountSpinner, 3);
        var quantity2 = Page.MixCountSpinner.Value;

        SelectMathTab();
        Page.EnterText(static page => page.NumbersInput, "182,50 руб.");
        var price1 = NumericText.ParseDecimal(Page.NumbersInput.Text);
        Page.EnterText(static page => page.NumbersInput, "45,25 руб.");
        var price2 = NumericText.ParseDecimal(Page.NumbersInput.Text);
        Page.EnterText(static page => page.NumbersInput, "500,75 руб.");

        await Assert.That(NumericDisplayValueReader.ReadDecimal(Page.NumbersInput))
            .IsEqualTo((NumericValue.ToDecimal(quantity1) * price1)
                + (NumericValue.ToDecimal(quantity2) * price2));
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task ClipboardCopyAndPaste_ReplaysThroughTheCurrentRuntime()
    {
        if (string.Equals(Page.Capabilities.AdapterId, "flaui", StringComparison.Ordinal)
            && !string.Equals(
                Environment.GetEnvironmentVariable(SystemClipboardE2eEnvironmentVariable),
                "1",
                StringComparison.Ordinal))
        {
            Skip.Test(
                $"Set {SystemClipboardE2eEnvironmentVariable}=1 only in an isolated desktop session to run the system clipboard scenario.");
        }

        Page
            .SelectTabItem(static page => page.ArmDesktopTabItem)
            .EnterText(static page => page.ArmCopyTextBox, "Clipboard Item 42");
        var copiedText = Page.ArmCopyTextBox.Text;

        await Page.CopyTextToClipboardAsync(copiedText);
        Page.EnterText(static page => page.ArmCopyTextBox, "Old value");
        await Page.PasteTextFromClipboardAsync(
            static page => page.ArmCopyTextBox,
            copiedText);

        await Assert.That(Page.ArmCopyTextBox.Text).IsEqualTo(copiedText);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task ArmSearch_EntersClearsAndAppliesHistory()
    {
        Page
            .SelectTabItem(static page => page.ArmDesktopTabItem)
            .EnterSearch(static page => page.ArmTableSearch, "manual search")
            .ClearSearch(static page => page.ArmTableSearch)
            .ApplySearchFromHistory(static page => page.ArmTableSearch, "orders");

        await Assert.That(Page.ArmTableSearch.Text).IsEqualTo("orders");
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task MultiItemSpinner_UsesNameKeyAfterReorder()
    {
        Page
            .SelectTabItem(static page => page.ArmDesktopTabItem)
            .SetMultiItemSpinnerValue(
                static page => page.UnitQuantityEditors,
                "unit-b",
                12);
        await Assert.That(Page.UnitQuantityEditors.ResolveSpinner("unit-b", 5000).Value).IsEqualTo(12);

        Page
            .ClickButton(static page => page.UnitQuantityReorderButton)
            .SetMultiItemSpinnerValue(
                static page => page.UnitQuantityEditors,
                "unit-b",
                18)
            .WaitUntilNameEquals(static page => page.UnitQuantityBCommittedValue, "18");

        using (Assert.Multiple())
        {
            await Assert.That(Page.UnitQuantityBCommittedValue.Name).IsEqualTo("18");
            await Assert.That(Page.UnitQuantityEditors.ResolveSpinner("unit-b", 5000).Value).IsEqualTo(18);
            await Assert.That(Page.UnitQuantityEditors.ResolveSpinner("unit-b", 5000).IsEnabled).IsTrue();
        }
    }

    private const int DelayedStatusTimeoutMs = 10000;
    private const string DelayedStatusReadyText = "Delayed status ready";

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task Calculate_Gcd_WithDefaultSettings_ShowsResultStepsAndHistory()
    {
        var initialHistoryItems = Page.HistoryList.Items.Count;

        Page.EnterText(p => p.NumbersInput, "48 18 30");
        Page.SelectComboItem(p => p.OperationCombo, "GCD");
        Page.SetChecked(p => p.ShowStepsCheck, true);
        Page.ClickButton(p => p.CalculateButton);
        Page.WaitUntilNameEquals(p => p.ResultText, "GCD = 6");
        Page.WaitUntilHasItemsAtLeast(p => p.StepsList, 1);
        Page.WaitUntilListBoxContains(p => p.HistoryList, "GCD");

        using (Assert.Multiple())
        {
            await UiAssert.TextEqualsAsync(() => Page.ResultText.Text, "GCD = 6");
            await UiAssert.TextContainsAsync(() => Page.ModeLabel.Text, "Mode: GCD");
            await UiAssert.TextContainsAsync(() => Page.ModeLabel.Text, "Steps: On");
            await UiAssert.NumberAtLeastAsync(() => Page.StepsList.Items.Count, 1);
            await UiAssert.NumberAtLeastAsync(() => Page.HistoryList.Items.Count, initialHistoryItems + 1);
            await UiAssert.TextEqualsAsync(() => Page.ErrorText.Text, string.Empty);
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task Calculate_Lcm_UsesNegativeAndAbsoluteOption()
    {
        var initialHistoryItems = Page.HistoryList.Items.Count;

        Page
            .EnterText(p => p.NumbersInput, "-4 8 12")
            .SelectComboItem(p => p.OperationCombo, "LCM")
            .SetChecked(p => p.UseAbsoluteValuesCheck, true)
            .SetChecked(p => p.ShowStepsCheck, false)
            .ClickButton(p => p.CalculateButton)
            .WaitUntilNameEquals(p => p.ResultText, "LCM = 24")
            .WaitUntilListBoxContains(p => p.HistoryList, "LCM");

        using (Assert.Multiple())
        {
            await UiAssert.TextEqualsAsync(() => Page.ResultText.Text, "LCM = 24");
            await UiAssert.TextContainsAsync(() => Page.ModeLabel.Text, "Mode: LCM");
            await UiAssert.TextContainsAsync(() => Page.ModeLabel.Text, "Absolute: On");
            await UiAssert.TextEqualsAsync(() => Page.ErrorText.Text, string.Empty);
            await UiAssert.NumberAtLeastAsync(() => Page.HistoryList.Items.Count, initialHistoryItems + 1);
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task Calculate_Min_RespectsAbsoluteCheckbox()
    {
        Page
            .SelectComboItem(p => p.OperationCombo, "MIN")
            .SetChecked(p => p.UseAbsoluteValuesCheck, false)
            .EnterText(p => p.NumbersInput, "-10 2 5")
            .ClickButton(p => p.CalculateButton)
            .WaitUntilNameEquals(p => p.ResultText, "MIN = -10");

        using (Assert.Multiple())
        {
            await UiAssert.TextEqualsAsync(() => Page.ResultText.Text, "MIN = -10");
            await UiAssert.TextContainsAsync(() => Page.ModeLabel.Text, "Mode: MIN");
            await UiAssert.TextContainsAsync(() => Page.ModeLabel.Text, "Absolute: Off");
        }

        Page
            .SetChecked(p => p.UseAbsoluteValuesCheck, true)
            .ClickButton(p => p.CalculateButton)
            .WaitUntilNameEquals(p => p.ResultText, "MIN = 2");

        await UiAssert.TextEqualsAsync(() => Page.ResultText.Text, "MIN = 2");
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task Calculate_InvalidInput_ShowsError_NoHistory()
    {
        var initialHistoryItems = Page.HistoryList.Items.Count;

        Page
            .SelectComboItem(p => p.OperationCombo, "GCD")
            .EnterText(p => p.NumbersInput, "48 x 30")
            .ClickButton(p => p.CalculateButton)
            .WaitUntilNameContains(p => p.ErrorText, "Invalid integer: x");

        using (Assert.Multiple())
        {
            await UiAssert.TextContainsAsync(() => Page.ErrorText.Text, "Invalid integer: x");
            await UiAssert.TextEqualsAsync(() => Page.ResultText.Text, string.Empty);
        }

        await Assert.That(Page.HistoryList.Items.Count).IsEqualTo(initialHistoryItems);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task WaitUntilExists_DelayedStatusAppearsBeforeTextAssertion()
    {
        RunDelayedStatusScenario_WithWaitUntilExists();

        await UiAssert.TextEqualsAsync(() => Page.DelayedStatusLabel.Text, DelayedStatusReadyText);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task WaitUntilExists_AlreadyAbsentAndRemovedAfterFirstObservation()
    {
        Page.WaitUntilExists(static page => page.DelayedStatusLabel, false);
        RunDelayedStatusScenario_WithWaitUntilExists();
        var removed = false;
        var observed = Page.OnStatusLookup(read =>
        {
            // A transient failure must not count as absence. The next probe sees the
            // original control, and only the following lookup triggers its removal.
            if (read == 1)
                throw new UiControlResolutionException(UiControlResolutionFailure.Detached, "transient lookup");
            if (read != 3) return;
            Page.ClickButton(static page => page.ShowDelayedStatusButton);
            removed = true;
        });
        observed.WaitUntilExists(static page => page.DelayedStatusLabel, false, timeoutMs: DelayedStatusTimeoutMs);
        await Assert.That(removed).IsTrue();
        Page.WaitUntilExists(static page => page.DelayedStatusLabel, false);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task WaitUntilExists_ExistingTargetAndLookupErrorDoNotPass()
    {
        Page.WaitUntilExists(static page => page.ShowDelayedStatusButton, expected: true);
        var timeout = Assert.Throws<UiOperationException>(() =>
            Page.WaitUntilExists(static page => page.ShowDelayedStatusButton, false, timeoutMs: 1200));
        await Assert.That(timeout.FailureContext.ExpectedValue).IsEqualTo("Exists=false");
        await Assert.That(timeout.FailureContext.LastObservedValue).IsEqualTo("present");
        await Assert.That(timeout.InnerException is TimeoutException).IsTrue();
        var broken = Page.OnStatusLookup(_ => throw new InvalidOperationException("scope not found"));
        var failure = Assert.Throws<UiOperationException>(() =>
            broken.WaitUntilExists(static page => page.DelayedStatusLabel, false));
        await Assert.That(failure.Message).Contains("scope not found");
        await Assert.That(failure.FailureContext.ControlPropertyName).IsEqualTo("DelayedStatusLabel");
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task WaitUntilExists_DelayedStatusWithoutExistsWait_FailsOnTextAssertion()
    {
        Exception? exception = null;
        try
        {
            RunDelayedStatusScenario_WithoutWaitUntilExists();
        }
        catch (Exception ex)
        {
            exception = ex;
        }

        using (Assert.Multiple())
        {
            await Assert.That(exception).IsNotNull();
            await Assert.That(exception!.Message).Contains("DelayedStatusLabel");
            await Assert.That(exception.Message).Contains("not found");
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task FilterHistory_ByText_ShowsOnlyMatchingItems()
    {
        Page
            .EnterText(p => p.NumbersInput, "48 18 30")
            .SelectComboItem(p => p.OperationCombo, "GCD")
            .ClickButton(p => p.CalculateButton)
            .WaitUntilNameEquals(p => p.ResultText, "GCD = 6");

        Page
            .EnterText(p => p.NumbersInput, "4 8 12")
            .SelectComboItem(p => p.OperationCombo, "LCM")
            .SetChecked(p => p.UseAbsoluteValuesCheck, true)
            .ClickButton(p => p.CalculateButton)
            .WaitUntilNameEquals(p => p.ResultText, "LCM = 24");

        Page
            .EnterText(p => p.HistoryFilterInput, "LCM")
            .ClickButton(p => p.ApplyFilterButton)
            .WaitUntilHasItemsAtLeast(p => p.HistoryList, 1);

        var filteredHistory = Page.HistoryList.Items
            .Select(item => item.Text ?? item.Name ?? string.Empty)
            .ToArray();

        await Assert.That(filteredHistory.Length >= 1).IsEqualTo(true);
        await Assert.That(filteredHistory.All(item => item.Contains("LCM", StringComparison.Ordinal))).IsEqualTo(true);

        Page
            .EnterText(p => p.HistoryFilterInput, string.Empty)
            .ClickButton(p => p.ApplyFilterButton);

        await UiAssert.NumberAtLeastAsync(() => Page.HistoryList.Items.Count, 2);

        Page.ClickButton(p => p.ClearHistoryButton);

        await Assert.That(Page.HistoryList.Items.Count).IsEqualTo(0);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task ControlMix_SliderSpinnerRadioToggle_BuildsSeriesAndShowsProgress()
    {
        const int timeoutMs = 15000;
        var timeout = TimeSpan.FromMilliseconds(timeoutMs);

        Page
            .SelectTabItem(p => p.ControlMixTabItem)
            .SelectComboItem(p => p.MixModeCombo, "Fibonacci")
            .SetChecked(p => p.MixShowDetailsCheck, true)
            .SetChecked(p => p.MixDirectionAscendingRadio, true)
            .SetChecked(p => p.MixDirectionDescendingRadio, false)
            .SetToggled(p => p.MixAdvancedToggle, true)
            .WaitUntilIsToggled(p => p.MixAdvancedToggle, true);

        Page.SetSpinnerValue(p => p.MixCountSpinner, 10);

        await Assert.That(Page.MixCountSpinner.Value).IsEqualTo(10);

        Page
            .SetSliderValue(p => p.MixSpeedSlider, 4)
            .EnterText(p => p.MixInput, "1 2")
            .WaitUntilIsToggled(p => p.MixAdvancedToggle, true)
            .WaitUntilIsSelected(p => p.MixDirectionAscendingRadio, true)
            .WaitUntilIsSelected(p => p.MixDirectionDescendingRadio, false)
            .ClickButton(p => p.MixRunButton)
            .WaitUntilProgressAtLeast(p => p.SeriesProgressBar, 100, timeoutMs)
            .WaitUntilNameContains(p => p.SeriesResult, "Series[Fibonacci]", timeoutMs);

        await Assert.That(Page.SeriesResult.Text).Contains("Series[Fibonacci]");
        await Assert.That(Page.SeriesResult.Text).Contains("count=10");
        await Assert.That(Page.SeriesResult.Text).Contains("max=305");
        await Assert.That(Page.SeriesResult.Text).Contains("min=1");

        using (Assert.Multiple())
        {
            await UiAssert.TextContainsAsync(() => Page.SeriesResult.Text, "Series[Fibonacci]", timeout);
            await UiAssert.TextContainsAsync(() => Page.SeriesResult.Text, "count=10", timeout);
            await UiAssert.TextContainsAsync(() => Page.SeriesResult.Text, "max=305", timeout);
            await UiAssert.TextContainsAsync(() => Page.SeriesResult.Text, "min=1", timeout);
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task DataGrid_BuildSelectClear_ShowsRowsSelectionAndValidation()
    {
        Page
            .SelectTabItem(p => p.DataGridTabItem)
            .EnterText(p => p.DataGridRowsInput, "5")
            .ClickButton(p => p.BuildGridButton)
            .WaitUntilNameEquals(p => p.GridResultLabel, "Grid rows: 5")
            .WaitUntilNameEquals(p => p.GridSelectionLabel, "No row selected")
            .WaitUntilNameEquals(p => p.DataGridErrorText, string.Empty);

        Page
            .EnterText(p => p.DataGridSelectRowInput, "2")
            .ClickButton(p => p.SelectGridRowButton)
            .WaitUntilNameEquals(p => p.GridSelectionLabel, "Selected row: R3");

        using (Assert.Multiple())
        {
            await UiAssert.TextEqualsAsync(() => Page.GridResultLabel.Text, "Grid rows: 5");
            await UiAssert.TextEqualsAsync(() => Page.GridSelectionLabel.Text, "Selected row: R3");
            await UiAssert.TextEqualsAsync(() => Page.DataGridErrorText.Text, string.Empty);
        }

        Page
            .EnterText(p => p.DataGridSelectRowInput, "99")
            .ClickButton(p => p.SelectGridRowButton)
            .WaitUntilNameContains(p => p.DataGridErrorText, "out of range");

        await UiAssert.TextContainsAsync(() => Page.DataGridErrorText.Text, "out of range");

        Page
            .ClickButton(p => p.ClearGridButton)
            .WaitUntilNameEquals(p => p.GridResultLabel, string.Empty)
            .WaitUntilNameEquals(p => p.GridSelectionLabel, "No row selected")
            .WaitUntilNameEquals(p => p.DataGridErrorText, string.Empty);

        using (Assert.Multiple())
        {
            await UiAssert.TextEqualsAsync(() => Page.GridResultLabel.Text, string.Empty);
            await UiAssert.TextEqualsAsync(() => Page.GridSelectionLabel.Text, "No row selected");
            await UiAssert.TextEqualsAsync(() => Page.DataGridErrorText.Text, string.Empty);
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task DynamicGridKeyFromUiReadsEachConfiguredRow()
    {
        Page.SelectTabItem(static page => page.DataGridTabItem);
        var grid = Page.ArmComplexDataGridControl;
        foreach (var (key, expectedValue) in new[]
        {
            ("ARM-01", "Value-1"),
            ("ARM-02", "Value-2"),
            ("ARM-03", "Value-3")
        })
        {
            Page.EnterText(static page => page.DataGridSelectRowInput, key);
            var keyFromUi = Page.DataGridSelectRowInput.Text
                ?? throw new InvalidOperationException("The key source has no text.");
            var row = GridRowSelector.ByCell("Key", keyFromUi);

            using (Assert.Multiple())
            {
                await Assert.That(GridValueReader.ReadCellText(grid, row, "Key")).IsEqualTo(keyFromUi);
                await Assert.That(GridValueReader.ReadCellText(grid, row, "Value")).IsEqualTo(expectedValue);
            }
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task DynamicGridKeyFromCurrentTableRowReadsThreePositions()
    {
        Page.SelectTabItem(static page => page.DataGridTabItem);
        var grid = Page.ArmComplexDataGridControl;
        foreach (var (position, expectedKey, expectedValue) in new[]
        {
            (0, "ARM-01", "Value-1"),
            (1, "ARM-02", "Value-2"),
            (2, "ARM-03", "Value-3")
        })
        {
            var row = GridRowKeyReader.Capture(grid, position);
            using (Assert.Multiple())
            {
                await Assert.That(row.Conditions.Single().Value).IsEqualTo(expectedKey);
                await Assert.That(GridValueReader.ReadCellText(grid, row, "Value")).IsEqualTo(expectedValue);
            }
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task MultiSelectPopup_SelectsExactItemsAndCloses()
    {
        string[] expectedItems = ["Alpha", "Omega"];

        Page
            .SelectTabItem(p => p.ControlMixTabItem)
            .SelectMultiItems(p => p.MultiSelection, expectedItems)
            .WaitUntilSelectedItemsEqual(p => p.MultiSelection, expectedItems)
            .CancelMultiSelection(p => p.MultiSelection, ["Beta", "Psi"])
            .WaitUntilSelectedItemsEqual(p => p.MultiSelection, expectedItems)
            .WaitUntilTextEquals(p => p.MultiSelectStatusLabel, "Selected: Alpha, Omega");

        using (Assert.Multiple())
        {
            await Assert.That(Page.MultiSelection.IsOpen).IsFalse();
            await Assert.That(Page.MultiSelection.SelectedItems).IsEquivalentTo(expectedItems);
            await Assert.That(Page.MultiSelectStatusLabel.Text).IsEqualTo("Selected: Alpha, Omega");
        }

        Page.ClickButton(static page => page.MultiSelectionResetButton)
            .WaitUntilTextEquals(static page => page.MultiSelectStatusLabel, "Selected: none")
            .WaitUntilSelectedItemsEqual(static page => page.MultiSelection, []);
        await Assert.That(Page.MultiSelection.IsOpen).IsFalse();
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task ArmDesktop_ComboBoxFilter_AppliesSeveralValuesOnce()
    {
        string[] severalValues = ["Pending", "Closed"];

        Page
            .SelectTabItem(p => p.ArmDesktopTabItem)
            .WaitUntilSelectedItemsEqual(p => p.ArmStatusFilter, ["Open"])
            .ApplyFilterSelection(p => p.ArmStatusFilter, severalValues)
            .CancelFilterSelection(p => p.ArmStatusFilter, ["Archived"])
            .WaitUntilTextEquals(p => p.ArmStatusFilterStatusLabel, "Filter: Closed, Pending");

        using (Assert.Multiple())
        {
            await Assert.That(Page.ArmStatusFilter.IsOpen).IsFalse();
            await Assert.That(Page.ArmStatusFilter.SelectedItems).IsEquivalentTo(severalValues);
            await Assert.That(Page.ArmStatusFilterStatusLabel.Text).IsEqualTo("Filter: Closed, Pending");
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task ArmDesktop_PrimitivesWrappersAndSearch_Work()
    {
        Page
            .SelectTabItem(p => p.ArmDesktopTabItem)
            .EnterText(p => p.ArmCopyTextBox, "ARM-COPY-42")
            .ClickButton(p => p.ArmCopyButton)
            .WaitUntilNameEquals(p => p.ArmCopyResultLabel, "Copied: ARM-COPY-42")
            .SearchAndSelect(p => p.ArmServerSearchPicker, "product", "Product 42")
            .WaitUntilNameContains(p => p.ArmServerPickerStatusLabel, "Product 42")
            .ClickButton(p => p.ArmServerPickerClearButton)
            .WaitUntilNameEquals(p => p.ArmServerPickerStatusLabel, "Server picker cleared");

        using (Assert.Multiple())
        {
            await UiAssert.TextEqualsAsync(() => Page.ArmCopyResultLabel.Text, "Copied: ARM-COPY-42");
            await UiAssert.TextContainsAsync(() => Page.ArmServerPickerStatusLabel.Text, "cleared");
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task MenuItems_Work()
    {
        Page
            .SelectTabItem(p => p.ArmDesktopTabItem)
            .InvokeMenuItem(p => p.RefreshMenuItem)
            .WaitUntilNameEquals(p => p.MenuStatusLabel, "Menu: refreshed")
            .InvokeMenuItem(p => p.MainMenu, ["Actions", "Export", "Snapshot"])
            .WaitUntilNameEquals(p => p.MenuStatusLabel, "Menu: snapshot exported");

        await UiAssert.TextEqualsAsync(
            () => Page.MenuStatusLabel.Text,
            "Menu: snapshot exported");
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task DisabledMenuItem_IsRejected()
    {
        Page.SelectTabItem(p => p.ArmDesktopTabItem);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            Page.InvokeMenuItem(p => p.MainMenu, ["Actions", "Disabled action"]));

        await Assert.That(exception.Message).Contains("disabled");
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task ContextMenuItems_Work()
    {
        Page
            .SelectTabItem(p => p.ArmDesktopTabItem)
            .InvokeContextMenuItem(p => p.ContextTarget, ["Pin"])
            .WaitUntilNameEquals(p => p.ContextMenuStatusLabel, "Context: pinned")
            .InvokeContextMenuItem(p => p.ContextTarget, ["Export", "Summary"])
            .WaitUntilNameEquals(p => p.ContextMenuStatusLabel, "Context: summary exported");

        await UiAssert.TextEqualsAsync(
            () => Page.ContextMenuStatusLabel.Text,
            "Context: summary exported");
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task DisabledContextMenuItem_IsRejected()
    {
        Page.SelectTabItem(p => p.ArmDesktopTabItem);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            Page.InvokeContextMenuItem(p => p.ContextTarget, ["Disabled action"]));

        await Assert.That(exception.Message).Contains("disabled");
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task Notifications_WithRepeatedParts_ReadEachVisibleMessage()
    {
        const string firstPath = @"C:\Exports\First";
        const string secondPath = @"C:\Exports\Second";
        Page.SelectTabItem(p => p.ArmDesktopTabItem);
        var notification = Page.ArmNotification;
        await Assert.That(notification.Text).IsEqualTo("Export ready");

        Page.SelectExportFolder(p => p.ArmFolderExport, firstPath)
            .WaitUntilNotificationContains(p => p.ArmNotification, firstPath)
            .SelectExportFolder(p => p.ArmFolderExport, secondPath)
            .WaitUntilNotificationContains(p => p.ArmNotification, secondPath)
            .WaitUntilNotificationContains(p => p.ArmNotification, firstPath)
            .WaitUntilNotificationContains(p => p.ArmNotification, "Export ready");

        await Assert.That(() => notification.Text).Throws<UiControlResolutionException>();
        await Assert.That(() => notification.Dismiss()).Throws<UiControlResolutionException>();
        // A failed ambiguous dismiss must not remove either notification.
        Page.WaitUntilNotificationContains(p => p.ArmNotification, firstPath)
            .WaitUntilNotificationContains(p => p.ArmNotification, secondPath);
        var failure = await Assert.That(() => Page.WaitUntilNotificationContains(
            p => p.ArmNotification, "Absent message", timeoutMs: 150)).Throws<UiOperationException>();
        await Assert.That(failure.Message).Contains(firstPath);
        await Assert.That(failure.Message).Contains(secondPath);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task ArmDesktop_FiltersDialogsNotificationsAndExport_Work()
    {
        var from = new DateTime(2026, 4, 1);
        var to = new DateTime(2026, 4, 30);

        Page
            .SelectTabItem(p => p.ArmDesktopTabItem)
            .SetDateRangeFilter(p => p.ArmDateRangeFilter, from, to)
            .WaitUntilNameContains(p => p.ArmDateRangeStatusLabel, "2026-04-01..2026-04-30")
            .SetNumericRangeFilter(p => p.ArmNumericRangeFilter, 10.5, 42.25)
            .WaitUntilNameContains(p => p.ArmNumericRangeStatusLabel, "10.5..42.25")
            .ConfirmDialog(p => p.ArmDialog, "Delete selected")
            .WaitUntilNameEquals(p => p.ArmDialogResultLabel, "Dialog confirmed")
            .WaitUntilNotificationContains(p => p.ArmNotification, "Export ready")
            .DismissNotification(p => p.ArmNotification)
            .WaitUntilNameEquals(p => p.ArmNotificationStatusLabel, "Notification dismissed")
            .SelectExportFolder(
                p => p.ArmFolderExport,
                @"C:\Exports\Arm",
                expectedStatusContains: @"C:\Exports\Arm")
            .WaitUntilNameContains(p => p.ArmFolderExportStatusLabel, @"C:\Exports\Arm");

        using (Assert.Multiple())
        {
            await UiAssert.TextContainsAsync(() => Page.ArmDateRangeStatusLabel.Text, "2026-04-01");
            await UiAssert.TextContainsAsync(() => Page.ArmNumericRangeStatusLabel.Text, "42.25");
            await UiAssert.TextEqualsAsync(() => Page.ArmDialogResultLabel.Text, "Dialog confirmed");
            await UiAssert.TextContainsAsync(() => Page.ArmFolderExportStatusLabel.Text, @"C:\Exports\Arm");
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task ArmDesktop_ShellStatusLoadingApprovalAndCrud_Work()
    {
        Page
            .SelectTabItem(p => p.ArmDesktopTabItem)
            .OpenOrActivateShellPane(p => p.ArmShellNavigation, "Reports")
            .WaitUntilNameEquals(p => p.ArmShellActivePaneLabel, "Reports")
            .ActivateShellPane(p => p.ArmShellNavigation, "Customers")
            .WaitUntilNameEquals(p => p.ArmShellActivePaneLabel, "Customers")
            .SetColor(p => p.ArmAccentColorPicker, "#7F224466")
            .WaitUntilColorEquals(p => p.ArmAccentColorPicker, "#7F224466")
            .ClickButton(p => p.ArmReloadButton)
            .WaitUntilProgressAtLeast(p => p.ArmLoadingProgressBar, 100)
            .WaitUntilNameEquals(p => p.ArmLoadingStatusLabel, "Reloaded: 100%")
            .SetExpanded(p => p.ArmStatusExpander, true)
            .WaitUntilIsExpanded(p => p.ArmStatusExpander, true)
            .WaitUntilNameEquals(p => p.ArmStatusLabel, "Status expanded: True")
            .SetToggled(p => p.ArmMetadataToggle, true)
            .WaitUntilNameEquals(p => p.ArmMetadataStatusLabel, "Metadata visible: True")
            .SetToggled(p => p.ArmApprovalToggle, true)
            .WaitUntilNameEquals(p => p.ArmApprovalStatusLabel, "Approval: approved")
            .ClickButton(p => p.ArmCrudAddButton)
            .WaitUntilNameEquals(p => p.ArmActionStatusLabel, "CRUD: added")
            .ClickButton(p => p.ArmCrudEditButton)
            .WaitUntilNameEquals(p => p.ArmActionStatusLabel, "CRUD: edited")
            .ClickButton(p => p.ArmCrudDeleteButton)
            .WaitUntilNameEquals(p => p.ArmActionStatusLabel, "CRUD: deleted")
            .ClickButton(p => p.ArmSaveButton)
            .WaitUntilNameEquals(p => p.ArmActionStatusLabel, "Action: saved")
            .ClickButton(p => p.ArmSaveCloseButton)
            .WaitUntilNameEquals(p => p.ArmActionStatusLabel, "Action: saved and closed")
            .ClickButton(p => p.ArmCloseButton)
            .WaitUntilNameEquals(p => p.ArmActionStatusLabel, "Action: closed");

        using (Assert.Multiple())
        {
            await UiAssert.TextEqualsAsync(() => Page.ArmShellActivePaneLabel.Text, "Customers");
            await UiAssert.TextEqualsAsync(() => Page.ArmLoadingStatusLabel.Text, "Reloaded: 100%");
            await UiAssert.TextEqualsAsync(() => Page.ArmApprovalStatusLabel.Text, "Approval: approved");
            await UiAssert.TextEqualsAsync(() => Page.ArmActionStatusLabel.Text, "Action: closed");
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task DateTime_InvalidRange_ShowsValidation()
    {
        Page
            .SelectTabItem(p => p.DateTimeTabItem)
            .SetDate(p => p.StartDatePicker, DateTime.Today)
            .SetDate(p => p.EndDatePicker, DateTime.Today.AddDays(-2))
            .ClickButton(p => p.DateDiffButton)
            .WaitUntilNameContains(p => p.DateErrorText, "End date should be greater than or equal to start date");

        using (Assert.Multiple())
        {
            await UiAssert.TextContainsAsync(() => Page.DateErrorText.Text, "End date should be greater than or equal to start date");
            await Assert.That(Page.DateDiffList.Items.Count).IsEqualTo(0);
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task DateTime_ComputeDateDifference_ByDatePickers()
    {
        Page
            .SelectTabItem(p => p.DateTimeTabItem)
            .SetDate(p => p.StartDatePicker, DateTime.Today.AddDays(-7))
            .SetDate(p => p.EndDatePicker, DateTime.Today)
            .ClickButton(p => p.DateDiffButton)
            .WaitUntilNameContains(p => p.DateResult, "Date difference = 7 days")
            .WaitUntilHasItemsAtLeast(p => p.DateDiffList, 5);

        using (Assert.Multiple())
        {
            await UiAssert.TextContainsAsync(() => Page.DateResult.Text, "7 days");
            await UiAssert.TextContainsAsync(() => Page.DateDiffList.Items[0].Text ?? string.Empty, "Start:");
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task DateTime_SetTimePicker_PreservesSeconds()
    {
        var expected = new TimeSpan(9, 45, 30);

        Page
            .SelectTabItem(static page => page.DateTimeTabItem)
            .SetTime(static page => page.StartTimePicker, expected)
            .WaitUntilTimeEquals(static page => page.StartTimePicker, expected);

        await Assert.That(Page.StartTimePicker.SelectedTime).IsEqualTo(expected);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task TabControl_NavigatesAcrossTabs_WithExpectedControls()
    {
        Page
            .SelectTabItem(p => p.ControlMixTabItem)
            .SelectTabItem(p => p.HierarchyTabItem)
            .SelectTabItem(p => p.DateTimeTabItem)
            .SetDate(p => p.StartDatePicker, DateTime.Today.AddDays(-2))
            .SetDate(p => p.EndDatePicker, DateTime.Today)
            .ClickButton(p => p.DateDiffButton)
            .WaitUntilNameContains(p => p.DateResult, "Date difference = 2 days")
            .SelectTabItem(p => p.MathTabItem)
            .SelectComboItem(p => p.OperationCombo, "GCD")
            .EnterText(p => p.NumbersInput, "6 9")
            .ClickButton(p => p.CalculateButton)
            .WaitUntilNameEquals(p => p.ResultText, "GCD = 3");

        using (Assert.Multiple())
        {
            await UiAssert.TextEqualsAsync(() => Page.ResultText.Text, "GCD = 3");
            await UiAssert.TextContainsAsync(() => Page.ModeLabel.Text, "Mode: GCD");
        }
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task Hierarchy_SelectTreeItem_ShowsSelectionInResult()
    {
        Page.SelectTabItem(p => p.HierarchyTabItem);

        Page
            .SelectTreeItem(p => p.DemoTree, "Fibonacci")
            .WaitUntilHasItemsAtLeast(p => p.HierarchySelectionList, 2)
            .WaitUntilListBoxContains(p => p.HierarchySelectionList, "Fibonacci");

        using (Assert.Multiple())
        {
            await UiAssert.TextContainsAsync(() => Page.HierarchyResultLabel.Text, "Fibonacci");
            await UiAssert.NumberAtLeastAsync(() => Page.HierarchySelectionList.Items.Count, 2);
        }

        Page
            .ClickButton(p => p.HierarchyClearSelectionButton)
            .WaitUntilNameEquals(p => p.HierarchyResultLabel, "No node selected");

        await UiAssert.TextEqualsAsync(() => Page.HierarchyResultLabel.Text, "No node selected");
    }

    protected void RunDelayedStatusScenario_WithWaitUntilExists()
    {
        Page
            .ClickButton(static page => page.ShowDelayedStatusButton)
            .WaitUntilExists(static page => page.DelayedStatusLabel, DelayedStatusTimeoutMs)
            .WaitUntilTextEquals(static page => page.DelayedStatusLabel, DelayedStatusReadyText, DelayedStatusTimeoutMs);
    }

    private void RunDelayedStatusScenario_WithoutWaitUntilExists()
    {
        Page
            .ClickButton(static page => page.ShowDelayedStatusButton)
            .WaitUntilTextEquals(static page => page.DelayedStatusLabel, DelayedStatusReadyText, DelayedStatusTimeoutMs);
    }
}
