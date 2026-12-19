namespace AppAutomation.Abstractions;

public static partial class UiControlResolverExtensions
{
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

internal sealed record UiStateSource(string ScopeId, string StatusId, HashSet<string> Properties) : IUiControlAdapter
{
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
internal readonly record struct UiStateObservation(bool? Value, string? Reason = null);

internal sealed class UiStateRequest(string? column, GridRowSelector? row, UiOperationTimeoutBudget budget, bool? expected)
{
    private string? _owner;
    private long _revision;
    private bool _polling;
    private string? _unmatchedStamp;

    // Providers differ in how they read the tree, not in how missing facts or stale owners are interpreted.
    public UiStateObservation Observe<T>(UiControlDefinition definition, T window,
        Func<T, string, UiLocatorKind, T?> find, Func<T, string?> status,
        Func<T, bool?> visible, Func<T, GridColumnDefinition, bool?>? columnVisible = null,
        Func<T, string, UiLocatorKind, T?>? first = null)
        where T : class
    {
        // A cheap first match can only defer the wait. Never accept it as proof of uniqueness.
        if (_polling && first is not null)
        {
            var candidate = ObserveCore(definition, window, first, status, visible, columnVisible);
            if (candidate.Value != expected)
                return candidate;
            _ = budget.Remaining;
        }
        _polling = expected.HasValue;
        return ObserveCore(definition, window, find, status, visible, columnVisible);
    }

    private UiStateObservation ObserveCore<T>(UiControlDefinition definition, T window,
        Func<T, string, UiLocatorKind, T?> find, Func<T, string?> status,
        Func<T, bool?> visible, Func<T, GridColumnDefinition, bool?>? columnVisible)
        where T : class
    {
        T? FindTarget(T root, string locator, UiLocatorKind kind, bool fallbackToName) =>
            find(root, locator, kind) ?? (fallbackToName && kind != UiLocatorKind.Name
                ? find(root, locator, UiLocatorKind.Name) : null);

        var gridColumn = ValidateAddress(definition);
        var parent = window;
        if (definition.Scope is { } scope)
        {
            if (scope.AnchorLocatorValue is not null)
                throw new NotSupportedException("A popup anchor alone cannot identify a state source.");
            parent = FindTarget(window, scope.LocatorValue, scope.LocatorKind, scope.FallbackToName);
            if (parent is null)
                return new(null, $"Scope '{scope.LocatorValue}' is missing.");
        }

        _ = budget.Remaining;
        if (definition.StateSource is not { } source)
        {
            var target = FindTarget(parent, definition.LocatorValue, definition.LocatorKind, definition.FallbackToName);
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
            if (row is null && gridColumn is not null && columnVisible?.Invoke(target, gridColumn) is bool value)
                return new(value);
            throw new NotSupportedException("No authoritative state is available. Register a state source with WithStateSource.");
        }

        if (definition.LocatorKind != UiLocatorKind.AutomationId)
            throw new NotSupportedException("Published state requires an AutomationId locator.");
        var host = find(parent, source.ScopeId, UiLocatorKind.AutomationId);
        if (host is null)
            return new(null, $"State scope '{source.ScopeId}' is missing.");
        var stamp = status(host);
        _ = budget.Remaining;
        // A registered publisher must advance its stamp for every change. Do not fetch
        // and deserialize the same grid on every poll. An old stamp can never pass the wait.
        if (stamp is not null && stamp == _unmatchedStamp)
            return new(null, "State still differs from the requested value; awaiting the next revision.");
        var publisher = find(host, source.StatusId, UiLocatorKind.AutomationId);
        if (publisher is null || string.IsNullOrEmpty(stamp) || status(publisher) is not { Length: > 0 } payload)
            return new(null, $"State publisher '{source.StatusId}' is unavailable in scope '{source.ScopeId}'.");
        _ = budget.Remaining;
        var snapshot = UiStateSnapshot.Parse(payload);
        if (snapshot.ScopeId != source.ScopeId || _owner is not null && _owner != snapshot.InstanceId)
            throw new InvalidOperationException($"Unexpected state owner for scope '{source.ScopeId}'.");
        if (snapshot.Stamp != stamp || snapshot.Revision < _revision)
            return new(null, $"Scope '{source.ScopeId}' has a stale state.");
        _owner = snapshot.InstanceId;
        _revision = snapshot.Revision;
        if (!snapshot.Ready)
            return new(null, $"Scope '{source.ScopeId}' has a pending state.");

        var id = definition.LocatorValue;
        var control = find(host, id, UiLocatorKind.AutomationId);
        _ = budget.Remaining;
        bool? nativeVisible = control is null ? null : visible(control);
        var nativeColumn = row is null && control is not null && gridColumn is not null && nativeVisible != false
            ? columnVisible?.Invoke(control, gridColumn) : null;
        if (status(host) != stamp)
            return new(null, "State changed during observation.");

        var published = FindFact(snapshot, id, null, null);
        if (published is not null && definition.ControlType != UiControlType.AutomationElement
            && (control is null || published.ControlType.HasValue) && published.ControlType != definition.ControlType)
            throw new InvalidOperationException($"Expected {definition.ControlType} at '{id}', found "
                + (published.ControlType?.ToString() ?? "no published control type") + ".");
        CheckConsistency(published, nativeVisible);
        if (column is null)
            return published is null ? new(null, "No visibility fact for this control.") : Observed(published);
        if (control is null || (published?.Value ?? nativeVisible) != true)
            return new(null, "The grid is unavailable or hidden.");

        var fact = FindFact(snapshot, id, column, row);
        if (fact is null || fact.Matches == 0)
            return new(null, "Column or row not present in the current state.");
        if (fact.Matches > 1)
            throw new InvalidOperationException("The selected cell's row is ambiguous in the current view.");
        if (row is null) CheckConsistency(fact, nativeColumn);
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

    private static void CheckConsistency(UiStateFact? fact, bool? native)
    {
        if (fact is not null && native is not null && fact.Value != native)
            throw new InvalidOperationException("The published state conflicts with the native UI state.");
    }

    private static UiStateFact? FindFact(UiStateSnapshot snapshot, string id, string? name, GridRowSelector? selector)
    {
        var key = selector is null ? null : GridRowSelectionSet.Key(selector);
        var matches = snapshot.Facts.Where(f => f.AutomationId == id && f.ColumnName == name
            && (f.Row is null ? key is null : key is not null && GridRowSelectionSet.Key(f.Row) == key)).Take(2).ToArray();
        if (matches.Length > 1)
            throw new InvalidOperationException("The state source contains duplicate facts for the requested address.");
        return matches.SingleOrDefault();
    }
}
