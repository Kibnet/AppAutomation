using System.Text.Json;

namespace AppAutomation.Abstractions;

/// <summary>The explicit order of one grid column.</summary>
public enum GridSortDirection
{
    Ascending = 1,
    Descending = 2
}

/// <summary>Completion state of the current first-page request.</summary>
public enum GridSortPageState
{
    Pending = 1,
    Ready = 2,
    Failed = 3
}

/// <summary>
/// One atomic publication on the grid's read-only status element. A request version identifies
/// the combination of sort, filter and search for which the first page is being replaced.
/// </summary>
/// <param name="SortVersion">Advance once per accepted sort change, including layout restoration.</param>
/// <param name="CriteriaVersion">Advance when a filter/search change is accepted, even before its query starts.</param>
/// <param name="RequestVersion">Advance when the current first page is invalidated, including a queued request.</param>
/// <param name="AppliedRequestVersion">The request whose first page is actually displayed, if any.</param>
/// <param name="PageState">Ready only after that first page is applied, including an empty result.</param>
/// <param name="ColumnKey">The accepted logical column key; null means no explicit sort.</param>
/// <param name="Direction">The accepted direction; null only when there is no explicit sort.</param>
/// <param name="ActivatedColumnKey">
/// The logical header that caused this sort version, or null for restoration and other non-header changes.
/// Keep it with the sort version across loads, not just while dispatching the header event.
/// </param>
public sealed record GridSortStatus(
    long SortVersion,
    long CriteriaVersion,
    long RequestVersion,
    long? AppliedRequestVersion,
    GridSortPageState PageState,
    string? ColumnKey = null,
    GridSortDirection? Direction = null,
    string? ActivatedColumnKey = null)
{
    private const string Prefix = "AppAutomation.GridSort/1:";

    /// <summary>Encodes the state for AutomationProperties.ItemStatus on the status element.</summary>
    public string ToAutomationValue()
    {
        Validate();
        return Prefix + JsonSerializer.Serialize(this);
    }

    internal static GridSortStatus Parse(string? value, string statusId)
    {
        if (value?.StartsWith(Prefix, StringComparison.Ordinal) != true)
            throw new NotSupportedException($"Grid sort status '{statusId}' does not publish {Prefix} metadata.");
        try
        {
            using var document = JsonDocument.Parse(value[Prefix.Length..]);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty(nameof(SortVersion), out _)
                || !root.TryGetProperty(nameof(CriteriaVersion), out _)
                || !root.TryGetProperty(nameof(RequestVersion), out _)
                || !root.TryGetProperty(nameof(AppliedRequestVersion), out _)
                || !root.TryGetProperty(nameof(ColumnKey), out _)
                || !root.TryGetProperty(nameof(Direction), out _)
                || !root.TryGetProperty(nameof(ActivatedColumnKey), out _))
                throw new JsonException("The sort status is incomplete.");
            var status = root.Deserialize<GridSortStatus>() ?? throw new JsonException("The sort status is empty.");
            status.Validate();
            return status;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidOperationException($"Grid sort status '{statusId}' is invalid: {error.Message}", error);
        }
    }

    private void Validate()
    {
        if (SortVersion < 0 || CriteriaVersion < 0 || RequestVersion < 0
            || AppliedRequestVersion is < 0 || AppliedRequestVersion > RequestVersion
            || !Enum.IsDefined(PageState)
            || PageState == GridSortPageState.Ready && AppliedRequestVersion != RequestVersion
            || (ColumnKey is null) != (Direction is null)
            || Direction is { } direction && !Enum.IsDefined(direction)
            || !IsKey(ColumnKey) || !IsKey(ActivatedColumnKey))
            throw new ArgumentException("Expected a complete, consistent grid sort and first-page status.");

        static bool IsKey(string? key) => key is null
            || !string.IsNullOrWhiteSpace(key) && string.Equals(key, key.Trim(), StringComparison.Ordinal);
    }

    internal string Describe() =>
        $"{ColumnKey ?? "<none>"} {Direction}; sort={SortVersion}; criteria={CriteriaVersion}; "
        + $"request={RequestVersion}; applied={AppliedRequestVersion}; page={PageState}";
}

/// <summary>The common scope, status publisher and sortable columns of an opt-in grid.</summary>
public sealed class GridSortParts
{
    internal GridSortParts(string scopeId, string statusId, IReadOnlyList<string> sortableColumnKeys)
    {
        ScopeAutomationId = scopeId;
        StatusAutomationId = statusId;
        ColumnKeys = sortableColumnKeys;
    }

    /// <summary>AutomationId of a visual ancestor that contains the grid and the status element.</summary>
    public string ScopeAutomationId { get; }

    /// <summary>AutomationId of the status element inside that scope, distinct from the grid root.</summary>
    public string StatusAutomationId { get; }

    /// <summary>Logical keys that are sortable via an ordinary header click.</summary>
    public IReadOnlyList<string> ColumnKeys { get; }
}
