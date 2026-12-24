namespace AppAutomation.Abstractions;

public static partial class UiControlResolverExtensions
{
    /// <summary>Locate exact AutomationIds in a scroll viewer within the caller's current scope.</summary>
    public static IUiControlResolver WithVirtualizedSearch(this IUiControlResolver resolver,
        string scrollAutomationId, string automationIdPrefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scrollAutomationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(automationIdPrefix);
        return resolver.WithAdapters(new VirtualizedSearchRule(scrollAutomationId,
            d => d.LocatorValue.StartsWith(automationIdPrefix, StringComparison.Ordinal)));
    }

    /// <summary>Restrict virtualized lookup to explicitly named page properties.</summary>
    public static IUiControlResolver WithVirtualizedSearch(this IUiControlResolver resolver,
        string scrollAutomationId, IEnumerable<string> propertyNames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scrollAutomationId);
        ArgumentNullException.ThrowIfNull(propertyNames);
        var names = propertyNames.ToHashSet(StringComparer.Ordinal);
        if (names.Count == 0 || names.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Supply at least one valid property name.", nameof(propertyNames));
        return resolver.WithAdapters(new VirtualizedSearchRule(scrollAutomationId, d => names.Contains(d.PropertyName)));
    }
}

internal sealed class VirtualizedSearchRule(string scrollId, Func<UiControlDefinition, bool> matches) : IUiControlAdapter
{
    internal string ScrollId => scrollId;

    public bool CanResolve(Type requestedType, UiControlDefinition definition) =>
        definition is { LocatorKind: UiLocatorKind.AutomationId, TimePickerIntent: null, RequireVisibleExactMatch: false,
            ControlType: UiControlType.CheckBox or UiControlType.Button or UiControlType.TextBox
                or UiControlType.Label or UiControlType.AutomationElement }
        && (requestedType == typeof(UiStateProbe) || typeof(IUiControl).IsAssignableFrom(requestedType))
        && matches(definition);

    public object Resolve(Type requestedType, UiControlDefinition definition, IUiControlResolver innerResolver)
    {
        if (definition.VirtualizedSearch is not null)
            throw new InvalidOperationException($"Several scroll rules match '{definition.PropertyName}'.");
        if (definition.Scope is null || string.IsNullOrWhiteSpace(definition.Scope.LocatorValue))
            throw new InvalidOperationException($"Virtualized search for '{definition.PropertyName}' requires an explicit parent scope.");

        definition = definition with { VirtualizedSearch = this, FallbackToName = false };
        if (requestedType == typeof(UiStateProbe))
            return innerResolver.Resolve<UiStateProbe>(definition);

        var lookup = VirtualizedLookup.Bind(definition);
        var control = innerResolver.Resolve<IUiControl>(definition with { Lookup = lookup });
        if (!lookup.Verified)
            throw new NotSupportedException($"The provider did not verify virtualized target '{definition.PropertyName}'.");
        return control;
    }
}

// A command can resolve a property several times through external scope wrappers. Only expose
// the lookup while running that synchronous getter, never across input, polling delays or awaits.
internal sealed class VirtualizedLookup
{
    [ThreadStatic] private static Command? _current;

    internal sealed class Command(int timeoutMs, bool observeOnly = false, UiOperationTimeoutBudget? budget = null)
    {
        // Ordinary controls still let UiWait validate the timeout and build its failure context.
        private readonly UiOperationTimeoutBudget? _budget = budget ?? (timeoutMs > 0
            ? UiOperationTimeoutBudget.Start(timeoutMs, "virtualized control lookup") : null);
        internal VirtualizedLookup? Lookup { get; set; }
        internal UiOperationTimeoutBudget Budget => _budget ?? throw new ArgumentOutOfRangeException(nameof(timeoutMs));
        internal bool ObserveOnly => observeOnly;
        internal TimeSpan Remaining() => Lookup is null ? TimeSpan.FromMilliseconds(timeoutMs) : Budget.Remaining;

        internal T Resolve<T>(Func<T> read)
        {
            var previous = _current;
            _current = this;
            try
            {
                if (Lookup is not null) Lookup.Verified = false;
                var result = read();
                if (Lookup is { Verified: false })
                    throw new InvalidOperationException("The virtualized search binding was lost during the operation.");
                return result;
            }
            finally { _current = previous; }
        }

        internal T InputTarget<T>(Func<T> current) where T : IUiControl
        {
            var target = current();
            if (Lookup is not null)
            {
                if (!target.IsEnabled)
                    throw new InvalidOperationException("The virtualized control was disabled before input.");
                _ = Budget.Remaining;
            }
            return target;
        }
    }

    private readonly UiControlDefinition _address;
    private object? _owner;
    internal UiOperationTimeoutBudget Budget { get; }
    internal bool Verified { get; private set; }
    internal bool ObserveOnly { get; }
    internal VirtualizedHit? Hit { get; private set; }

    private VirtualizedLookup(UiControlDefinition address, UiOperationTimeoutBudget budget)
    {
        _address = address;
        ObserveOnly = _current?.ObserveOnly == true;
        Budget = budget;
    }

    internal static VirtualizedLookup Bind(UiControlDefinition address)
    {
        if (_current is not { } command)
            return new(address, UiOperationTimeoutBudget.Start(5000, "virtualized control lookup"));

        var lookup = command.Lookup ??= new VirtualizedLookup(address, command.Budget);
        if (lookup._address != address)
            throw new InvalidOperationException($"The scope or locator changed while resolving '{address.PropertyName}'.");
        lookup.Verified = false;
        return lookup;
    }

    internal void CheckOwner(object owner)
    {
        _ = Budget.Remaining;
        if (!Equals(_owner ??= owner, owner))
            throw new InvalidOperationException($"The window, parent or scroll viewer changed while resolving '{_address.PropertyName}'.");
    }

    internal void Confirm(VirtualizedHit hit)
    {
        _ = Budget.Remaining;
        Verified = true;
        Hit = hit;
    }
}
