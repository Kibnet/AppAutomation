using AppAutomation.Abstractions;

namespace DotnetDebug.AppAutomation.Authoring.Pages;

public sealed partial class MainWindowPage
{
    private static UiControlDefinition ShowDelayedStatusButtonDefinition { get; } =
        new("ShowDelayedStatusButton", UiControlType.Button, "ShowDelayedStatusButton", UiLocatorKind.AutomationId, FallbackToName: false);

    private static UiControlDefinition DelayedStatusLabelDefinition { get; } =
        new("DelayedStatusLabel", UiControlType.Label, "DelayedStatusLabel", UiLocatorKind.AutomationId, FallbackToName: false);

    public IButtonControl ShowDelayedStatusButton => Resolve<IButtonControl>(ShowDelayedStatusButtonDefinition);

    public ILabelControl DelayedStatusLabel => Resolve<ILabelControl>(DelayedStatusLabelDefinition);

    private readonly IUiControlResolver _innerResolver;
    internal MainWindowPage OnStatusLookup(Action<int> lookup) => new(new ObservedStatus(_innerResolver, lookup));

    private sealed class ObservedStatus(IUiControlResolver inner, Action<int> lookup) : IUiControlResolver
    {
        private int _reads;
        public UiRuntimeCapabilities Capabilities => inner.Capabilities;

        public TControl Resolve<TControl>(UiControlDefinition definition) where TControl : class
        {
            if (definition.PropertyName == nameof(DelayedStatusLabel))
                lookup(++_reads);
            return inner.Resolve<TControl>(definition);
        }
    }
}
