using System.Reflection;
using System.Text;
using System.Text.Json;
using AppAutomation.Abstractions;
using AppAutomation.FlaUI.Input;
using AppAutomation.FlaUI.Session;

namespace AppAutomation.FlaUI;

/// <summary>Single-destination shorthand for a trusted Windows Recorder method host.</summary>
/// <typeparam name="TScenario">Concrete, closed scenario with a side-effect-free constructor.</typeparam>
public sealed class RecorderMethodHost<TScenario> where TScenario : class, new()
{
    private readonly RecorderMethodHost _host;
    private readonly Type _scenario;

    /// <summary>Bind the recorded class to its implementation without starting a test session.</summary>
    public RecorderMethodHost(Type scenarioType, Func<TScenario, DesktopAppSession, Func<Task>, Task> withPage)
    {
        _scenario = scenarioType;
        _host = new RecorderMethodHost().Register(scenarioType, withPage);
    }

    /// <summary>Allow one exact helper declared by the scenario or one of its ancestors.</summary>
    public RecorderMethodHost<TScenario> Allow(Type declaringType, string name)
    {
        RecorderMethodHost.RequireAncestor(_scenario, declaringType);
        _host.Allow(declaringType, name);
        return this;
    }

    /// <summary>Describe the binding or execute a single Recorder request.</summary>
    public Task<int> RunAsync(string[] args) => _host.RunAsync(args);
}

/// <summary>One trusted executable for registered destinations in one authoring project.</summary>
public sealed class RecorderMethodHost
{
    private sealed record Target(Type Implementation, Func<DesktopAppSession, BorrowedWindowScope, Invocation, Task> Invoke);
    private sealed record Binding(Target Target, MethodInfo Method);

    private readonly Dictionary<Type, Target> _targets = [];
    private readonly HashSet<MethodInfo> _allowed = [];
    private readonly Dictionary<string, string> _inputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Assembly, string> _projects = [];
    private string? _configuration;

    /// <summary>Bind a destination (generic definition if generic) to a closed, side-effect-free adapter and its borrowed Page.</summary>
    public RecorderMethodHost Register<TScenario>(Type scenarioType,
        Func<TScenario, DesktopAppSession, Func<Task>, Task> withPage) where TScenario : class, new()
    {
        ArgumentNullException.ThrowIfNull(scenarioType);
        ArgumentNullException.ThrowIfNull(withPage);
        RequireAncestor(typeof(TScenario), scenarioType);
        RegisterTargets(new Dictionary<Type, Target>
        {
            [scenarioType] = new(typeof(TScenario),
                (desktop, scope, method) => InvokeAsync(desktop, scope, method, new TScenario(), withPage))
        });
        return this;
    }

    /// <summary>
    /// Discover concrete adapters in one explicitly trusted runtime assembly. Their immediate base
    /// is the authoring destination; only helpers granted by RecorderMethod or Allow are callable.
    /// </summary>
    public RecorderMethodHost RegisterScenarios<TBase>(Assembly assembly,
        Func<TBase, DesktopAppSession, Func<Task>, Task> withPage) where TBase : class
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(withPage);
        return RegisterScenarios(assembly.GetTypes().Where(IsAdapter<TBase>), withPage);
    }

    /// <summary>
    /// Register a subset of the adapters in one trusted runtime assembly. Every adapter must have
    /// a public, side-effect-free parameterless constructor. Instances are created only on invoke.
    /// </summary>
    public RecorderMethodHost RegisterScenarios<TBase>(IEnumerable<Type> implementations,
        Func<TBase, DesktopAppSession, Func<Task>, Task> withPage) where TBase : class
    {
        ArgumentNullException.ThrowIfNull(implementations);
        ArgumentNullException.ThrowIfNull(withPage);
        var types = implementations.Distinct().OrderBy(type => type?.FullName, StringComparer.Ordinal).ToArray();
        if (types.Length == 0 || !types.All(IsAdapter<TBase>))
            throw new ArgumentException("Expected concrete adapters with an immediate authoring destination.", nameof(implementations));

        var assembly = types[0].Assembly;
        if (types.Any(type => type.Assembly != assembly))
            throw new ArgumentException("All adapters must belong to the same runtime assembly.", nameof(implementations));
        if (assembly.IsDynamic || !RecorderRunManifest.RuntimeFiles(Environment.ProcessPath!)
                .Contains(assembly.Location, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("The adapter assembly is not part of the recorder host runtime.");
        if (assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration !=
            typeof(TBase).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration)
            throw new InvalidDataException("The adapters and authoring project need the same build configuration.");

        var targets = new Dictionary<Type, Target>();
        foreach (var type in types)
        {
            var destination = Definition(type.BaseType!);
            if (!targets.TryAdd(destination, new Target(type, (desktop, scope, method) =>
                    InvokeAsync(desktop, scope, method, (TBase)Activator.CreateInstance(type)!, withPage))))
                throw new ArgumentException($"Multiple adapters for {destination}.", nameof(implementations));
        }
        RegisterTargets(targets);
        return this;
    }

    private static bool IsAdapter<TBase>(Type? type) =>
        type is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false, BaseType: { } parent }
        && typeof(TBase).IsClass && typeof(TBase).IsAssignableFrom(parent)
        && parent.Assembly == typeof(TBase).Assembly && type.GetConstructor(Type.EmptyTypes) != null;

    private void RegisterTargets(Dictionary<Type, Target> targets)
    {
        // Validate the entire batch before making any of the destinations available.
        var assembly = targets.Keys.First().Assembly;
        if (_targets.Count > 0 && _targets.Keys.First().Assembly != assembly)
            throw new ArgumentException("All destinations must belong to one authoring assembly.", nameof(targets));
        foreach (var destination in targets.Keys)
            if (_targets.ContainsKey(destination))
                throw new ArgumentException($"Duplicate registration for {destination}.", nameof(targets));
        ReadInputs(assembly);
        foreach (var (destination, target) in targets)
            _targets.Add(destination, target);
    }

    /// <summary>Allow one declared, non-virtual void/Task helper for every registered destination that inherits it.</summary>
    public RecorderMethodHost Allow(Type declaringType, string name)
    {
        _allowed.Add(RecorderMethodDeclaration.Find(declaringType, name));
        return this;
    }

    internal static Type RequireAncestor(Type concrete, Type definition) =>
        Hierarchy(concrete).FirstOrDefault(type => Definition(type) == definition)
        ?? throw new ArgumentException($"{definition} is not a recorded class or base definition of {concrete}.");

    private Dictionary<RecorderMethodId, Binding> Bind()
    {
        var methods = new Dictionary<RecorderMethodId, Binding>();
        var marked = _targets.Keys.SelectMany(Hierarchy).Select(Definition).Distinct()
            .SelectMany(RecorderMethodDeclaration.Marked);
        foreach (var allowed in _allowed.Union(marked))
        {
            var matched = false;
            foreach (var (scenario, target) in _targets)
            {
                var declared = Hierarchy(scenario).FirstOrDefault(type => Definition(type) == allowed.DeclaringType);
                if (declared is null) continue;
                matched = true;
                for (var type = scenario; type != declared; type = type.BaseType!)
                    ReadInputs(type.Assembly);
                ReadInputs(declared.Assembly);
                var closed = RecorderMethodDeclaration.Bind(scenario, declared, target.Implementation, allowed);
                if (closed is null) continue;
                var id = new RecorderMethodId(_projects[scenario.Assembly], scenario.FullName!,
                    declared.Assembly.GetName().Name!, DisplayName(declared), allowed.Name,
                    allowed.IsStatic ? DisplayName(scenario) : null, allowed.ReturnType == typeof(Task));
                methods.Add(id, new(target, closed));
            }
            if (!matched) throw new InvalidOperationException($"No registered destination derives from {allowed.DeclaringType}.");
        }
        return methods;
    }

    private static Type Definition(Type type) => type.IsGenericType ? type.GetGenericTypeDefinition() : type;

    private static IEnumerable<Type> Hierarchy(Type? type)
    {
        for (; type != null; type = type.BaseType) yield return type;
    }

    // Match the source catalog's fully-qualified C# spelling. CLR FullName is null for
    // arrays of open type parameters; nested types include their enclosing arguments.
    private static string DisplayName(Type type)
    {
        if (type.IsGenericParameter) return type.Name;
        if (type.IsArray) return $"{DisplayName(type.GetElementType()!)}[{new string(',', type.GetArrayRank() - 1)}]";
        if (Nullable.GetUnderlyingType(type) is { } value) return DisplayName(value) + "?";
        if (Aliases.TryGetValue(type, out var alias)) return alias;

        var arguments = type.GetGenericArguments();
        return Format(type);

        string Format(Type current)
        {
            var parent = current.DeclaringType;
            var prefix = parent != null ? Format(parent) + "."
                : current.Namespace is { } ns ? $"global::{ns}." : "global::";
            var name = prefix + current.Name.Split('`')[0];
            var start = parent?.GetGenericArguments().Length ?? 0;
            var end = current.GetGenericArguments().Length;
            return start == end ? name : $"{name}<{string.Join(", ", arguments[start..end].Select(DisplayName))}>";
        }
    }

    private static readonly Dictionary<Type, string> Aliases = new()
    {
        [typeof(bool)] = "bool", [typeof(byte)] = "byte", [typeof(sbyte)] = "sbyte",
        [typeof(short)] = "short", [typeof(ushort)] = "ushort", [typeof(int)] = "int",
        [typeof(uint)] = "uint", [typeof(long)] = "long", [typeof(ulong)] = "ulong",
        [typeof(char)] = "char", [typeof(string)] = "string", [typeof(object)] = "object",
        [typeof(decimal)] = "decimal", [typeof(double)] = "double", [typeof(float)] = "float"
    };

    private void ReadInputs(Assembly assembly)
    {
        if (_projects.ContainsKey(assembly)) return;
        var configuration = assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration;
        if (string.IsNullOrEmpty(configuration) || (_configuration ??= configuration) != configuration)
            throw new InvalidDataException("The scenario and base classes need the same build configuration.");
        var stamp = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(attribute => attribute.Key == RecorderRunManifest.SourceAttribute)?.Value;
        if (string.IsNullOrEmpty(stamp))
            throw new InvalidDataException($"Import RecorderMethodInputs.targets in {assembly.GetName().Name}.");
        foreach (var item in stamp.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = item.Split('|', 2);
            if (_inputs.TryGetValue(parts[1], out var previous) && previous != parts[0])
                throw new InvalidDataException("The scenario and its base class were built from different inputs.");
            _inputs[parts[1]] = parts[0];
        }
        _projects.Add(assembly, RecorderRunManifest.ProjectKey(stamp.Split(';')[0].Split('|')[1]));
    }

    /// <summary>Use --describe after a trusted build, or --run for the Recorder's private standard streams.</summary>
    public async Task<int> RunAsync(string[] args)
    {
        if (!OperatingSystem.IsWindows() || _targets.Count == 0) return 1;
        var methods = Bind();
        if (methods.Count == 0) return 1;
        var executable = Environment.ProcessPath!;
        if (args is ["--describe"])
        {
            var manifest = new RecorderRunManifest(RecorderRunManifest.Version, _configuration!, methods.Keys.ToArray(), _inputs,
                RecorderRunManifest.RuntimeFiles(executable).ToDictionary(file => file, RecorderRunManifest.Digest));
            manifest.Verify(executable, default);
            File.WriteAllText(executable + RecorderRunManifest.Suffix, JsonSerializer.Serialize(manifest));
            Console.WriteLine(RecorderRunManifest.Digest(executable + RecorderRunManifest.Suffix));
            return 0;
        }
        if (args is not ["--run"] || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 1;

        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(TextWriter.Null);
        Console.SetError(TextWriter.Null);
        var attempt = Guid.Empty;
        var stage = RecorderRunStage.Preparation;
        RecorderRunMessage response;
        try
        {
            var request = JsonSerializer.Deserialize<RecorderRunRequest>(await input.ReadLineAsync().ConfigureAwait(false) ?? "");
            if (request is null || request.Attempt == Guid.Empty || !methods.TryGetValue(request.Method, out var binding)) return 1;
            attempt = request.Attempt;
            var manifest = RecorderRunManifest.Load(executable, request.ManifestHash);
            manifest.Verify(executable, default);
            if (manifest.Configuration != _configuration || manifest.Methods.Length != methods.Count
                || !methods.Keys.ToHashSet().SetEquals(manifest.Methods)
                || manifest.Inputs.Count != _inputs.Count
                || _inputs.Any(entry => !manifest.Inputs.TryGetValue(entry.Key, out var hash) || hash != entry.Value))
                throw new InvalidDataException("The registered method host changed.");

            stage = RecorderRunStage.WindowBinding;
            var scope = new BorrowedWindowScope(request);
            using (var desktop = DesktopAppSession.Borrow((nint)request.Window))
            {
                output.WriteLine(JsonSerializer.Serialize(new RecorderRunMessage(attempt, "ready")));
                var command = JsonSerializer.Deserialize<RecorderRunMessage>(await input.ReadLineAsync().ConfigureAwait(false) ?? "");
                if (command != new RecorderRunMessage(request.Attempt, "invoke")) return 1;
                try
                {
                    scope.Enter();
                    var disconnected = input.ReadLineAsync();
                    var invocation = new Invocation(binding.Method);
                    var run = Task.Run(() => binding.Target.Invoke(desktop, scope, invocation));
                    response = await Task.WhenAny(run, disconnected).ConfigureAwait(false) == run
                        ? await invocation.ResultAsync(attempt, run).ConfigureAwait(false)
                        : new(attempt, "cancelled");
                    stage = RecorderRunStage.Detach;
                }
                finally { scope.Revoke(); }
            }
        }
        catch (Exception error)
        {
            if (attempt == Guid.Empty) return 1;
            response = new(attempt, stage == RecorderRunStage.Detach ? "unknown" : "notStarted",
                RecorderRunFailure.Capture(stage, error));
        }

        // Report only after the session has released its gestures and detached.
        output.WriteLine(JsonSerializer.Serialize(response));
        return 0;
    }

    private static async Task InvokeAsync<TScenario>(DesktopAppSession desktop, BorrowedWindowScope scope, Invocation invocation,
        TScenario scenario, Func<TScenario, DesktopAppSession, Func<Task>, Task> withPage) where TScenario : class
    {
        await withPage(scenario, desktop, () =>
        {
            scope.Verify();
            return invocation.Invoke(scenario);
        }).ConfigureAwait(false);
        invocation.VerifyCompletion();
    }

    internal sealed class Invocation(MethodInfo method)
    {
        private int _called;
        private Task? _task;

        internal Task Invoke(object scenario)
        {
            if (Interlocked.Increment(ref _called) != 1)
                throw new InvalidOperationException("The method has already been invoked.");
            var result = method.Invoke(method.IsStatic ? null : scenario, null);
            return _task = method.ReturnType == typeof(void) ? Task.CompletedTask
                : (Task?)result ?? throw new InvalidOperationException("The method returned a null task.");
        }

        internal void VerifyCompletion()
        {
            if (_called != 1 || _task is not { IsCompletedSuccessfully: true })
                throw new InvalidOperationException("The binding did not await the requested method.");
        }

        internal async Task<RecorderRunMessage> ResultAsync(Guid attempt, Task run)
        {
            try
            {
                await run.ConfigureAwait(false);
                return new(attempt, "completed");
            }
            catch (Exception error)
            {
                if (_task is { IsCompletedSuccessfully: true })
                    return new(attempt, "unknown", RecorderRunFailure.Capture(RecorderRunStage.Detach, error));
                if (_task is { IsCompleted: false })
                    return new(attempt, "unknown", RecorderRunFailure.Capture(RecorderRunStage.Execution, error));
                if (error is OperationCanceledException or TargetInvocationException { InnerException: OperationCanceledException })
                    return new(attempt, "cancelled");
                if (_called == 0)
                    return new(attempt, "notStarted", RecorderRunFailure.Capture(RecorderRunStage.WindowBinding, error));
                return new(attempt, "failed", RecorderRunFailure.Capture(RecorderRunStage.Execution, error));
            }
        }
    }
}
