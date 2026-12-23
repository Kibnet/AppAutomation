using System.Linq.Expressions;
using System.Reflection;

namespace AppAutomation.Abstractions;

public static partial class UiPageExtensions
{
    /// <summary>Reads logical visibility, independent of scrolling. Missing elements do not mean false.</summary>
    public static bool ReadIsVisible<TSelf>(this TSelf page, Expression<Func<TSelf, IUiControl>> selector)
        where TSelf : UiPage =>
        ObserveState(page, selector, null, null, null, 5000, nameof(ReadIsVisible));

    /// <summary>Waits for an explicit visibility state without interacting with the target.</summary>
    public static TSelf WaitUntilIsVisible<TSelf>(this TSelf page, Expression<Func<TSelf, IUiControl>> selector,
        bool expected, int timeoutMs = 5000) where TSelf : UiPage
    {
        ObserveState(page, selector, null, null, expected, timeoutMs, nameof(WaitUntilIsVisible));
        return page;
    }

    /// <summary>Reads the visibility of the logical column, not its header's viewport position.</summary>
    public static bool ReadIsVisible<TSelf>(this TSelf page, Expression<Func<TSelf, IGridControl>> selector,
        string columnName) where TSelf : UiPage =>
        ObserveState(page, selector, RequireColumn(columnName), null, null, 5000, nameof(ReadIsVisible));

    /// <summary>Waits for a known column in a loaded grid to become visible or hidden.</summary>
    public static TSelf WaitUntilIsVisible<TSelf>(this TSelf page, Expression<Func<TSelf, IGridControl>> selector,
        string columnName, bool expected, int timeoutMs = 5000) where TSelf : UiPage
    {
        ObserveState(page, selector, RequireColumn(columnName), null, expected, timeoutMs, nameof(WaitUntilIsVisible));
        return page;
    }

    /// <summary>Reads the effective editing rule for one uniquely addressed cell, without opening its editor.</summary>
    public static bool ReadIsReadOnly<TSelf>(this TSelf page, Expression<Func<TSelf, IGridControl>> selector,
        GridRowSelector row, string columnName) where TSelf : UiPage =>
        ObserveState(page, selector, RequireColumn(columnName), row ?? throw new ArgumentNullException(nameof(row)),
            null, 5000, nameof(ReadIsReadOnly));

    /// <summary>Waits for an explicit editing rule for one cell. Disabled is not synonymous with read-only.</summary>
    public static TSelf WaitUntilIsReadOnly<TSelf>(this TSelf page, Expression<Func<TSelf, IGridControl>> selector,
        GridRowSelector row, string columnName, bool expected, int timeoutMs = 5000) where TSelf : UiPage
    {
        ObserveState(page, selector, RequireColumn(columnName), row ?? throw new ArgumentNullException(nameof(row)),
            expected, timeoutMs, nameof(WaitUntilIsReadOnly));
        return page;
    }

    private static string RequireColumn(string columnName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(columnName);
        return columnName.Trim();
    }

    private static bool ObserveState<TSelf, TControl>(TSelf page, Expression<Func<TSelf, TControl>> selector,
        string? column, GridRowSelector? row, bool? expected, int timeoutMs, string operation)
        where TSelf : UiPage
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(selector);
        var started = DateTimeOffset.UtcNow;
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, operation);
        var request = new UiStateRequest(column, row, budget, expected);
        var property = TryGetPropertyName(selector);
        var address = property + (column is null ? "" : "." + column)
            + (row is null ? "" : $" (key: {string.Join(", ", row.Conditions.Select(c => c.ColumnName))})");
        var last = new UiStateObservation(null, "No observation.");
        try
        {
            var definition = StateDefinition(page.GetType(), selector)
                ?? throw new NotSupportedException($"Register the UI locator for '{property}' with UiControlAttribute.");
            UiStateObservation Read()
            {
                _ = budget.Remaining;
                try
                {
                    last = page.ResolverInternal.Resolve<UiStateProbe>(definition)(request);
                }
                catch (Exception ex) when (ex.GetType().Name == "ElementNotAvailableException"
                    || ex is System.Runtime.InteropServices.COMException com && TransientUiaLookupFailure.IsRetryable(com))
                {
                    last = new(null, "The UI element changed during observation.");
                }
                _ = budget.Remaining;
                return last;
            }

            if (expected is null)
                return Read().Value ?? throw new InvalidOperationException(last.Reason);

            var result = UiWait.TryUntil(Read, state => state.Value == expected,
                new UiWaitOptions { Timeout = budget.Remaining });
            if (!result.Success)
                throw new TimeoutException("The requested state was not confirmed.");
            return expected.Value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not UiOperationException)
        {
            throw CreateUiOperationException(page, selector, TimeSpan.FromMilliseconds(timeoutMs), started,
                $"{operation} could not observe '{address}': {ex.Message}", expected?.ToString(),
                () => last.Value?.ToString() ?? last.Reason, operation, ex);
        }
    }

    private static UiControlDefinition? StateDefinition(Type pageType, LambdaExpression selector, bool existence = false)
    {
        // Calling the getter would require the visible peer that a negative check is looking for.
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } cast
            ? cast.Operand : selector.Body;
        if (body is not MemberExpression { Member: PropertyInfo property } member
            || member.Expression != selector.Parameters[0])
            throw new ArgumentException("Select a property of the current page.", nameof(selector));

        const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var getter = property.GetMethod!.GetBaseDefinition();
        for (var type = pageType; type is not null && type != typeof(UiPage); type = type.BaseType)
        {
            // Overrides share a getter slot; a new property with the same name has its own locator.
            var actual = type.GetProperty(property.Name, declared);
            if (actual?.GetMethod?.GetBaseDefinition() != getter)
                continue;

            UiControlDefinition Bind(UiControlDefinition value) =>
                existence ? value with { ExistenceTargetType = actual.PropertyType } : value;
            if (TryGetControlDefinition(type, property.Name) is { } definition)
                return Bind(definition);
            var attributes = type.GetCustomAttributes<UiControlAttribute>(inherit: false)
                .Where(a => a.PropertyName == property.Name).ToArray();
            if (attributes.Length > 1)
                throw new InvalidOperationException($"Ambiguous UI definition for '{property.Name}'.");
            if (attributes is [var a])
                return Bind(new(a.PropertyName, a.ControlType, a.LocatorValue, a.LocatorKind, a.FallbackToName));
            // A manual override can resolve a different control than the generated base property.
            if (existence) return null;
        }
        return null;
    }
}
