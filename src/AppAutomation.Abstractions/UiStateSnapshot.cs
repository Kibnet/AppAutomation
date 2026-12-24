using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppAutomation.Abstractions;

/// <summary>
/// A logical state exposed by the UI, independent of realization and viewport position.
/// Use automation IDs, logical column keys and only technical row identities.
/// </summary>
public sealed record UiStateFact(
    string AutomationId,
    [property: JsonRequired] bool Value,
    string? ColumnName = null,
    GridRowCondition[]? Row = null,
    int? Matches = null)
{
    /// <summary>Type of the actual root, required for typed targets with no native peer.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UiControlType? ControlType { get; init; }

    /// <summary>Explicit absence, never inferred from visibility or an omitted fact.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsAbsent { get; init; }

    /// <summary>Confirms that no instance of the addressed control remains in the current scope.</summary>
    public static UiStateFact Absent(string automationId, UiControlType controlType) =>
        new(automationId, false) { ControlType = controlType, IsAbsent = true };

    /// <summary>Effective visibility of the control itself, including its parents.</summary>
    public static UiStateFact Visible(string automationId, bool visible) => new(automationId, visible);

    /// <summary>Publishes the root type as well as visibility when the peer can disappear.</summary>
    public static UiStateFact Visible(string automationId, bool visible, UiControlType controlType) =>
        new(automationId, visible) { ControlType = controlType };

    /// <summary>Visibility in the current schema, including columns outside the viewport.</summary>
    public static UiStateFact Column(string gridAutomationId, string columnName, bool visible) =>
        new(gridAutomationId, visible, columnName);

    /// <summary>
    /// The effective read-only state of one cell. Count matches in the complete current view,
    /// not just among the rows that publish a fact or have a realized container.
    /// </summary>
    public static UiStateFact Cell(string gridAutomationId, GridRowSelector row, string columnName, bool readOnly, int matches) =>
        new(gridAutomationId, readOnly, columnName, row.Conditions.ToArray(), matches);
}

/// <summary>
/// Optional state publication for controls whose logical state is not observable natively.
/// Publish Stamp on the common ancestor and ToAutomationValue() on a dedicated status element.
/// Use a new instance ID on replacement and advance the revision on every view or state change.
/// </summary>
public sealed record UiStateSnapshot(
    string ScopeId,
    string InstanceId,
    [property: JsonRequired] long Revision,
    [property: JsonRequired] bool Ready,
    UiStateFact[] Facts)
{
    private const string Prefix = "AppAutomation.State/1:";
    private const string ElementPrefix = "AppAutomation.ElementState/1:";

    /// <summary>Identifies the current owner and revision in the scope's ItemStatus.</summary>
    [JsonIgnore]
    public string Stamp => Prefix + JsonSerializer.Serialize(new { ScopeId, InstanceId, Revision });

    /// <summary>Encodes this snapshot for the dedicated status element's ItemStatus.</summary>
    public string ToAutomationValue()
    {
        Validate();
        return Prefix + JsonSerializer.Serialize(this);
    }

    // Element publications never put the original key values on the automation tree.
    // The full canonical key includes all column names and is independent of their order.
    internal static GridRowCondition[] ElementKey(IEnumerable<GridRowCondition> row)
    {
        var parts = row.ToArray();
        if (parts.Length == 0 || parts.Any(part => string.IsNullOrWhiteSpace(part.Value)))
            throw new InvalidOperationException("The state source requires a complete technical row key.");
        var key = Encoding.UTF8.GetBytes(GridRowSelectionSet.Key(parts));
        return [new("SHA256", Convert.ToHexString(SHA256.HashData(key)))];
    }

    internal string ToElementValue()
    {
        Validate();
        var addresses = Facts.Select(f => f.Row is null ? f : f with { Row = ElementKey(f.Row) }).ToArray();
        return ElementPrefix + JsonSerializer.Serialize(this with { Facts = addresses });
    }

    private void Validate()
    {
        if (string.IsNullOrWhiteSpace(ScopeId) || string.IsNullOrWhiteSpace(InstanceId) || Revision < 0 || Facts is null)
            throw new InvalidOperationException("The state source must identify its scope, owner and current revision.");

        foreach (var fact in Facts)
        {
            if (fact is null || string.IsNullOrWhiteSpace(fact.AutomationId)
                || fact.IsAbsent && (fact.Value || fact.ControlType is null)
                || fact.ControlType is { } type && (fact.ColumnName is not null || !Enum.IsDefined(type))
                || fact.ColumnName is not null && string.IsNullOrWhiteSpace(fact.ColumnName)
                || fact.Row is null && fact.Matches is not null
                || fact.Row is { } parts && (fact.ColumnName is null || parts.Length == 0
                    || fact.Matches is null or < 0
                    || parts.Any(p => p is null || string.IsNullOrWhiteSpace(p.ColumnName) || p.Value is null)
                    || parts.Select(p => p.ColumnName).Distinct(StringComparer.Ordinal).Count() != parts.Length))
                throw new InvalidOperationException("Invalid control, column or cell address in the UI state source.");
        }
    }

    internal static UiStateSnapshot Parse(string payload, bool element = false)
    {
        var prefix = element ? ElementPrefix : Prefix;
        if (!payload.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Unsupported UI state publication format.");
        try
        {
            var snapshot = JsonSerializer.Deserialize<UiStateSnapshot>(payload.AsSpan(prefix.Length))
                ?? throw new InvalidOperationException("Empty UI state snapshot.");
            snapshot.Validate();
            if (element && snapshot.Facts.Any(f => f.Row is not null
                && f.Row is not [{ ColumnName: "SHA256", Value.Length: 64 }]))
                throw new InvalidOperationException("Invalid cell key in the element state source.");
            return snapshot;
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("Invalid UI state snapshot. Check required properties and value types.");
        }
    }
}
