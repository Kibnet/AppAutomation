using AppAutomation.Abstractions;
using TUnit.Assertions;

namespace DotnetDebug.AppAutomation.Authoring.Pages;

[UiControl("Missing", UiControlType.CheckBox, "Option:23", FallbackToName = false)]
public sealed partial class VirtualizedSearchPage(IUiControlResolver resolver) :
    UiPage(new CardScope(resolver.WithVirtualizedSearch("OptionsScroll", automationIdPrefix: "Option:")))
{
    // Like a card resolver in a client, apply the current scope to generated properties and probes.
    private sealed class CardScope(IUiControlResolver inner) : IUiControlResolver
    {
        public UiRuntimeCapabilities Capabilities => inner.Capabilities;
        public T Resolve<T>(UiControlDefinition definition) where T : class =>
            inner.Resolve<T>(definition.PropertyName == nameof(Missing)
                ? definition with { Scope = new("Primary", FallbackToName: false) } : definition);
    }

    public ICheckBoxControl First => Box("Primary", 0);
    public ICheckBoxControl Middle => Box("Primary", 5);
    public ICheckBoxControl Last => Box("Primary", 10);
    public ICheckBoxControl Disabled => Box("Primary", 2);
    public ICheckBoxControl Short => Box("Other", 0);
    public ICheckBoxControl ShortDisabled => Box("Other", 1);
    public ICheckBoxControl Duplicate => Box("Duplicate", 0);
    public ITextBoxControl Input => Resolve<ITextBoxControl>(new(nameof(Input), UiControlType.TextBox, "Option:input")
        { Scope = new("Primary", FallbackToName: false) });
    public IButtonControl Apply => Resolve<IButtonControl>(new(nameof(Apply), UiControlType.Button, "Option:apply")
        { Scope = new("Primary", FallbackToName: false) });
    public ILabelControl Changes => Resolve<ILabelControl>(new(nameof(Changes), UiControlType.Label, "Changes"));

    private ICheckBoxControl Box(string card, int index, [System.Runtime.CompilerServices.CallerMemberName] string property = "") =>
        Resolve<ICheckBoxControl>(new(property, UiControlType.CheckBox, $"Option:{index}") { Scope = new(card, FallbackToName: false) });

    public void VerifySelection()
    {
        this.WaitUntilIsChecked(p => p.Last, false);
        this.WaitUntilIsChecked(p => p.First, false);
        this.SetChecked(p => p.Last, true);
        Expect("Primary:10:True:1");
        this.SetChecked(p => p.Last, true);
        Expect("Primary:10:True:1");
        this.SetChecked(p => p.Middle, true);
        Expect("Primary:5:True:2");
        this.SetChecked(p => p.First, true);
        Expect("Primary:0:True:3");
        this.WaitUntilIsChecked(p => p.Last, true);
        this.SetChecked(p => p.Short, true);
        Expect("Other:0:True:4");
        this.SetChecked(p => p.First, false);
        Expect("Primary:0:False:5");
    }

    private void Expect(string expected)
    {
        if (Changes.Text != expected)
            throw new InvalidOperationException($"Expected application changes {expected}, observed {Changes.Text}.");
    }

    public async Task VerifyDisabledCheckBoxes()
    {
        // A slow full traversal can exhaust the input budget before the first enabled-state read.
        this.WaitUntilIsEnabled(p => p.Disabled, false);
        var blocked = Assert.Throws<UiOperationException>(() => this.SetChecked(p => p.Disabled, true, timeoutMs: 1200));
        await Assert.That(blocked.InnerException).IsTypeOf<TimeoutException>();
        await Assert.That(blocked.FailureContext.OperationName).IsEqualTo("SetChecked");

        // The entire short list fits in the viewport. An unresolved target must not pass this check.
        var disabled = Assert.Throws<UiOperationException>(() => this.SetChecked(p => p.ShortDisabled, true, timeoutMs: 1200));
        await Assert.That(disabled.FailureContext.LastObservedValue).IsEqualTo("IsEnabled=False");
        await Assert.That(Changes.Text).IsEqualTo("none");
    }

    public void VerifyTextAndButton()
    {
        this.EnterText(p => p.Input, "sample");
        this.WaitUntilTextEquals(p => p.Input, "sample");
        this.WaitUntilNameEquals(p => p.Apply, "Apply");
        this.ClickButton(p => p.Apply);
        this.WaitUntilTextEquals(p => p.Changes, "Primary:sample:1");
    }
}
