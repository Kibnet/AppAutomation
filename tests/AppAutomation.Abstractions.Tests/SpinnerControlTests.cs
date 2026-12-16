using AppAutomation.Abstractions;
using TUnit.Assertions;
using TUnit.Core;

namespace AppAutomation.Abstractions.Tests;

public sealed class SpinnerControlTests
{
    [Test]
    public async Task SpinnerTextBoxProxy_ReplaysLogicalSpinnerValue()
    {
        var textBox = new FakeTextBoxControl("QuantitySpinnerInput", "8");
        var resolver = new FakeResolver(textBox)
            .WithSpinnerTextBoxProxy("QuantitySpinner", "QuantitySpinnerInput");
        var page = new SpinnerPage(resolver);

        page.SetSpinnerValue(static candidate => candidate.QuantitySpinner, 12.5)
            .WaitUntilValueEquals(static candidate => candidate.QuantitySpinner, 12.5);

        using (Assert.Multiple())
        {
            await Assert.That(textBox.Text).IsEqualTo("12.5");
            await Assert.That(textBox.EnterCount).IsEqualTo(1);
            await Assert.That(page.QuantitySpinner.AutomationId).IsEqualTo("QuantitySpinner");
        }
    }

    [Test]
    public async Task SpinnerTextBoxProxy_ReadsLocalizedCommittedValue()
    {
        var textBox = new FakeTextBoxControl("QuantitySpinnerInput", "-1\u00A0234,5");
        var resolver = new FakeResolver(textBox)
            .WithSpinnerTextBoxProxy("QuantitySpinner", "QuantitySpinnerInput");
        var page = new SpinnerPage(resolver);

        await Assert.That(page.QuantitySpinner.Value).IsEqualTo(-1234.5);
    }

    [Test]
    public async Task ExactSpinnerWriteRejectsRoundedZeroAndKeepsLegacyTolerance()
    {
        var textBox = new FakeTextBoxControl("QuantitySpinnerInput", "0") { IgnoreEnteredValue = true };
        var page = new SpinnerPage(new FakeResolver(textBox)
            .WithSpinnerTextBoxProxy("QuantitySpinner", "QuantitySpinnerInput"));

        page.SetSpinnerValue(static current => current.QuantitySpinner, 0.0005);
        await Assert.That(() => page.SetSpinnerValueExact(static current => current.QuantitySpinner, 0.0005m, timeoutMs: 150))
            .Throws<UiOperationException>();
        await Assert.That(() => page.SetSpinnerValueExact(static current => current.QuantitySpinner, 9007199254740993m))
            .Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => page.SetSpinnerValueExact(static current => current.QuantitySpinner, 1234567890123456m))
            .Throws<ArgumentOutOfRangeException>();
        await Assert.That(textBox.EnterCount).IsEqualTo(2);
    }

    [Test]
    public async Task ExactZeroRequiresAnAppliedValue()
    {
        var spinner = new FakeNullableSpinner();
        var page = new SpinnerPage(new FakeResolver(spinner));

        // The legacy read defaults to zero even with no applied value.
        await Assert.That(page.QuantitySpinner.Value).IsEqualTo(0d);
        await Assert.That(() => page.SetSpinnerValueExact(static current => current.QuantitySpinner, 0m, timeoutMs: 150))
            .Throws<UiOperationException>();
        await Assert.That(() => NumericDisplayValueReader.ReadSpinner(spinner)).Throws<InvalidOperationException>();

        spinner.AppliedValue = 0d;
        page.SetSpinnerValueExact(static current => current.QuantitySpinner, 0m);
        await Assert.That(NumericDisplayValueReader.ReadSpinner(spinner)).IsEqualTo(0d);
    }

    private static class SpinnerPageDefinitions
    {
        public static readonly UiControlDefinition QuantitySpinner = new(
            "QuantitySpinner",
            UiControlType.Spinner,
            "QuantitySpinner");
    }

    private sealed class SpinnerPage : UiPage
    {
        public SpinnerPage(IUiControlResolver resolver)
            : base(resolver)
        {
        }

        public ISpinnerControl QuantitySpinner => Resolve<ISpinnerControl>(SpinnerPageDefinitions.QuantitySpinner);
    }

    private sealed class FakeResolver(IUiControl control) : IUiControlResolver
    {
        public UiRuntimeCapabilities Capabilities { get; } = new("fake-runtime");

        public TControl Resolve<TControl>(UiControlDefinition definition)
            where TControl : class
        {
            if (string.Equals(definition.LocatorValue, control.AutomationId, StringComparison.Ordinal)
                && control is TControl typed)
            {
                return typed;
            }

            throw new InvalidOperationException($"Unknown control '{definition.PropertyName}'.");
        }
    }

    private sealed class FakeNullableSpinner : ISpinnerControl, IAppliedSpinnerValueControl
    {
        public string AutomationId => "QuantitySpinner";
        public string Name => AutomationId;
        public bool IsEnabled => true;
        public double? AppliedValue { get; set; }
        public double Value { get => AppliedValue ?? 0d; set { } }
        public double? ReadAppliedValue() => AppliedValue;
    }

    private sealed class FakeTextBoxControl(string automationId, string text) : ITextBoxControl, IUiControlAvailability
    {
        public string AutomationId { get; } = automationId;

        public string Name => AutomationId;

        public bool IsEnabled => true;

        public bool IsAvailable => true;

        public string Text { get; set; } = text;

        public int EnterCount { get; private set; }

        public bool IgnoreEnteredValue { get; init; }

        public void Enter(string value)
        {
            EnterCount++;
            if (!IgnoreEnteredValue) Text = value;
        }
    }
}
