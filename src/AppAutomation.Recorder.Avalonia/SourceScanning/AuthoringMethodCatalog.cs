using System.Text.Json;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AppAutomation.Recorder.Avalonia.SourceScanning;

internal sealed record RecorderMethodChoice(RecordedMethodReference Reference, string DeclaringName)
{
    public string Name => Reference.Name;
}

internal sealed record AuthoringMethodCatalog(
    string ScenarioDisplayName,
    IReadOnlyList<RecorderMethodChoice> Choices,
    string? Error = null,
    string? ScenarioFileError = null,
    string? ReferenceWarning = null)
{
    private static readonly HashSet<string> ExcludedAttributes = new(StringComparer.Ordinal)
    {
        "Test", "TestCase", "TestCaseSource", "TestMethod", "DataTestMethod", "Fact", "Theory",
        "TestTemplate", "Before", "After", "BeforeEvery", "AfterEvery", "SetUp", "TearDown",
        "OneTimeSetUp", "OneTimeTearDown", "TestInitialize", "TestCleanup", "ClassInitialize",
        "ClassCleanup", "AssemblyInitialize", "AssemblyCleanup"
    };

    internal string? Validate(RecordedMethodReference? reference)
    {
        if (reference is not { IsWellFormed: true }) return "The recorded method reference is missing or invalid.";
        if (Error is not null) return $"Method '{reference.Name}' could not be verified: {Error}";
        return Choices.Any(choice => choice.Reference == reference)
            ? null
            : $"Method '{reference.Name}' could not be verified for '{ScenarioDisplayName}' across its build configurations. "
                + (ReferenceWarning is null ? "Edit this step to choose it again." : $"{ReferenceWarning} Then reopen the method list.");
    }

    internal static AuthoringMethodCatalog Read(AuthoringTargetConfiguration target, IEnumerable<string> sources,
        CancellationToken cancellationToken)
    {
        var scenarioName = $"{target.ScenarioNamespace}.{target.ScenarioClassName}";
        try
        {
            var (variants, projectKey) = AuthoringMethodProject.Read(
                target.ProjectDirectory, sources, target.ScenarioFilePath, cancellationToken);
            var layout = variants.FirstOrDefault(static variant => variant.ScenarioCompileItems != 1);
            var scenarioFileError = layout?.ScenarioCompileItems switch
            {
                0 => $"The authoring project's Compile items do not include the scenario file '{target.ScenarioFilePath}' in {layout.Configuration}.",
                > 1 => $"The authoring project's Compile items include the scenario file '{target.ScenarioFilePath}' more than once in {layout.Configuration}.",
                _ => null
            };
            var warnings = variants.SelectMany(static variant => variant.ReferenceWarnings).Distinct().ToArray();
            var referenceWarning = warnings.Length == 0 ? null : string.Join(" ", warnings);
            RecorderMethodChoice[]? common = null;
            foreach (var variant in variants)
            {
                var (choices, error) = Bind(target, scenarioName, projectKey, variant, cancellationToken);
                if (error is not null) return new(scenarioName, [], $"{variant.Configuration}: {error}");
                if (common is null) common = choices;
                else
                {
                    // The generated call is unconditional. The same binding must be valid in each build.
                    var verified = choices.Select(static choice => choice.Reference).ToHashSet();
                    common = common.Where(choice => verified.Contains(choice.Reference)).ToArray();
                }
            }
            return new(scenarioName, common ?? [], Error: common is { Length: > 0 } ? null : referenceWarning,
                ScenarioFileError: scenarioFileError, ReferenceWarning: referenceWarning);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException
            or JsonException or InvalidOperationException or ArgumentException or BadImageFormatException
            or KeyNotFoundException)
        {
            return new(scenarioName, [], exception.Message);
        }
    }

    private static (RecorderMethodChoice[] Choices, string? Error) Bind(AuthoringTargetConfiguration target,
        string scenarioName, string projectKey, AuthoringCompilationVariant variant, CancellationToken cancellationToken)
    {
        var compilation = variant.Compilation;
        var declarations = compilation.SyntaxTrees.SelectMany(tree =>
                tree.GetRoot(cancellationToken).DescendantNodes().OfType<ClassDeclarationSyntax>())
            .Where(declaration => declaration.Identifier.ValueText == target.ScenarioClassName
                && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
                && !declaration.Ancestors().OfType<TypeDeclarationSyntax>().Any()
                && (target.ScenarioGenericArity is null
                    || (declaration.TypeParameterList?.Parameters.Count ?? 0) == target.ScenarioGenericArity))
            .Select(declaration => compilation.GetSemanticModel(declaration.SyntaxTree).GetDeclaredSymbol(declaration, cancellationToken))
            .OfType<INamedTypeSymbol>()
            .Where(symbol => symbol.ContainingNamespace.ToDisplayString() == target.ScenarioNamespace)
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .Take(2).ToArray();
        if (declarations.Length != 1)
            return ([], "The selected partial test class is missing or ambiguous in the authoring project.");

        var scenario = declarations[0];
        if (scenario.IsStatic) return ([], "Recorder scenarios require an instance test class.");
        var scenarioType = scenario.Arity == 0 ? scenarioName : $"{scenarioName}`{scenario.Arity}";
        var receiver = scenario.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var taskType = FindTaskType(compilation);
        var names = Inheritance(scenario).SelectMany(static type => type.GetMembers().OfType<IMethodSymbol>())
            .Where(method => IsEligible(method, taskType) && compilation.IsSymbolAccessibleWithin(method, scenario))
            .Select(static method => method.Name).Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length == 0) return ([], null);

        // In one synthetic body, ask C# what the ordinary call and its shadow-proof form actually bind to.
        var statements = string.Join(Environment.NewLine, names.Select(name =>
            $"{RecordedMethodReference.EscapeIdentifier(name)}(); "
            + $"{RecordedMethodReference.CreateInvocation(name, null)}; "
            + $"{RecordedMethodReference.CreateInvocation(name, receiver)};"));
        var scenarioIdentifier = RecordedMethodReference.EscapeIdentifier(scenario.Name);
        var typeParameters = scenario.Arity == 0 ? string.Empty
            : "<" + string.Join(", ", scenario.TypeParameters.Select(static parameter =>
                RecordedMethodReference.EscapeIdentifier(parameter.Name))) + ">";
        var namespaceName = string.Join(".", target.ScenarioNamespace.Split('.').Select(RecordedMethodReference.EscapeIdentifier));
        var probe = CSharpSyntaxTree.ParseText(
            $"namespace {namespaceName} {{ partial class {scenarioIdentifier}{typeParameters} "
            + $"{{ void __AppAutomationMethodProbe_{Guid.NewGuid():N}() {{ {statements} }} }} }}",
            variant.ParseOptions, cancellationToken: cancellationToken);
        compilation = compilation.AddSyntaxTrees(probe);
        var validatedScenario = compilation.Assembly.GetTypeByMetadataName(scenarioType);
        if (validatedScenario is null) return ([], "The selected class could not be bound.");
        taskType = FindTaskType(compilation);
        var model = compilation.GetSemanticModel(probe);
        var hierarchy = Inheritance(validatedScenario).ToArray();
        var calls = probe.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>().ToArray();
        var bound = new List<(int Depth, RecorderMethodChoice Choice)>();
        for (var index = 0; index + 2 < calls.Length; index += 3)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (model.GetSymbolInfo(calls[index], cancellationToken).Symbol is not IMethodSymbol method
                || !IsEligible(method, taskType)) continue;
            var depth = Array.FindIndex(hierarchy, owner => SymbolEqualityComparer.Default.Equals(owner, method.ContainingType));
            if (depth < 0) continue;

            var emitted = calls[index + (method.IsStatic ? 2 : 1)];
            if (!SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(emitted, cancellationToken).Symbol, method)
                || model.GetDiagnostics(emitted.Span, cancellationToken).Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
                continue;

            var reference = new RecordedMethodReference(projectKey, scenarioType, method.ContainingAssembly.Identity.Name,
                method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), method.Name,
                method.IsStatic ? receiver : null, ReturnsTask: !method.ReturnsVoid);
            bound.Add((depth, new(reference, method.ContainingType.Name)));
        }

        return (bound.OrderBy(static candidate => candidate.Depth)
            .ThenBy(static candidate => candidate.Choice.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static candidate => candidate.Choice.Name, StringComparer.Ordinal)
            .Select(static candidate => candidate.Choice).ToArray(), null);
    }

    private static IEnumerable<INamedTypeSymbol> Inheritance(INamedTypeSymbol scenario)
    {
        for (var current = scenario; current is { TypeKind: not TypeKind.Error, SpecialType: not SpecialType.System_Object };
             current = current.BaseType)
            yield return current;
    }

    private static INamedTypeSymbol? FindTaskType(CSharpCompilation compilation)
    {
        var task = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task");
        return task is not null && SymbolEqualityComparer.Default.Equals(task.ContainingAssembly,
            compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly) ? task : null;
    }

    private static bool IsEligible(IMethodSymbol method, INamedTypeSymbol? taskType)
    {
        if (method.MethodKind != MethodKind.Ordinary || method.Arity != 0 || method.Parameters.Length != 0
            || method.IsAbstract || method.IsExtern || method.IsImplicitlyDeclared
            || method.IsPartialDefinition && method.PartialImplementationPart is null
            || method.ReturnsByRef || method.ReturnsByRefReadonly
            || (method.ReturnsVoid
                ? method.IsAsync || method.GetAttributes().Any(static attribute =>
                    attribute.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.AsyncStateMachineAttribute")
                : taskType is null || !SymbolEqualityComparer.Default.Equals(method.ReturnType, taskType))) return false;

        for (var declaration = method; declaration is not null; declaration = declaration.OverriddenMethod)
        {
            if (declaration.GetAttributes().Any(static attribute =>
                    attribute.AttributeClass?.ToDisplayString() == "System.Diagnostics.ConditionalAttribute"
                    || IsTestAttribute(attribute.AttributeClass))) return false;
            foreach (var contract in declaration.ContainingType.AllInterfaces)
                if (contract.ToDisplayString() is "Xunit.IAsyncLifetime" or "System.IDisposable" or "System.IAsyncDisposable"
                    && contract.GetMembers(declaration.Name).Any(member => SymbolEqualityComparer.Default.Equals(
                        declaration.ContainingType.FindImplementationForInterfaceMember(member), declaration))) return false;
        }
        return true;
    }

    private static bool IsTestAttribute(INamedTypeSymbol? type)
    {
        for (; type is not null; type = type.BaseType)
            if (ExcludedAttributes.Contains(type.Name.EndsWith("Attribute", StringComparison.Ordinal)
                ? type.Name[..^"Attribute".Length] : type.Name)) return true;
        return false;
    }
}
