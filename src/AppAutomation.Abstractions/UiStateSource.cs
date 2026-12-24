namespace AppAutomation.Abstractions;

public static partial class UiControlResolverExtensions
{
    /// <summary>
    /// Reads facts published by UiStatePublisher on a single existing control.
    /// The control must be a stable, accessible ancestor of the addressed targets.
    /// </summary>
    public static IUiControlResolver WithElementStateSource(this IUiControlResolver resolver,
        string scopeAutomationId, params string[] propertyNames)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeAutomationId);
        ArgumentNullException.ThrowIfNull(propertyNames);
        if (propertyNames.Length == 0 || propertyNames.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Provide at least one valid page property.", nameof(propertyNames));
        return resolver.WithAdapters(new UiStateSource(scopeAutomationId, null,
            propertyNames.ToHashSet(StringComparer.Ordinal)));
    }

    internal static UiStateProbe ResolveStateRoot(this IUiControlResolver resolver, UiControlDefinition definition,
        string locator, UiLocatorKind kind, bool fallbackToName, UiControlType type = UiControlType.AutomationElement) =>
        resolver.Resolve<UiStateProbe>(definition with
        {
            LocatorValue = locator,
            LocatorKind = kind,
            ControlType = type,
            FallbackToName = fallbackToName
        });

    /// <summary>
    /// Binds page properties to a logical state source inside their current window.
    /// This registration only participates in state queries, never in normal input or resolution.
    /// </summary>
    public static IUiControlResolver WithStateSource(this IUiControlResolver resolver,
        string scopeAutomationId, string statusAutomationId, params string[] propertyNames)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeAutomationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(statusAutomationId);
        ArgumentNullException.ThrowIfNull(propertyNames);
        if (scopeAutomationId == statusAutomationId || propertyNames.Length == 0
            || propertyNames.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Provide distinct scope and status IDs and at least one page property.");
        return resolver.WithAdapters(new UiStateSource(scopeAutomationId, statusAutomationId,
            propertyNames.ToHashSet(StringComparer.Ordinal)));
    }
}

internal sealed record UiStateSource(string ScopeId, string? StatusId, HashSet<string> Properties) : IUiControlAdapter
{
    internal bool OnElement => StatusId is null;
    public bool CanResolve(Type requestedType, UiControlDefinition definition) =>
        requestedType == typeof(UiStateProbe) && Properties.Contains(definition.PropertyName);

    public object Resolve(Type requestedType, UiControlDefinition definition, IUiControlResolver innerResolver)
    {
        if (definition.StateSource is not null)
            throw new InvalidOperationException("Only one state source can be registered for a property.");
        return innerResolver.Resolve<UiStateProbe>(definition with { StateSource = this });
    }
}

internal delegate UiStateObservation UiStateProbe(UiStateRequest request);
internal delegate T? UiStateLookup<T>(T parent, string locator, UiLocatorKind kind, bool includeName = false) where T : class;
internal readonly record struct UiStateObservation(bool? Value, string? Reason = null);

// Null means the provider cannot inspect the schema (e.g. UIA). Missing means it did inspect it.
internal enum NativeColumnVisibility { Missing, Hidden, Visible }

internal sealed class UiStateRequest(string? column, GridRowSelector? row, UiOperationTimeoutBudget budget, bool? expected)
{
    private string? _owner;
    private string? _lastPayload;
    private long _revision;
    private bool _polling;
    private string? _unmatchedStamp;
    internal UiControlDefinition? ObservedDefinition { get; private set; }
    private object? _windowIdentity;
    private object? _scopeIdentity;
    private object? _publisherIdentity;
    private object? _scrollIdentity;
    internal bool IsExistence { get; init; }

    // Providers differ in how they read the tree, not in how missing facts or stale owners are interpreted.
    public UiStateObservation Observe<T>(UiControlDefinition definition, T window,
        UiStateLookup<T> find, Func<T, string?> status,
        Func<T, bool?> visible, Func<T, GridColumnDefinition, NativeColumnVisibility?>? columnVisible = null,
        UiStateLookup<T>? first = null,
        Func<T, object>? identity = null)
        where T : class
    {
        if (IsExistence || definition.StateSource is { OnElement: true } || definition.VirtualizedSearch is not null)
        {
            if (IsExistence && definition.ExistenceTargetType is null)
                throw new NotSupportedException("The resolver lost the existence binding.");
            ArgumentException.ThrowIfNullOrWhiteSpace(definition.LocatorValue);
            if (!Enum.IsDefined(definition.LocatorKind) || definition.Scope is { } scope
                && (string.IsNullOrWhiteSpace(scope.LocatorValue) || !Enum.IsDefined(scope.LocatorKind)))
                throw new InvalidOperationException("Invalid control locator or scope.");
            if (ObservedDefinition is not null && ObservedDefinition != definition)
                throw new InvalidOperationException("The resolved locator or scope changed during the wait.");
            ObservedDefinition = definition;
            var current = identity?.Invoke(window) ?? window;
            if (!Equals(_windowIdentity ??= current, current))
                throw new InvalidOperationException("The window changed during the wait.");
        }
        // A cheap first match can only defer the wait. Never accept it as proof of uniqueness.
        else if (_polling && first is not null)
        {
            var candidate = ObserveCore(definition, window, first, status, visible, columnVisible);
            if (candidate.Value != expected)
                return candidate;
            _ = budget.Remaining;
        }
        _polling = !IsExistence && expected.HasValue;
        return ObserveCore(definition, window, find, status, visible, columnVisible, identity);
    }

    private UiStateObservation ObserveCore<T>(UiControlDefinition definition, T window,
        UiStateLookup<T> find, Func<T, string?> status,
        Func<T, bool?> visible, Func<T, GridColumnDefinition, NativeColumnVisibility?>? columnVisible, Func<T, object>? identity = null)
        where T : class
    {
        T? FindTarget(T root, string locator, UiLocatorKind kind, bool fallbackToName)
        {
            // Scoped resolution matches ID or Name in one pass. An ID hit must not hide a second scope.
            if (definition.Scope is not null &&
                (IsExistence || definition.StateSource is { OnElement: true } || definition.VirtualizedSearch is not null))
                return find(root, locator, kind, fallbackToName);
            return find(root, locator, kind) ?? (fallbackToName && kind != UiLocatorKind.Name
                ? find(root, locator, UiLocatorKind.Name) : null);
        }

        var gridColumn = ValidateAddress(definition);
        var parent = window;
        if (definition.Scope is { } scope)
        {
            if (scope.AnchorLocatorValue is not null)
                throw new NotSupportedException("A popup anchor alone cannot identify a state source.");
            parent = FindTarget(window, scope.LocatorValue, scope.LocatorKind, scope.FallbackToName);
            if (parent is null)
                return new(null, $"Scope '{scope.LocatorValue}' is missing.");
            if (IsExistence || definition.StateSource is { OnElement: true } || definition.VirtualizedSearch is not null)
            {
                var current = identity?.Invoke(parent) ?? parent;
                if (!Equals(_scopeIdentity ??= current, current))
                    throw new InvalidOperationException($"Scope '{scope.LocatorValue}' changed during the wait.");
            }
        }

        T TargetRoot(T root)
        {
            if (definition.VirtualizedSearch is not { } search) return root;
            var scroll = find(root, search.ScrollId, UiLocatorKind.AutomationId)
                ?? throw new InvalidOperationException($"Missing scroll viewer '{search.ScrollId}' in the state scope.");
            var current = identity?.Invoke(scroll) ?? scroll;
            if (!Equals(_scrollIdentity ??= current, current))
                throw new InvalidOperationException("The state scroll viewer changed during observation.");
            return scroll;
        }

        UiStateObservation ConfirmAbsence()
        {
            if (definition.Scope is { } original)
            {
                var verified = FindTarget(window, original.LocatorValue, original.LocatorKind, original.FallbackToName);
                if (verified is null || !Equals(_scopeIdentity, identity?.Invoke(verified) ?? verified))
                    return new(null, $"Scope '{original.LocatorValue}' changed during observation.");
            }
            return new(false);
        }

        _ = budget.Remaining;
        if (definition.StateSource is not { } source)
        {
            var target = FindTarget(TargetRoot(parent), definition.LocatorValue, definition.LocatorKind, definition.FallbackToName);
            if (IsExistence)
            {
                if (target is null && definition.VirtualizedSearch is not null)
                    return new(null, "Missing virtualized control. A published absence fact is required.");
                if (target is null)
                    return ConfirmAbsence();
                _ = visible(target); // Validate the native type, not visibility or availability.
                return new(true);
            }
            if (target is null)
                return new(null, "No matching element. A missing locator is not a hidden control.");
            _ = budget.Remaining;
            var visibility = visible(target);
            if (column is null)
                return visibility is null
                    ? new(null, "Offscreen is not hidden. Register a visibility fact with WithStateSource.")
                    : new(visibility);
            if (visibility != true)
                return new(null, "The grid is not visible.");
            if (row is null && gridColumn is not null
                && ColumnValue(columnVisible?.Invoke(target, gridColumn), gridColumn) is bool value)
                return new(value);
            throw new NotSupportedException("No authoritative state is available. Register a state source with WithStateSource.");
        }

        if (definition.LocatorKind != UiLocatorKind.AutomationId)
            throw new NotSupportedException("Published state requires an AutomationId locator.");
        var host = find(parent, source.ScopeId, UiLocatorKind.AutomationId);
        if (host is null)
            return new(null, $"State scope '{source.ScopeId}' is missing.");
        if (source.OnElement)
        {
            var current = identity?.Invoke(host) ?? host;
            if (!Equals(_publisherIdentity ??= current, current))
                throw new InvalidOperationException("The state publisher changed during the wait.");
        }
        var stamp = status(host);
        _ = budget.Remaining;
        // A registered publisher must advance its stamp for every change. Do not fetch
        // and deserialize the same grid on every poll. An old stamp can never pass the wait.
        if (stamp is not null && stamp == _unmatchedStamp)
            return new(null, "State still differs from the requested value; awaiting the next revision.");
        var payload = stamp;
        if (source.StatusId is { } statusId)
        {
            var publisher = find(host, statusId, UiLocatorKind.AutomationId);
            payload = publisher is null ? null : status(publisher);
        }
        if (string.IsNullOrEmpty(stamp) || string.IsNullOrEmpty(payload))
            return new(null, $"State publisher '{source.StatusId ?? source.ScopeId}' is unavailable in scope '{source.ScopeId}'.");
        _ = budget.Remaining;
        var snapshot = UiStateSnapshot.Parse(payload, source.OnElement);
        if (snapshot.ScopeId != source.ScopeId || _owner is not null && _owner != snapshot.InstanceId)
            throw new InvalidOperationException($"Unexpected state owner for scope '{source.ScopeId}'.");
        if (!source.OnElement && snapshot.Stamp != stamp || snapshot.Revision < _revision)
            return new(null, $"Scope '{source.ScopeId}' has a stale state.");
        if ((IsExistence || source.OnElement) && _owner is not null && snapshot.Revision == _revision && _lastPayload != payload)
            throw new InvalidOperationException("The state source changed without advancing its revision.");
        if (IsExistence || source.OnElement) _lastPayload = payload;
        _owner = snapshot.InstanceId;
        _revision = snapshot.Revision;
        if (!snapshot.Ready)
            return new(null, $"Scope '{source.ScopeId}' has a pending state.");

        var id = definition.LocatorValue;
        var control = IsExistence
            ? FindTarget(TargetRoot(parent), id, UiLocatorKind.AutomationId, definition.FallbackToName)
            : find(TargetRoot(host), id, UiLocatorKind.AutomationId);
        _ = budget.Remaining;
        bool? nativeVisible = control is null ? null : visible(control);
        var nativeColumn = row is null && control is not null && gridColumn is not null && nativeVisible != false
            ? columnVisible?.Invoke(control, gridColumn) : null;
        if (source.OnElement)
        {
            if (definition.Scope is { } address)
            {
                var scoped = FindTarget(window, address.LocatorValue, address.LocatorKind, address.FallbackToName);
                if (scoped is null || !Equals(_scopeIdentity, identity?.Invoke(scoped) ?? scoped))
                    return new(null, "The state scope changed during observation.");
                parent = scoped;
            }
            var current = find(parent, source.ScopeId, UiLocatorKind.AutomationId);
            if (current is null || !Equals(_publisherIdentity, identity?.Invoke(current) ?? current) || status(current) != stamp)
                return new(null, "The state host changed during observation.");
        }
        else if (status(host) != stamp)
            return new(null, "State changed during observation.");

        var published = FindFact(snapshot, id, null, null);
        if (published is not null && definition.ControlType != UiControlType.AutomationElement
            && (control is null || published.ControlType.HasValue) && published.ControlType != definition.ControlType)
            throw new InvalidOperationException($"Expected {definition.ControlType} at '{id}', found "
                + (published.ControlType?.ToString() ?? "no published control type") + ".");
        if (published is { IsAbsent: true })
        {
            if (control is not null)
                throw new InvalidOperationException("The published absence conflicts with a native control.");
            if (!IsExistence)
                return new(null, "An absent control has no visibility or cell state.");
            if (source.OnElement) return new(false);
            var verified = find(parent, source.ScopeId, UiLocatorKind.AutomationId);
            if (verified is null || !Equals(identity?.Invoke(verified) ?? verified, identity?.Invoke(host) ?? host)
                || status(verified) != stamp)
                return new(null, "The state host changed during observation.");
            return ConfirmAbsence();
        }
        CheckConsistency(published, nativeVisible);
        if (IsExistence)
            return control is not null || published is not null
                ? new(true) : new(null, "No published fact confirms whether the control still exists.");
        if (column is null)
            return published is null ? new(null, "No visibility fact for this control.") : Observed(published);
        if (control is null || (published?.Value ?? nativeVisible) != true)
            return new(null, "The grid is unavailable or hidden.");

        var fact = FindFact(snapshot, id, column, row, source.OnElement);
        if (fact is null || fact.Matches == 0)
            return new(null, "Column or row not present in the current state.");
        if (fact.Matches > 1)
            throw new InvalidOperationException("The selected cell's row is ambiguous in the current view.");
        if (row is null) CheckConsistency(fact, ColumnValue(nativeColumn, gridColumn!, fact));
        return Observed(fact);

        UiStateObservation Observed(UiStateFact current)
        {
            if (expected.HasValue && current.Value != expected)
                _unmatchedStamp = stamp;
            return new(current.Value);
        }
    }

    private GridColumnDefinition? ValidateAddress(UiControlDefinition definition)
    {
        if (column is null) return null;
        var grid = definition.StateGrid ?? throw new InvalidOperationException(
            $"Register the columns of '{definition.PropertyName}' with WithGridAutomation.");
        if (grid.FindColumn(column) is not { IsObjectKey: false } target)
            throw new InvalidOperationException($"Unknown or non-visual grid column '{column}'.");
        if (row is not null && (row.Conditions.Count != grid.RowIdentityColumns.Count
            || row.Conditions.Any(c => !grid.RowIdentityColumns.Contains(c.ColumnName, StringComparer.Ordinal))))
            throw new InvalidOperationException("The row selector must match all registered identity columns.");
        return target;
    }

    private static bool? ColumnValue(NativeColumnVisibility? native, GridColumnDefinition column,
        UiStateFact? published = null) => native switch
    {
        NativeColumnVisibility.Visible => true,
        NativeColumnVisibility.Hidden => false,
        // Removing a column can implement hiding. Only the matching ready fact can establish that.
        NativeColumnVisibility.Missing when published is not { Value: false } =>
            throw new InvalidOperationException($"Source column for '{column.LogicalName}' is missing from the grid schema."),
        _ => null
    };

    private static void CheckConsistency(UiStateFact? fact, bool? native)
    {
        if (fact is not null && native is not null && fact.Value != native)
            throw new InvalidOperationException("The published state conflicts with the native UI state.");
    }

    private static UiStateFact? FindFact(UiStateSnapshot snapshot, string id, string? name, GridRowSelector? selector, bool element = false)
    {
        var key = selector is null ? null : element
            ? GridRowSelectionSet.Key(UiStateSnapshot.ElementKey(selector.Conditions))
            : GridRowSelectionSet.Key(selector);
        var matches = snapshot.Facts.Where(f => f.AutomationId == id && f.ColumnName == name
            && (f.Row is null ? key is null : key is not null && GridRowSelectionSet.Key(f.Row) == key)).Take(2).ToArray();
        if (matches.Length > 1)
            throw new InvalidOperationException("The state source contains duplicate facts for the requested address.");
        return matches.SingleOrDefault();
    }
}
