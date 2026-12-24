using AppAutomation.Abstractions;
using TUnit.Assertions;
using TUnit.Core;

namespace AppAutomation.Abstractions.Tests;

public sealed class VirtualizedSearchTests
{
    [Test]
    public async Task StartingOccurrenceCannotBeLostAfterMovingBackToTheTop()
    {
        var address = Address with { VirtualizedSearch = new VirtualizedSearchRule("Scroll", _ => true) };
        var definition = address with { Lookup = VirtualizedLookup.Bind(address) };
        var offset = 0.75;
        var initial = true;
        var error = Assert.Throws<UiControlResolutionException>(() =>
            VirtualizedTraversal.Find<object>(definition,
                () =>
                {
                    var position = new VirtualizedPosition(offset, 0.25);
                    return initial || offset == 0
                        ? new(position, new object(), new(position, offset + 0.02, offset + 0.06))
                        : new(position, null, default);
                },
                next => { initial = false; offset = next; }));
        await Assert.That(error.Failure).IsEqualTo(UiControlResolutionFailure.Ambiguous);
    }

    [Test]
    public async Task StationaryOrSkippedViewDoesNotProveAbsence()
    {
        foreach (var destination in new[] { 0d, 0.6 })
        {
            var definition = Address with { VirtualizedSearch = new VirtualizedSearchRule("Scroll", _ => true) };
            definition = definition with { Lookup = VirtualizedLookup.Bind(definition) };
            var position = 0d;
            var moves = 0;
            var error = Assert.Throws<InvalidOperationException>(() =>
                VirtualizedTraversal.Find<object>(definition,
                    () => new(new(position, 0.25), null, default),
                    _ => { position = destination; moves++; }));
            await Assert.That(error.Message).Contains("progress");
            await Assert.That(moves).IsEqualTo(1);
        }
    }

    private static readonly UiControlDefinition Address = new("Option", UiControlType.CheckBox, "Option:1");

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task VirtualizedLookupTimeoutBeforeInputKeepsOperationContext(bool afterEnabledCheck)
    {
        var timeout = new TimeoutException("Lookup budget exhausted.");
        var provider = new Provider();
        if (afterEnabledCheck)
            provider.OnEnabledRead = () => provider.LookupTimeout = timeout;
        else
            provider.LookupTimeout = timeout;
        var page = new Page(new ScopedResolver(provider.WithVirtualizedSearch("Scroll", "Option:"), () => false));

        var error = Assert.Throws<UiOperationException>(() => page.SetChecked(p => p.Option, true, timeoutMs: 1200));

        await Assert.That(error.InnerException).IsSameReferenceAs(timeout);
        await Assert.That(error.FailureContext.OperationName).IsEqualTo("SetChecked");
        await Assert.That(error.FailureContext.Timeout).IsEqualTo(TimeSpan.FromMilliseconds(1200));
        await Assert.That(error.FailureContext.LocatorValue).IsEqualTo("Option:1");
        await Assert.That(error.FailureContext.ControlScope?.LocatorValue).IsEqualTo("A");
        await Assert.That(error.FailureContext.LastObservedValue).IsNull();
        await Assert.That(provider.Inputs).IsEqualTo(0);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CannotSwitchToAnotherCardWhileSettingOrVerifying(bool afterInput)
    {
        var provider = new Provider();
        var page = new Page(new ScopedResolver(provider.WithVirtualizedSearch("Scroll", new[] { "Option" }),
            () => afterInput ? provider.Inputs > 0 : provider.Resolutions > 0));
        var error = Assert.Throws<UiOperationException>(() => page.SetChecked(p => p.Option, true));
        await Assert.That(error.ToString()).Contains("scope or locator changed");
        await Assert.That(provider.Inputs).IsEqualTo(afterInput ? 1 : 0);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ChangingCardsBeforeButtonOrTextInputDoesNotPerformTheAction(bool text)
    {
        var provider = new Provider();
        var page = new Page(new ScopedResolver(provider.WithVirtualizedSearch("Scroll", "Option:"),
            () => provider.Resolutions > 0));
        var failure = Assert.Throws<UiOperationException>(() =>
        {
            if (text) page.EnterText(p => p.Input, "saved");
            else page.ClickButton(p => p.Apply);
        });
        await Assert.That(failure.ToString()).Contains("scope or locator changed");
        await Assert.That(provider.Inputs).IsEqualTo(0);
    }

    [Test]
    public async Task VirtualizedCommandsUseOneCallerBudgetAndNeverRepeatInput()
    {
        var provider = new Provider();
        var page = new Page(new ScopedResolver(provider.WithVirtualizedSearch("Scroll", "Option:"), () => false));
        const int timeout = 20_000;
        using (Assert.Multiple())
        {
            foreach (var run in new Action[]
            {
                () => page.ClickButton(p => p.Apply, timeout),
                () => page.EnterText(p => p.Input, "saved", timeout),
                () => page.WaitUntilTextEquals(p => p.Input, "saved", timeout),
                () => page.WaitUntilTextContains(p => p.Input, "ave", timeout),
                () => page.WaitUntilNameEquals(p => p.Apply, "Option", timeout),
                () => page.WaitUntilNameContains(p => p.Apply, "pti", timeout),
                () => page.SetSpinnerValue(p => p.Input, 42, timeout)
            })
            {
                provider.Budgets.Clear();
                run();
                await Assert.That(provider.Budgets.Distinct().Count()).IsEqualTo(1);
                await Assert.That(provider.Budgets[0].RemainingMilliseconds).IsGreaterThan(5000);
            }
            await Assert.That(provider.Inputs).IsEqualTo(3);
            await Assert.That(provider.Text).IsEqualTo("42");
        }
    }

    [Test]
    public async Task VirtualizedPasteRejectsCardSwitchAcrossAwaitWithoutRepeatedInput()
    {
        var provider = new Provider();
        var page = new Page(new ScopedResolver(provider.WithVirtualizedSearch("Scroll", "Option:"),
            () => provider.Inputs > 0));
        await Assert.That(() => page.PasteTextFromClipboardAsync(p => p.Input, "pasted"))
            .Throws<InvalidOperationException>().WithMessageContaining("scope or locator changed");
        await Assert.That(provider.Inputs).IsEqualTo(1);
    }

    [Test]
    public async Task MissingScopeAndOverlappingRulesAreRejectedBeforeProviderLookup()
    {
        var provider = new Provider();
        var inner = provider.WithVirtualizedSearch("Scroll", "Option:");
        Assert.Throws<InvalidOperationException>(() => inner.Resolve<ICheckBoxControl>(Address));
        var overlap = inner.WithVirtualizedSearch("Other", new[] { "Option" });
        Assert.Throws<InvalidOperationException>(() => overlap.Resolve<ICheckBoxControl>(Address with { Scope = new("A") }));
        await Assert.That(provider.Resolutions).IsEqualTo(0);
    }

    private sealed class Page(IUiControlResolver resolver) : UiPage(resolver)
    {
        public ICheckBoxControl Option => Resolve<ICheckBoxControl>(Address);
        public IButtonControl Apply => Resolve<IButtonControl>(new(nameof(Apply), UiControlType.Button, "Option:apply"));
        public ITextBoxControl Input => Resolve<ITextBoxControl>(new(nameof(Input), UiControlType.TextBox, "Option:input"));
    }

    private sealed class ScopedResolver(IUiControlResolver inner, Func<bool> switched) : IUiControlResolver
    {
        public UiRuntimeCapabilities Capabilities => inner.Capabilities;
        public T Resolve<T>(UiControlDefinition definition) where T : class =>
            inner.Resolve<T>(definition with { Scope = new(switched() ? "B" : "A") });
    }

    private sealed class Provider : IUiControlResolver, ICheckBoxControl, IButtonControl, IClipboardPasteTarget, IBudgetedTextEntry
    {
        public UiRuntimeCapabilities Capabilities { get; } = new("virtualized") { SupportsClipboardText = true };
        public int Resolutions { get; private set; }
        public int Inputs { get; private set; }
        public TimeoutException? LookupTimeout { get; set; }
        public Action? OnEnabledRead { get; set; }
        public List<UiOperationTimeoutBudget> Budgets { get; } = [];
        public T Resolve<T>(UiControlDefinition definition) where T : class
        {
            Resolutions++;
            if (LookupTimeout is not null) throw LookupTimeout;
            definition.Lookup!.CheckOwner(definition.Scope!.LocatorValue);
            Budgets.Add(definition.Lookup.Budget);
            definition.Lookup.Confirm(new(new(0, 1), 0, 1));
            return (T)(object)this;
        }

        public string AutomationId => Address.LocatorValue;
        public string Name => "Option";
        public bool IsEnabled
        {
            get
            {
                OnEnabledRead?.Invoke();
                return true;
            }
        }
        public bool? IsChecked { get => Inputs > 0; set => Inputs++; }
        public string Text { get; set; } = "";
        public void Invoke() => Inputs++;
        public async Task PasteFromClipboardAsync(int timeoutMs, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            Enter("pasted");
        }
        public void Enter(string value) { Inputs++; Text = value; }
        public void Enter(string value, UiOperationTimeoutBudget budget)
        {
            Budgets.Add(budget);
            Enter(value);
        }
    }
}
