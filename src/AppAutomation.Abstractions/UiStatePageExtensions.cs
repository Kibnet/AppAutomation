using System.Linq.Expressions;
using System.Reflection;

namespace AppAutomation.Abstractions;

public static partial class UiPageExtensions
{
    /// <summary>Reads logical visibility, independent of scrolling. Missing elements do not mean false.</summary>
    public static bool ReadIsVisible<TSelf>(this TSelf page, Expression<Func<TSelf, IUiControl>> selector)
        where TSelf : UiPage =>
        ObserveState(page, selector, null, null, 5000, nameof(ReadIsVisible));

    /// <summary>Waits for an explicit visibility state without interacting with the target.</summary>
    public static TSelf WaitUntilIsVisible<TSelf>(this TSelf page, Expression<Func<TSelf, IUiControl>> selector,
        bool expected, int timeoutMs = 5000) where TSelf : UiPage
    {
        ObserveState(page, selector, null, expected, timeoutMs, nameof(WaitUntilIsVisible));
        return page;
    }

    /// <summary>Reads the visibility of the logical column, not its header's viewport position.</summary>
    public static bool ReadIsVisible<TSelf>(this TSelf page, Expression<Func<TSelf, IGridControl>> selector,
        string columnName) where TSelf : UiPage =>
        ObserveState(page, selector, RequireColumn(columnName), null, 5000, nameof(ReadIsVisible));

    /// <summary>Waits for a known column in a loaded grid to become visible or hidden.</summary>
    public static TSelf WaitUntilIsVisible<TSelf>(this TSelf page, Expression<Func<TSelf, IGridControl>> selector,
        string columnName, bool expected, int timeoutMs = 5000) where TSelf : UiPage
    {
        ObserveState(page, selector, RequireColumn(columnName), expected, timeoutMs, nameof(WaitUntilIsVisible));
        return page;
    }

    private static string RequireColumn(string columnName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(columnName);
        return columnName.Trim();
    }

    private static bool ObserveState<TSelf, TControl>(TSelf page, Expression<Func<TSelf, TControl>> selector,
        string? column, bool? expected, int timeoutMs, string operation)
        where TSelf : UiPage
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(selector);
        var started = DateTimeOffset.UtcNow;
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, operation);
        var request = new UiStateRequest(column, budget, expected);
        var property = TryGetPropertyName(selector);
        var address = property + (column is null ? "" : "." + column);
        var last = new UiStateObservation(null, "No observation.");
        try
        {
            var definition = StateDefinition(page.GetType(), selector);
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

    private static UiControlDefinition StateDefinition(Type pageType, LambdaExpression selector)
    {
        // Calling the getter would require the visible peer that a negative check is looking for.
        var body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } cast
            ? cast.Operand : selector.Body;
        if (body is not MemberExpression { Member: PropertyInfo property } member
            || member.Expression != selector.Parameters[0])
            throw new ArgumentException("Select a property of the current page.", nameof(selector));

        for (var type = pageType; type is not null && type != typeof(UiPage); type = type.BaseType)
        {
            if (TryGetControlDefinition(type, property.Name) is { } definition)
                return definition;
            var attributes = type.GetCustomAttributes<UiControlAttribute>(inherit: false)
                .Where(a => a.PropertyName == property.Name).ToArray();
            if (attributes.Length > 1)
                throw new InvalidOperationException($"Ambiguous UI definition for '{property.Name}'.");
            if (attributes is [var a])
                return new(a.PropertyName, a.ControlType, a.LocatorValue, a.LocatorKind, a.FallbackToName);
        }
        throw new NotSupportedException($"Register the UI locator for '{property.Name}' with UiControlAttribute.");
    }
}
