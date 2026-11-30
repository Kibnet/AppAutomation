namespace AppAutomation.Abstractions;

/// <summary>
/// Describes a provider-neutral grid once for Recorder and runtime adapters.
/// </summary>
public sealed record GridAutomationDefinition
{
    private GridAutomationDefinition(
        string pagePropertyName,
        string captureLocatorValue,
        string runtimeLocatorValue,
        UiLocatorKind locatorKind)
    {
        PagePropertyName = NormalizeRequired(pagePropertyName, nameof(pagePropertyName));
        CaptureLocatorValue = NormalizeRequired(captureLocatorValue, nameof(captureLocatorValue));
        RuntimeLocatorValue = NormalizeRequired(runtimeLocatorValue, nameof(runtimeLocatorValue));
        CaptureLocatorKind = locatorKind;
        RuntimeLocatorKind = locatorKind;
    }

    /// <summary>Gets the generated Page property name for the logical grid.</summary>
    public string PagePropertyName { get; private init; }

    /// <summary>Gets the locator of the visible grid used while recording.</summary>
    public string CaptureLocatorValue { get; private init; }

    /// <summary>Gets the locator resolved by Headless and FlaUI during playback.</summary>
    public string RuntimeLocatorValue { get; private init; }

    /// <summary>Gets the capture locator strategy.</summary>
    public UiLocatorKind CaptureLocatorKind { get; private init; }

    /// <summary>Gets the runtime locator strategy.</summary>
    public UiLocatorKind RuntimeLocatorKind { get; private init; }

    /// <summary>Gets whether the runtime locator may fall back to Name.</summary>
    public bool RuntimeFallbackToName { get; private init; }

    /// <summary>Gets the configured logical columns. Empty means native provider metadata is required.</summary>
    public IReadOnlyList<GridColumnDefinition> Columns { get; private init; } = Array.Empty<GridColumnDefinition>();

    /// <summary>Gets the ordered logical columns that identify one row.</summary>
    public IReadOnlyList<string> RowIdentityColumns { get; private init; } = Array.Empty<string>();

    /// <summary>Gets the structural DataContext paths used by non-native cell presenters.</summary>
    public GridCellContextDefinition CellContext { get; private init; } = GridCellContextDefinition.Default;

    /// <summary>Gets the public structural metadata of real grid headers.</summary>
    public GridHeaderContextDefinition HeaderContext { get; private init; } = new();

    /// <summary>Optional exact sorting contract. Legacy sort actions do not require it.</summary>
    public GridSortParts? Sorting { get; private init; }

    /// <summary>Enables exact sorting using real column headers and one scoped ItemStatus publisher.</summary>
    public GridAutomationDefinition WithSorting(
        string scopeAutomationId, string statusAutomationId, params string[] sortableColumnKeys)
    {
        var scope = NormalizeRequired(scopeAutomationId, nameof(scopeAutomationId));
        var status = NormalizeRequired(statusAutomationId, nameof(statusAutomationId));
        if (scope == status
            || (CaptureLocatorKind == UiLocatorKind.AutomationId && status == CaptureLocatorValue)
            || (RuntimeLocatorKind == UiLocatorKind.AutomationId && status == RuntimeLocatorValue))
            throw new ArgumentException("The sort status must be separate from the grid and its scope.", nameof(statusAutomationId));
        ArgumentNullException.ThrowIfNull(sortableColumnKeys);
        var keys = NormalizeDistinct(sortableColumnKeys, nameof(sortableColumnKeys));
        ValidateSortColumns(keys, Columns, nameof(sortableColumnKeys));
        return this with { Sorting = new GridSortParts(scope, status, keys) };
    }

    internal GridSortTarget ResolveSortTarget(string columnKey)
    {
        if (Sorting is not { } sort)
            throw new NotSupportedException($"Grid '{PagePropertyName}' does not declare exact sorting.");
        if (!sort.ColumnKeys.Contains(columnKey, StringComparer.Ordinal) || FindColumn(columnKey) is not { } column)
            throw new InvalidOperationException($"Grid '{PagePropertyName}' does not declare '{columnKey}' as a sortable column.");
        return new GridSortTarget(column.LogicalName, GridHeaderSelector.Column(column.SourceFieldName),
            HeaderContext.RuntimeAddressProperty);
    }

    private static void ValidateSortColumns(IReadOnlyList<string> keys, IReadOnlyList<GridColumnDefinition> columns, string paramName)
    {
        if (keys.Count == 0 || keys.Any(key => !columns.Any(column => column.LogicalName == key && !column.IsObjectKey)))
            throw new ArgumentException("Declare at least one sortable column by its configured logical key.", paramName);
    }

    public GridAutomationDefinition WithHeaderContext(GridHeaderContextDefinition context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(context.GroupFieldPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(context.GroupValuePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(context.GroupTextPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(context.GroupLevelPath);
        if (context.RuntimeAddressProperty is { } property && !Enum.IsDefined(property))
            throw new ArgumentException("The header UIA property is not supported.", nameof(context));
        if (context.RuntimeAddressProperty == GridRowAutomationProperty.Name)
            throw new ArgumentException("The header Name is reserved for displayed text; publish its address in a metadata property.", nameof(context));
        return this with { HeaderContext = context };
    }

    /// <summary>Creates a definition whose locators are AutomationIds.</summary>
    public static GridAutomationDefinition ByAutomationIds(
        string pagePropertyName,
        string captureAutomationId,
        string runtimeAutomationId)
    {
        return new GridAutomationDefinition(
            pagePropertyName,
            captureAutomationId,
            runtimeAutomationId,
            UiLocatorKind.AutomationId);
    }

    /// <summary>Creates a definition with independently selectable capture and runtime locator strategies.</summary>
    public static GridAutomationDefinition ByLocators(
        string pagePropertyName,
        string captureLocatorValue,
        UiLocatorKind captureLocatorKind,
        string runtimeLocatorValue,
        UiLocatorKind runtimeLocatorKind,
        bool runtimeFallbackToName = false)
    {
        return new GridAutomationDefinition(
            pagePropertyName,
            captureLocatorValue,
            runtimeLocatorValue,
            captureLocatorKind)
        {
            RuntimeLocatorKind = runtimeLocatorKind,
            RuntimeFallbackToName = runtimeFallbackToName
        };
    }

    /// <summary>Returns a definition with validated logical columns.</summary>
    public GridAutomationDefinition WithColumns(params GridColumnDefinition[] columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var validated = ValidateColumns(columns);
        if (Sorting is { } sort)
            ValidateSortColumns(sort.ColumnKeys, validated, nameof(columns));
        if (RowIdentityColumns.Count > 0)
        {
            var knownColumns = validated
                .Select(static column => column.LogicalName)
                .ToHashSet(StringComparer.Ordinal);
            var missing = RowIdentityColumns.Where(identity => !knownColumns.Contains(identity)).ToArray();
            if (missing.Length > 0)
            {
                throw new ArgumentException(
                    $"Grid row identity columns are not configured: {string.Join(", ", missing)}.",
                    nameof(columns));
            }
        }

        if (RowIdentityColumns.Count > 0)
        {
            ValidateRowIdentitySources(validated, RowIdentityColumns, nameof(columns));
        }

        return this with { Columns = validated };
    }

    /// <summary>Returns a definition with an ordered single or composite row identity.</summary>
    public GridAutomationDefinition IdentifyRowsBy(params string[] logicalColumnNames)
    {
        ArgumentNullException.ThrowIfNull(logicalColumnNames);
        if (logicalColumnNames.Length == 0)
        {
            throw new ArgumentException("At least one grid row identity column is required.", nameof(logicalColumnNames));
        }

        var identities = NormalizeDistinct(logicalColumnNames, nameof(logicalColumnNames));
        if (Columns.Count > 0)
        {
            var knownColumns = Columns.Select(static column => column.LogicalName).ToHashSet(StringComparer.Ordinal);
            var missing = identities.Where(identity => !knownColumns.Contains(identity)).ToArray();
            if (missing.Length > 0)
            {
                throw new ArgumentException(
                    $"Grid row identity columns are not configured: {string.Join(", ", missing)}.",
                    nameof(logicalColumnNames));
            }
        }

        ValidateRowIdentitySources(Columns, identities, nameof(logicalColumnNames));

        return this with { RowIdentityColumns = identities };
    }

    /// <summary>Returns a definition with provider-specific structural paths and no provider dependency.</summary>
    public GridAutomationDefinition WithCellContext(GridCellContextDefinition context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return this with { CellContext = context };
    }

    /// <summary>Finds a configured column by its logical generated-code name.</summary>
    public GridColumnDefinition? FindColumn(string logicalName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalName);
        return Columns.FirstOrDefault(column =>
            string.Equals(column.LogicalName, logicalName.Trim(), StringComparison.Ordinal));
    }

    /// <summary>Finds a configured column by the provider's source FieldName.</summary>
    public GridColumnDefinition? FindColumnBySourceField(string sourceFieldName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFieldName);
        return Columns.FirstOrDefault(column =>
            string.Equals(column.SourceFieldName, sourceFieldName.Trim(), StringComparison.Ordinal));
    }

    private static IReadOnlyList<GridColumnDefinition> ValidateColumns(
        IReadOnlyList<GridColumnDefinition> columns)
    {
        if (columns.Count == 0)
        {
            throw new ArgumentException("At least one grid column is required.", nameof(columns));
        }

        if (columns.Any(static column => column is null))
        {
            throw new ArgumentException("Grid columns cannot contain null entries.", nameof(columns));
        }

        var logicalDuplicates = columns
            .GroupBy(static column => column.LogicalName, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1);
        if (logicalDuplicates is not null)
        {
            throw new ArgumentException(
                $"Grid logical column '{logicalDuplicates.Key}' is duplicated.",
                nameof(columns));
        }

        var sourceDuplicates = columns
            .GroupBy(static column => column.SourceFieldName, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1);
        if (sourceDuplicates is not null)
        {
            throw new ArgumentException(
                $"Grid source field '{sourceDuplicates.Key}' is mapped more than once.",
                nameof(columns));
        }

        var runtimeDuplicates = columns
            .Where(static column => column.RuntimeColumnName is not null)
            .GroupBy(static column => column.RuntimeColumnName!, StringComparer.Ordinal)
            .FirstOrDefault(static group => group.Count() > 1);
        if (runtimeDuplicates is not null)
        {
            throw new ArgumentException(
                $"Grid runtime column '{runtimeDuplicates.Key}' is mapped more than once.",
                nameof(columns));
        }

        var allNameCollision = columns
            .SelectMany((column, columnIndex) => GetConfiguredNames(column)
                .Select(name => (column, columnIndex, name)))
            .GroupBy(static candidate => candidate.name, StringComparer.Ordinal)
            .Select(group => new
            {
                Name = group.Key,
                Columns = group
                    .GroupBy(static candidate => candidate.columnIndex)
                    .Select(static entries => entries.First().column)
                    .ToArray()
            })
            .FirstOrDefault(static collision => collision.Columns.Length > 1);
        if (allNameCollision is not null)
        {
            throw new ArgumentException(
                $"Grid name '{allNameCollision.Name}' belongs to multiple columns: "
                + string.Join(", ", allNameCollision.Columns.Select(static column => column.LogicalName))
                + ". Logical, source, and runtime column names must not cross-collide.",
                nameof(columns));
        }

        return Array.AsReadOnly(columns.ToArray());
    }

    private static IEnumerable<string> GetConfiguredNames(GridColumnDefinition column)
    {
        yield return column.LogicalName;
        yield return column.SourceFieldName;
        if (column.RuntimeColumnName is not null)
        {
            yield return column.RuntimeColumnName;
        }
    }

    private static IReadOnlyList<string> NormalizeDistinct(IEnumerable<string> values, string parameterName)
    {
        var normalized = values
            .Select(value => NormalizeRequired(value, parameterName))
            .ToArray();
        if (normalized.Distinct(StringComparer.Ordinal).Count() != normalized.Length)
        {
            throw new ArgumentException("Grid names must be distinct.", parameterName);
        }

        return Array.AsReadOnly(normalized);
    }

    private static void ValidateRowIdentitySources(
        IReadOnlyList<GridColumnDefinition> columns,
        IReadOnlyList<string> identities,
        string parameterName)
    {
        var invalid = columns.FirstOrDefault(column =>
            column.RowIdentityAutomationProperty is not null
            && !identities.Contains(column.LogicalName, StringComparer.Ordinal));
        if (invalid is not null)
        {
            throw new ArgumentException(
                $"Grid column '{invalid.LogicalName}' reads a row automation property but is not part of the stable row identity.",
                parameterName);
        }
    }

    internal static string NormalizeRequired(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        return value.Trim();
    }
}
