using AppAutomation.Abstractions;
using Microsoft.Extensions.Logging;

namespace AppAutomation.Recorder.Avalonia;

public sealed class AppAutomationRecorderOptions
{
    private readonly object _gridHintsSync = new();
    private IReadOnlyList<RecorderGridHint>? _normalizedGridHints;

    public string ScenarioName { get; init; } = "Scenario";

    public string? AuthoringProjectDirectory { get; init; }

    /// <summary>Optional trusted local executable. Omit to keep method calls export-only.</summary>
    public RecorderMethodRunner? MethodRunner { get; init; }

    public string OutputSubdirectory { get; init; } = "Recorded";

    public string? PageNamespace { get; init; }

    public string? PageClassName { get; init; }

    public string? ScenarioNamespace { get; init; }

    public string? ScenarioClassName { get; init; }

    public RecorderScenarioSelectionOptions ScenarioSelection { get; init; } = new();

    public bool AllowNameLocators { get; init; }

    public bool ShowOverlay { get; init; } = true;

    public RecorderOverlayTheme? OverlayTheme { get; init; }

    public ILogger? Logger { get; init; }

    public RecorderDiagnosticLogOptions DiagnosticLog { get; init; } = new();

    public RecorderHotkeys Hotkeys { get; init; } = RecorderHotkeys.Default;

    public RecorderOverlayOptions Overlay { get; init; } = new();

    public RecorderValidationOptions Validation { get; init; } = new();

    /// <summary>
    /// Gets the provider-neutral grid definitions shared with Headless and FlaUI runtime setup.
    /// </summary>
    public GridAutomationCatalog GridAutomation { get; init; } = new();

    /// <summary>
    /// Gets the provider-neutral repeated-control definitions shared with Headless and FlaUI.
    /// </summary>
    public MultiItemControlCatalog MultiItemControls { get; init; } = new();

    public IList<RecorderControlHint> ControlHints { get; } = new List<RecorderControlHint>();

    public IList<RecorderGridHint> GridHints { get; } = new List<RecorderGridHint>();

    public IList<RecorderGridActionHint> GridActionHints { get; } = new List<RecorderGridActionHint>();

    public IList<RecorderGridSearchPickerHint> GridSearchPickerHints { get; } = new List<RecorderGridSearchPickerHint>();

    public IList<RecorderGridEditHint> GridEditHints { get; } = new List<RecorderGridEditHint>();

    public IList<RecorderSearchPickerHint> SearchPickerHints { get; } = new List<RecorderSearchPickerHint>();

    public IList<IRecorderSearchPickerSelectionSource> SearchPickerSelectionSources { get; } =
        new List<IRecorderSearchPickerSelectionSource>();

    public IList<RecorderSearchControlHint> SearchControlHints { get; } = new List<RecorderSearchControlHint>();

    public IList<RecorderMultiSelectHint> MultiSelectHints { get; } = new List<RecorderMultiSelectHint>();

    public IList<RecorderComboBoxFilterHint> ComboBoxFilterHints { get; } =
        new List<RecorderComboBoxFilterHint>();

    public IList<RecorderTimePickerHint> TimePickerHints { get; } = new List<RecorderTimePickerHint>();

    public IList<RecorderDatePickerHint> DatePickerHints { get; } = new List<RecorderDatePickerHint>();

    public IList<RecorderSingleSelectHint> SingleSelectHints { get; } = new List<RecorderSingleSelectHint>();

    public IList<RecorderColorPickerHint> ColorPickerHints { get; } = new List<RecorderColorPickerHint>();

    public IList<IRecorderColorPickerSelectionSource> ColorPickerSelectionSources { get; } =
        new List<IRecorderColorPickerSelectionSource>();

    public IList<RecorderDateRangeFilterHint> DateRangeFilterHints { get; } = new List<RecorderDateRangeFilterHint>();

    public IList<RecorderNumericRangeFilterHint> NumericRangeFilterHints { get; } = new List<RecorderNumericRangeFilterHint>();

    public IList<RecorderDialogHint> DialogHints { get; } = new List<RecorderDialogHint>();

    public IList<RecorderNotificationHint> NotificationHints { get; } = new List<RecorderNotificationHint>();

    public IList<RecorderFolderExportHint> FolderExportHints { get; } = new List<RecorderFolderExportHint>();

    public IList<RecorderShellNavigationHint> ShellNavigationHints { get; } = new List<RecorderShellNavigationHint>();

    public IList<RecorderLocatorAlias> LocatorAliases { get; } = new List<RecorderLocatorAlias>();

    public IList<IRecorderAssertionExtractor> AssertionExtractors { get; } = new List<IRecorderAssertionExtractor>();

    public IList<IRecorderSemanticValueResolver> SemanticValueResolvers { get; } =
        new List<IRecorderSemanticValueResolver>();

    internal IReadOnlyList<RecorderGridHint> FreezeGridHints()
    {
        lock (_gridHintsSync)
        {
            if (_normalizedGridHints is not null)
            {
                return _normalizedGridHints;
            }

            var configuredLocators = new HashSet<(UiLocatorKind Kind, string Value)>();
            var normalized = new List<RecorderGridHint>(GridAutomation.Count + GridHints.Count);
            foreach (var definition in GridAutomation)
            {
                configuredLocators.Add((definition.CaptureLocatorKind, definition.CaptureLocatorValue));
                normalized.Add(new RecorderGridHint(
                    definition.CaptureLocatorValue,
                    definition.RuntimeLocatorValue,
                    Array.AsReadOnly(definition.Columns.Select(static column => column.LogicalName).ToArray()),
                    definition.CaptureLocatorKind,
                    definition.RuntimeLocatorKind,
                    definition.RuntimeFallbackToName)
                {
                    RowIdentityColumnPropertyNames = definition.RowIdentityColumns
                });
            }

            normalized.AddRange(GridHints.Where(hint =>
                !configuredLocators.Contains((hint.SourceLocatorKind, hint.SourceLocatorValue))));
            _normalizedGridHints = Array.AsReadOnly(normalized.ToArray());
            return _normalizedGridHints;
        }
    }

    internal IReadOnlyList<RecorderGridHint> EnumerateGridHints() => FreezeGridHints();

    internal GridAutomationDefinition? FindGridDefinition(RecorderGridHint hint)
    {
        ArgumentNullException.ThrowIfNull(hint);
        return GridAutomation.FirstOrDefault(definition =>
            definition.CaptureLocatorKind == hint.SourceLocatorKind
            && string.Equals(definition.CaptureLocatorValue, hint.SourceLocatorValue, StringComparison.Ordinal));
    }
}

public sealed record RecordedScenarioDestination(
    string DisplayName,
    string ScenarioNamespace,
    string ScenarioClassName,
    string OutputSubdirectory)
{
    internal int GenericArity { get; init; }

    internal string TypeParameterListText { get; init; } = string.Empty;

    internal string TypeParameterSignature { get; init; } = string.Empty;
}

public sealed class RecorderScenarioSelectionOptions
{
    public bool IsEnabled { get; init; }

    public string? ScenarioNamespaceRoot { get; init; }

    public string OutputSubdirectoryRoot { get; init; } = "Recorded";
}

public enum RecorderOverlayTheme
{
    Light = 0,
    Dark = 1
}

public sealed record RecorderControlHint(
    string LocatorValue,
    RecorderActionHint ActionHint,
    UiControlType? TargetControlType = null,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool? FallbackToName = null);

public sealed record RecorderLocatorAlias(
    string SourceLocatorValue,
    string TargetLocatorValue,
    UiControlType TargetControlType = UiControlType.AutomationElement,
    UiLocatorKind SourceLocatorKind = UiLocatorKind.AutomationId,
    UiLocatorKind TargetLocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderGridHint(
    string SourceLocatorValue,
    string TargetLocatorValue,
    IReadOnlyList<string> ColumnPropertyNames,
    UiLocatorKind SourceLocatorKind = UiLocatorKind.AutomationId,
    UiLocatorKind TargetLocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false)
{
    public IReadOnlyList<string> RowIdentityColumnPropertyNames { get; init; } = Array.Empty<string>();
}

public sealed record RecorderGridActionHint(
    string SourceLocatorValue,
    string TargetGridLocatorValue,
    RecorderGridUserActionKind ActionKind,
    UiLocatorKind SourceLocatorKind = UiLocatorKind.AutomationId,
    UiLocatorKind TargetGridLocatorKind = UiLocatorKind.AutomationId,
    bool TargetFallbackToName = false,
    string? ColumnName = null,
    int? RowIndex = null,
    int? ColumnIndex = null);

public sealed record RecorderGridSearchPickerHint(
    string SourceLocatorValue,
    string TargetGridLocatorValue,
    SearchPickerParts Parts,
    UiLocatorKind SourceLocatorKind = UiLocatorKind.AutomationId,
    UiLocatorKind TargetGridLocatorKind = UiLocatorKind.AutomationId,
    bool TargetFallbackToName = false,
    string? ColumnName = null,
    int? ColumnIndex = null);

public sealed record RecorderGridEditHint(
    string SourceLocatorValue,
    string TargetGridLocatorValue,
    string ValueLocatorValue,
    int RowIndex,
    int ColumnIndex,
    GridCellEditorKind EditorKind = GridCellEditorKind.Text,
    GridCellEditCommitMode CommitMode = GridCellEditCommitMode.Commit,
    UiLocatorKind SourceLocatorKind = UiLocatorKind.AutomationId,
    UiLocatorKind TargetGridLocatorKind = UiLocatorKind.AutomationId,
    UiLocatorKind ValueLocatorKind = UiLocatorKind.AutomationId,
    bool TargetFallbackToName = false)
{
    /// <summary>
    /// Gets the culture used to interpret and reproduce a formatted numeric editor value.
    /// Null requires an unambiguous value; an empty string explicitly selects invariant culture.
    /// </summary>
    public string? NumericInputCultureName { get; init; }
}

public sealed record RecorderSearchPickerHint(
    string LocatorValue,
    SearchPickerParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderSearchControlHint(
    string LocatorValue,
    SearchControlParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderMultiSelectHint(
    string LocatorValue,
    MultiSelectParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderComboBoxFilterHint(
    string LocatorValue,
    ComboBoxFilterParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderTimePickerHint(
    string LocatorValue,
    TimePickerParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderDatePickerHint(
    string LocatorValue,
    DatePickerParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderSingleSelectHint(
    string LocatorValue,
    SingleSelectParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderColorPickerHint(
    string LocatorValue,
    ColorPickerParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderDateRangeFilterHint(
    string LocatorValue,
    DateRangeFilterParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderNumericRangeFilterHint(
    string LocatorValue,
    NumericRangeFilterParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderDialogHint(
    string LocatorValue,
    DialogControlParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderNotificationHint(
    string LocatorValue,
    NotificationControlParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderFolderExportHint(
    string LocatorValue,
    FolderExportControlParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false);

public sealed record RecorderShellNavigationHint(
    string LocatorValue,
    ShellNavigationParts Parts,
    UiLocatorKind LocatorKind = UiLocatorKind.AutomationId,
    bool FallbackToName = false,
    string? NavigationCaptureLocator = null,
    string? PaneTabsCaptureLocator = null,
    UiLocatorKind? NavigationCaptureLocatorKind = null,
    UiLocatorKind? PaneTabsCaptureLocatorKind = null);

public enum RecorderGridUserActionKind
{
    OpenRow = 0,
    SortByColumn = 1,
    ScrollToEnd = 2,
    CopyCell = 3,
    Export = 4
}

public enum RecorderActionHint
{
    None = 0,
    SpinnerTextBox = 1
}

public sealed class RecorderHotkeys
{
    public static RecorderHotkeys Default { get; } = new();

    public string? StartStop { get; init; } = "Ctrl+Shift+R";

    public string? Save { get; init; } = "Ctrl+Shift+S";

    public string? Export { get; init; } = "Ctrl+Shift+X";

    public string? Clear { get; init; } = "Ctrl+Shift+C";

    public string? CaptureAssertAuto { get; init; } = "Ctrl+Shift+A";

    public string? CaptureAssertText { get; init; } = "Ctrl+Shift+T";

    public string? CaptureAssertEnabled { get; init; } = "Ctrl+Shift+E";

    public string? CaptureAssertExists { get; init; } = "Ctrl+Shift+F";

    public string? BeginCheckTargetSelection { get; init; } = "Ctrl+Shift+Q";

    public string? CaptureCheckpoint { get; init; } = "Ctrl+Shift+M";

    public string? CaptureCheckpointAssertion { get; init; } = "Ctrl+Shift+V";

    public string? CaptureScreenshot { get; init; }

    public string? ToggleOverlayMinimize { get; init; } = "Ctrl+Shift+M";
}

public sealed class RecorderOverlayOptions
{
    public bool EnableExportButton { get; init; } = true;

    public bool ShowShortcutLegend { get; init; } = true;

    public bool StartMinimized { get; init; }
}

public sealed class RecorderValidationOptions
{
    public bool ValidateSelectors { get; init; } = true;

    public bool CaptureInvalidSteps { get; init; } = true;

    public bool ValidateRuntimeTargets { get; init; } = true;

    public RecorderRuntimeValidationTargets RuntimeTargets { get; init; } = RecorderRuntimeValidationTargets.All;
}

public sealed class RecorderDiagnosticLogOptions
{
    public bool WriteToFile { get; init; } = true;

    public string? FilePath { get; init; }
}

[Flags]
public enum RecorderRuntimeValidationTargets
{
    None = 0,
    Headless = 1,
    FlaUI = 2,
    All = Headless | FlaUI
}
