using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AppAutomation.Recorder.Avalonia;

internal sealed record RecordedMethodReference(
    string ProjectKey,
    string ScenarioType,
    string DeclaringAssembly,
    string DeclaringType,
    string Name,
    string? StaticReceiver,
    bool ReturnsTask)
{
    internal string FormatStatement(bool qualifyInstance = true) => (ReturnsTask ? "await " : string.Empty)
        + (StaticReceiver is null && !qualifyInstance ? $"{EscapeIdentifier(Name)}()" : CreateInvocation(Name, StaticReceiver))
        + ";";

    internal bool IsWellFormed =>
        !string.IsNullOrWhiteSpace(ProjectKey)
        && !string.IsNullOrWhiteSpace(ScenarioType)
        && !string.IsNullOrWhiteSpace(DeclaringAssembly)
        && !string.IsNullOrWhiteSpace(DeclaringType)
        && !string.IsNullOrWhiteSpace(Name)
        && SyntaxFactory.ParseName(EscapeIdentifier(Name)) is IdentifierNameSyntax { ContainsDiagnostics: false } identifier
        && identifier.Identifier.ValueText == Name
        && (StaticReceiver is null || StaticReceiver.StartsWith("global::", StringComparison.Ordinal)
            && SyntaxFactory.ParseTypeName(StaticReceiver) is NameSyntax { ContainsDiagnostics: false });

    internal static string CreateInvocation(string name, string? staticReceiver) =>
        $"{staticReceiver ?? "this"}.{EscapeIdentifier(name)}()";

    internal static string EscapeIdentifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None
            ? "@" + name
            : name;

    internal static RecordedStep WithValidation(RecordedStep step, string? error) => step with
    {
        CanPersist = error is null,
        ValidationStatus = error is null ? RecorderValidationStatus.Valid : RecorderValidationStatus.Invalid,
        ValidationMessage = error,
        ReviewState = step.IsIgnored ? RecorderStepReviewState.Ignored
            : error is null ? RecorderStepReviewState.Active : RecorderStepReviewState.NeedsReview,
        FailureCode = step.IsIgnored ? "ignored" : error is null ? null : "method-unavailable"
    };
}
