using System.Linq.Expressions;

namespace AppAutomation.Abstractions;

internal interface IGridExactSortControl
{
    void EnsureSort(string columnKey, GridSortDirection direction, UiOperationTimeoutBudget budget);
}

internal interface IGridSortRuntime
{
    void EnsureSort(GridSortParts parts, GridSortTarget target, GridSortDirection direction, UiOperationTimeoutBudget budget);
}

internal sealed record GridSortTarget(
    string Key, GridHeaderSelector Address, GridRowAutomationProperty? AddressProperty);

internal static class GridSortOperation
{
    public static void Ensure(string columnKey, GridSortDirection direction, UiOperationTimeoutBudget budget,
        Func<GridSortStatus> read, Action<GridSortStatus> click)
    {
        GridSortStatus Read()
        {
            _ = budget.Remaining;
            var status = read();
            _ = budget.Remaining;
            return status;
        }

        var current = Read();
        ThrowIfFailed(current);
        if (current.PageState != GridSortPageState.Ready)
            current = Wait(current, static status => status.PageState == GridSortPageState.Ready, "current page");

        var visited = new HashSet<(string? Key, GridSortDirection? Direction)>();
        while (current.ColumnKey != columnKey || current.Direction != direction)
        {
            if (!visited.Add((current.ColumnKey, current.Direction)))
                throw new InvalidOperationException($"Clicking the header '{columnKey}' revisited a sort state: {current.Describe()}.");

            var before = current;
            _ = budget.Remaining;
            click(before);
            current = Wait(before, status => IsConfirmedTransition(before, status, columnKey), "header click and its first page");
        }

        GridSortStatus Wait(GridSortStatus last, Predicate<GridSortStatus> ready, string phase)
        {
            try
            {
                return UiWait.Until(() =>
                {
                    var status = Read();
                    // Startup can advance the query before the first page settles.
                    // IsConfirmedTransition still requires the settled pre-click criteria.
                    if (status.CriteriaVersion < last.CriteriaVersion || status.RequestVersion < last.RequestVersion
                        || status.SortVersion < last.SortVersion)
                        throw new InvalidOperationException($"The grid query changed during sorting. Last observed: {status.Describe()}.");
                    if (status.SortVersion == last.SortVersion && (status.ColumnKey != last.ColumnKey
                        || status.Direction != last.Direction || status.ActivatedColumnKey != last.ActivatedColumnKey))
                        throw new InvalidOperationException($"The grid changed a published sort version: {status.Describe()}.");
                    last = status;
                    ThrowIfFailed(status);
                    return status;
                }, ready, new UiWaitOptions { Timeout = budget.Remaining, PollInterval = TimeSpan.FromMilliseconds(30) });
            }
            catch (TimeoutException error)
            {
                throw new TimeoutException($"Grid sorting did not confirm {phase}. Last observed: {last.Describe()}.", error);
            }
        }
    }

    public static bool IsConfirmedTransition(GridSortStatus before, GridSortStatus current, string columnKey)
    {
        ThrowIfFailed(current);
        if (current.CriteriaVersion != before.CriteriaVersion
            || current.RequestVersion < before.RequestVersion
            || current.SortVersion < before.SortVersion)
            throw new InvalidOperationException($"The grid query changed while sorting '{columnKey}': {current.Describe()}.");
        if (current.SortVersion == before.SortVersion)
        {
            if (current.ColumnKey != before.ColumnKey || current.Direction != before.Direction)
                throw new InvalidOperationException($"The grid changed sort without acknowledging a header action: {current.Describe()}.");
            return false;
        }
        if (current.SortVersion - before.SortVersion != 1 || current.ActivatedColumnKey != columnKey
            || current.ColumnKey != columnKey && !(current.ColumnKey is null && before.ColumnKey == columnKey)
            || current.RequestVersion <= before.RequestVersion)
            throw new InvalidOperationException($"The grid did not acknowledge precisely one click on '{columnKey}': {current.Describe()}.");
        return current.PageState == GridSortPageState.Ready;
    }

    public static void RequireUnchanged(GridSortStatus expected, GridSortStatus observed)
    {
        if (observed != expected)
            throw new InvalidOperationException($"The grid query changed before input. Expected {expected.Describe()}; observed {observed.Describe()}.");
    }

    private static void ThrowIfFailed(GridSortStatus status)
    {
        if (status.PageState == GridSortPageState.Failed)
            throw new InvalidOperationException($"The grid first page failed to load: {status.Describe()}.");
    }
}

public static partial class UiPageExtensions
{
    /// <summary>Applies one column's exact sort using its header and waits for the resulting current page.</summary>
    public static TSelf SortGridByColumn<TSelf>(
        this TSelf page, Expression<Func<TSelf, IGridControl>> selector, string columnKey,
        GridSortDirection direction, int timeoutMs = 5000)
        where TSelf : UiPage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(columnKey);
        if (!Enum.IsDefined(direction)) throw new ArgumentOutOfRangeException(nameof(direction));
        var startedAtUtc = DateTimeOffset.UtcNow;
        var budget = UiOperationTimeoutBudget.Start(timeoutMs, "exact grid sorting");
        try
        {
            if (Resolve(selector, page) is not IGridExactSortControl sort)
                throw new NotSupportedException("The grid has no exact sort capability. Register its sorting metadata.");
            sort.EnsureSort(columnKey.Trim(), direction, budget);
            return page;
        }
        catch (Exception error) when (error is not UiOperationException and not OperationCanceledException)
        {
            throw CreateUiOperationException(page, selector, TimeSpan.FromMilliseconds(timeoutMs), startedAtUtc,
                $"Could not sort grid column '{columnKey}' {direction}: {error.Message}",
                expectedValue: $"{columnKey} {direction}", lastObservedValueFactory: null, nameof(SortGridByColumn), error);
        }
    }
}
