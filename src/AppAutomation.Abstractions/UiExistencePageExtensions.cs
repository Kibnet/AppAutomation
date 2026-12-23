using System.Linq.Expressions;
using System.Runtime.InteropServices;

namespace AppAutomation.Abstractions;

public static partial class UiPageExtensions
{
    /// <summary>
    /// Waits for appearance (true) or confirmed absence (false). A hidden or disabled
    /// control is still present. An unavailable search scope cannot prove absence.
    /// </summary>
    public static TSelf WaitUntilExists<TSelf, TControl>(this TSelf page,
        Expression<Func<TSelf, TControl>> selector, bool expected, int timeoutMs = 5000)
        where TSelf : UiPage
        where TControl : class
    {
        if (expected)
            return page.WaitUntilExists(selector, timeoutMs);

        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(selector);
        var started = DateTimeOffset.UtcNow;
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, nameof(WaitUntilExists));
        var request = new UiStateRequest(null, null, budget, expected) { IsExistence = true };
        var property = TryGetPropertyName(selector);
        UiControlDefinition? definition = null;
        var last = "unknown: not checked";
        Exception? transient = null;
        try
        {
            definition = StateDefinition(page.GetType(), selector, existence: true);
            if (definition is null)
            {
                var read = selector.Compile();
                definition = page.DescribeProperty(() => read(page), property!);
            }
            if (definition.PropertyName != property)
                throw new InvalidOperationException("The selected property does not match the locator definition.");

            bool Absent()
            {
                _ = budget.Remaining;
                try
                {
                    var probe = page.ResolverInternal.Resolve<UiStateProbe>(definition)
                        ?? throw new InvalidOperationException("Resolver returned no existence probe.");
                    var observation = probe(request);
                    if (observation.Value == false && request.ObservedDefinition is null)
                        throw new InvalidOperationException("The resolver did not verify the control address.");
                    transient = null;
                    last = observation.Value switch
                    {
                        true => "present",
                        false => "absent",
                        null => $"unknown: {observation.Reason}"
                    };
                    _ = budget.Remaining;
                    return observation.Value == false;
                }
                catch (Exception ex) when (ex.GetType().Name == "ElementNotAvailableException"
                    || ex is COMException com && TransientUiaLookupFailure.IsRetryable(com)
                    || ex is UiControlResolutionException { IsTransient: true })
                {
                    transient = ex;
                    last = $"unknown: {ex.GetType().Name}: {ex.Message}";
                    return false;
                }
            }

            if (!UiWait.TryUntil(Absent, static absent => absent,
                new UiWaitOptions { Timeout = budget.Remaining, PollInterval = TimeSpan.FromMilliseconds(100) }).Success)
                throw new TimeoutException("Control absence was not confirmed.", transient);
            return page;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (ex is not TimeoutException)
                last = $"unknown: {ex.GetType().Name}: {ex.Message}";
            var address = request.ObservedDefinition ?? definition;
            var scope = address?.Scope is { } parent ? $" in '{parent.LocatorValue}'" : "";
            throw CreateUiOperationException(page, selector, TimeSpan.FromMilliseconds(timeoutMs), started,
                $"WaitUntilExists: '{property}'{scope}.", "Exists=false", () => last,
                nameof(WaitUntilExists), ex, address);
        }
    }
}
