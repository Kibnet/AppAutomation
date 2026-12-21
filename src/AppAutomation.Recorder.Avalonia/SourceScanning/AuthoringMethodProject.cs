using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using AppAutomation.Abstractions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AppAutomation.Recorder.Avalonia.SourceScanning;

internal sealed record AuthoringCompilationVariant(
    string Configuration,
    CSharpCompilation Compilation,
    CSharpParseOptions ParseOptions,
    int ScenarioCompileItems,
    IReadOnlyList<string> ReferenceWarnings);

// Reads source and already available compiler inputs. Opening the picker must not run MSBuild targets.
internal sealed class AuthoringMethodProject
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static void VerifyRunInputs(IEnumerable<string> inputs, string configuration, CancellationToken token)
    {
        var known = inputs.ToHashSet(PathComparer);
        foreach (var file in known.Where(path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
        {
            var project = ReadProjectInputs(file, token);
            var sources = InventorySources(project.Directory, token);
            var framework = GetProperty(project.PropertyGroups, "TargetFramework")
                ?? throw new InvalidDataException("A single target framework is required.");
            var values = EvaluateProperties(project, configuration, framework);
            var files = ReadCompileItems(project, values, sources.Files);
            if (!known.IsSupersetOf(project.BuildFiles) || !known.IsSupersetOf(files.Keys))
                throw new InvalidDataException("The project input set changed. Rebuild the method host.");
        }
    }
    private static readonly string[] CompilerProperties =
    [
        "AssemblyName", "Configurations", "DefineConstants", "DisableDiagnosticTracing", "DisableImplicitConfigurationDefines",
        "DisableImplicitFrameworkDefines", "ImplicitUsings", "LangVersion",
        "EnableDefaultItems", "EnableDefaultCompileItems", "DefaultItemExcludes", "DefaultExcludesInProjectFolder",
        "DefaultItemExcludesInProjectFolder"
    ];
    private static readonly Regex PropertyReference = new(@"\$\((\w+)\)", RegexOptions.CultureInvariant);

    internal static (IReadOnlyList<AuthoringCompilationVariant> Variants, string ProjectKey) Read(
        string directory, IEnumerable<string> discoveredFiles, string scenarioFile, CancellationToken cancellationToken)
    {
        var projects = Directory.GetFiles(directory, "*.csproj");
        if (projects.Length != 1)
            throw new InvalidOperationException("The authoring folder must contain exactly one C# project to discover methods.");

        var project = ReadProjectInputs(projects[0], cancellationToken);
        var framework = GetProperty(project.PropertyGroups, "TargetFramework") ?? GetProperty(project.PropertyGroups, "TargetFrameworks") ?? string.Empty;
        if (framework.Length == 0 || framework.Contains(';') || framework.Contains("$(", StringComparison.Ordinal))
            throw new InvalidOperationException("The authoring project's target framework could not be determined unambiguously.");

        var configurations = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Debug"] = EvaluateProperties(project, "Debug", framework),
            ["Release"] = EvaluateProperties(project, "Release", framework)
        };
        var declared = configurations.Values.SelectMany(static values => Split(values["Configurations"]))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var configuration in declared)
        {
            if (!IsSafeConfiguration(configuration))
                throw new InvalidOperationException($"The authoring build configuration '{configuration}' could not be verified.");
            if (!configurations.ContainsKey(configuration))
                configurations.Add(configuration, EvaluateProperties(project, configuration, framework));
        }
        if (configurations.Values.SelectMany(static values => Split(values["Configurations"]))
            .Any(configuration => !configurations.ContainsKey(configuration)))
            throw new InvalidOperationException("The authoring project's build configurations depend on the selected configuration.");

        scenarioFile = Path.GetFullPath(scenarioFile);
        var discovered = discoveredFiles.ToHashSet(PathComparer);
        var relativeScenario = Path.GetRelativePath(directory, scenarioFile);
        if (!Path.IsPathRooted(relativeScenario) && !relativeScenario.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            discovered.Add(scenarioFile);

        var sources = new Dictionary<string, string>(PathComparer);
        var projectReferences = new Dictionary<string, ProjectInputs>(PathComparer);
        var discovery = new Dictionary<string, SourceInventory>(PathComparer);
        var variants = new List<AuthoringCompilationVariant>();
        foreach (var (configuration, values) in configurations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parse = CreateParseOptions(values, configuration, framework);
            var files = ReadCompileItems(project, values, discovered, scenarioFile);
            var trees = new List<SyntaxTree>();
            foreach (var file in files.Keys.OrderBy(static file => file, PathComparer))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!sources.TryGetValue(file, out var source))
                {
                    if (PathComparer.Equals(file, scenarioFile) && !File.Exists(file)) continue;
                    sources.Add(file, source = File.ReadAllText(file));
                }
                trees.Add(CSharpSyntaxTree.ParseText(source, parse, path: file, cancellationToken: cancellationToken));
            }

            // obj can describe a previous build, including aliases no longer present in the project.
            trees.Add(CSharpSyntaxTree.ParseText(ReadGlobalUsings(ReadItems(project, "Using", values), values), parse,
                cancellationToken: cancellationToken));
            var warnings = new List<string>();
            var references = ReadReferences(project, configuration, framework, projectReferences, discovery, warnings, cancellationToken)
                .Concat(ReadItems(project, "Reference", values).Select(item => Expand(item.Element("HintPath")?.Value, values))
                    .Where(static path => path.Length > 0).Select(path => Path.GetFullPath(path, directory)));
            var metadata = references.Where(File.Exists)
                .DistinctBy(Path.GetFileName, PathComparer).Select(static file => MetadataReference.CreateFromFile(file)).ToArray();
            var compilation = CSharpCompilation.Create(values["AssemblyName"], trees, metadata,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            variants.Add(new(configuration, compilation, parse, files.GetValueOrDefault(scenarioFile), warnings));
        }

        return (variants, RecorderRunManifest.ProjectKey(projects[0]));
    }

    private static Dictionary<string, string> EvaluateProperties(ProjectInputs project, string configuration, string framework)
    {
        var assemblyName = Path.GetFileNameWithoutExtension(project.Path);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Configuration"] = configuration,
            ["Configurations"] = "Debug;Release",
            ["Platform"] = "AnyCPU",
            ["TargetFramework"] = framework,
            ["AssemblyName"] = assemblyName,
            ["MSBuildProjectDirectory"] = project.Directory,
            ["MSBuildProjectName"] = assemblyName,
            ["DefineConstants"] = "TRACE"
        };
        // A declared property starts empty until assigned, unless it is inherited from the environment.
        // Do not guess an empty value for properties from build inputs we did not read.
        foreach (var name in project.RelevantProperties)
            if (Environment.GetEnvironmentVariable(name) is { } inheritedValue) values.TryAdd(name, inheritedValue);
        foreach (var name in CompilerProperties.Concat(project.PropertyGroups.SelectMany(static group => group.Elements())
                     .Select(static property => property.Name.LocalName)).Where(project.RelevantProperties.Contains))
            values.TryAdd(name, string.Empty);

        foreach (var group in project.PropertyGroups)
        {
            var relevant = group.Elements().Where(property => project.RelevantProperties.Contains(property.Name.LocalName)
                && !property.Name.LocalName.Equals("Configuration", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (relevant.Length == 0 || !Matches(group, values)) continue;
            foreach (var property in relevant.Where(property => Matches(property, values)))
                values[property.Name.LocalName] = Expand(property.Value, values);
        }
        return values;
    }

    private static CSharpParseOptions CreateParseOptions(IReadOnlyDictionary<string, string> values, string configuration, string framework)
    {
        var defines = Split(values.GetValueOrDefault("DefineConstants")).ToHashSet(StringComparer.Ordinal);
        if (IsSetting(values, "DisableDiagnosticTracing", "true")) defines.Remove("TRACE");
        if (!IsSetting(values, "DisableImplicitConfigurationDefines", "true"))
            defines.Add(configuration.ToUpperInvariant().Replace('-', '_').Replace('.', '_').Replace(' ', '_'));
        if (!IsSetting(values, "DisableImplicitFrameworkDefines", "true")) AddFrameworkDefines(framework, defines);
        var language = LanguageVersionFacts.TryParse(values.GetValueOrDefault("LangVersion"), out var configuredLanguage)
            ? configuredLanguage : LanguageVersion.Latest;
        return new CSharpParseOptions(language, preprocessorSymbols: defines);
    }

    private static Dictionary<string, int> ReadCompileItems(ProjectInputs project, IReadOnlyDictionary<string, string> values,
        IReadOnlyCollection<string> discovered, string? scenarioFile = null)
    {
        // Keep duplicate items for the save check, but parse each source file once.
        var files = new Dictionary<string, int>(PathComparer);
        var directory = project.Directory;
        if (!IsSetting(values, "EnableDefaultItems", "false") && !IsSetting(values, "EnableDefaultCompileItems", "false"))
        {
            var excludes = Split(values.GetValueOrDefault("DefaultItemExcludes"))
                .Concat(Split(values.GetValueOrDefault("DefaultExcludesInProjectFolder")))
                .Concat(Split(values.GetValueOrDefault("DefaultItemExcludesInProjectFolder")))
                .Append("**/.*/**").ToArray();
            foreach (var file in discovered.Where(file => !MatchAny(directory, file, excludes))) Add(file);
        }

        foreach (var item in ReadItems(project, "Compile", values))
        {
            var excludes = Split(Expand((string?)item.Attribute("Exclude"), values)).ToArray();
            foreach (var pattern in Split(Expand((string?)item.Attribute("Include"), values)))
            {
                if (!HasWildcard(pattern))
                {
                    var path = Path.GetFullPath(pattern, directory);
                    if ((PathComparer.Equals(path, scenarioFile) || File.Exists(path)) && !MatchAny(directory, path, excludes))
                        Add(path);
                }
                else
                {
                    foreach (var file in discovered.Where(file => MatchAny(directory, file, [pattern])
                        && !MatchAny(directory, file, excludes))) Add(file);
                }
            }
            var removals = Split(Expand((string?)item.Attribute("Remove"), values)).ToArray();
            if (removals.Length > 0)
                foreach (var file in files.Keys.Where(file => MatchAny(directory, file, removals)).ToArray()) files.Remove(file);
        }

        return files;

        void Add(string file) => files[file] = files.GetValueOrDefault(file) + 1;
    }

    private static IEnumerable<XElement> ReadItems(ProjectInputs project, string name, IReadOnlyDictionary<string, string> values) =>
        project.ItemGroups.Where(group => group.Elements(name).Any() && Matches(group, values))
            .SelectMany(group => group.Elements(name)).Where(item => Matches(item, values));

    private static bool IsSafeConfiguration(string name) => name is not "." and not ".."
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.Contains('/') && !name.Contains('\\');

    private static bool IsCompilerItem(XElement item) => item.Name.LocalName is "Compile" or "Using" or "Reference";

    private static HashSet<string> FindRelevantProperties(XElement[] propertyGroups, XElement[] itemGroups)
    {
        var names = CompilerProperties.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in itemGroups)
        foreach (var item in group.Elements().Where(IsCompilerItem))
        {
            AddReferences((string?)group.Attribute("Condition"));
            foreach (var element in item.DescendantsAndSelf())
            {
                AddReferences(element.Value);
                foreach (var attribute in element.Attributes()) AddReferences(attribute.Value);
            }
        }

        int previousCount;
        do
        {
            previousCount = names.Count;
            foreach (var group in propertyGroups)
            foreach (var property in group.Elements().Where(property => names.Contains(property.Name.LocalName)))
            {
                AddReferences((string?)group.Attribute("Condition"));
                AddReferences((string?)property.Attribute("Condition"));
                AddReferences(property.Value);
            }
        } while (names.Count != previousCount);

        return names;

        void AddReferences(string? expression)
        {
            if (expression is null) return;
            foreach (Match match in PropertyReference.Matches(expression)) names.Add(match.Groups[1].Value);
        }
    }

    private static string ReadGlobalUsings(IEnumerable<XElement> items, IReadOnlyDictionary<string, string> values)
    {
        var usings = new List<(string Name, string? Alias, string? IsStatic)>();
        if (IsSetting(values, "ImplicitUsings", "enable") || IsSetting(values, "ImplicitUsings", "true"))
        {
            string[] defaults = ["System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http",
                "System.Threading", "System.Threading.Tasks"];
            usings.AddRange(defaults.Select(static name => (name, (string?)null, (string?)null)));
        }

        foreach (var item in items)
        {
            var include = ReadNames("Include");
            var exclude = ReadNames("Exclude");
            var remove = ReadNames("Remove");
            var update = ReadNames("Update");
            if (include.Concat(exclude).Concat(remove).Concat(update).Any(HasWildcard))
                throw new InvalidOperationException("The authoring project's global using patterns could not be verified.");

            var alias = ReadMetadata("Alias");
            var isStatic = ReadMetadata("Static");
            usings.AddRange(include.Except(exclude, StringComparer.Ordinal).Select(name => (name, alias, isStatic)));
            usings.RemoveAll(entry => remove.Contains(entry.Name, StringComparer.Ordinal));
            for (var index = 0; index < usings.Count; index++)
                if (update.Contains(usings[index].Name, StringComparer.Ordinal))
                {
                    var entry = usings[index];
                    usings[index] = (entry.Name, alias ?? entry.Alias, isStatic ?? entry.IsStatic);
                }

            string[] ReadNames(string name) => Split(Expand((string?)item.Attribute(name), values)).ToArray();
            string? ReadMetadata(string name) =>
                (item.Elements(name).LastOrDefault(metadata => Matches(metadata, values))?.Value
                    ?? (string?)item.Attribute(name)) is { } value ? Expand(value, values) : null;
        }

        return string.Join(Environment.NewLine, usings.Distinct().Select(static entry =>
        {
            var prefix = !string.IsNullOrEmpty(entry.Alias) ? $"{entry.Alias} = "
                : string.Equals(entry.IsStatic, "true", StringComparison.OrdinalIgnoreCase) ? "static " : string.Empty;
            return $"global using {prefix}global::{entry.Name};";
        }));
    }

    private static string? FindBuildFile(string directory, string fileName)
    {
        for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
        {
            var path = Path.Combine(current.FullName, fileName);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static string? GetProperty(IEnumerable<XElement> inputs, string name) =>
        inputs.Where(static group => group.Name == "PropertyGroup" && group.Attribute("Condition") is null)
            .SelectMany(group => group.Elements(name)).LastOrDefault(static property => property.Attribute("Condition") is null)?.Value.Trim();

    private static ProjectInputs ReadProjectInputs(string projectPath, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(projectPath)!;
        var imports = new HashSet<string>(PathComparer);
        var buildFiles = new HashSet<string>(PathComparer);
        var inputs = new[] { FindBuildFile(directory, "Directory.Build.props"), projectPath,
                FindBuildFile(directory, "Directory.Build.targets") }.OfType<string>()
            .SelectMany(file => ReadBuildElements(file, directory, imports, buildFiles, cancellationToken)).ToArray();
        if (FindBuildFile(directory, "Directory.Packages.props") is { } packages) buildFiles.Add(packages);
        var propertyGroups = inputs.Where(static input => input.Name == "PropertyGroup").ToArray();
        var itemGroups = inputs.Where(static input => input.Name == "ItemGroup").ToArray();
        var relevantProperties = FindRelevantProperties(propertyGroups, itemGroups);
        if (inputs.Any(input => input.Name.LocalName is "Choose" or "Target"
            && input.Descendants().Any(item => IsCompilerItem(item)
                || item.Name.LocalName is "TargetFramework" or "TargetFrameworks"
                || relevantProperties.Contains(item.Name.LocalName))))
            throw new InvalidOperationException("The authoring project changes compiler inputs in a build target or conditional block that cannot be read safely.");

        return new(projectPath, directory, propertyGroups, itemGroups, relevantProperties, buildFiles);
    }

    private static IEnumerable<XElement> ReadBuildElements(string path, string projectDirectory,
        HashSet<string> imports, HashSet<string> buildFiles, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!imports.Add(path)) throw new InvalidOperationException("The authoring project contains a circular build import.");
        buildFiles.Add(path);
        var currentDirectory = Path.GetDirectoryName(path)!;
        try
        {
            foreach (var element in XDocument.Load(path).Root!.Elements())
            {
                if (element.Name == "Import" || element.Name == "ImportGroup")
                {
                    if (element.Name == "ImportGroup" && !ImportIsActive(element)) continue;
                    var entries = element.Name == "Import" ? [element] : element.Elements("Import").ToArray();
                    foreach (var import in entries.Where(ImportIsActive))
                    {
                        var project = ReadLocalPath((string?)import.Attribute("Project") ?? string.Empty);
                        foreach (var child in ReadBuildElements(project, projectDirectory, imports, buildFiles, cancellationToken))
                            yield return child;
                    }
                    continue;
                }

                yield return element;
            }
        }
        finally
        {
            imports.Remove(path);
        }

        bool ImportIsActive(XElement import)
        {
            if (import.Attribute("Condition") is not { Value: var condition }) return true;
            var exists = Regex.Match(condition, @"^\s*Exists\('([^']+)'\)\s*$", RegexOptions.IgnoreCase);
            if (exists.Success) return File.Exists(ReadLocalPath(exists.Groups[1].Value));
            throw new InvalidOperationException($"Cannot determine the active authoring project import '{condition}'.");
        }

        string ReadLocalPath(string importPath)
        {
            var resolved = importPath.Replace("$(MSBuildThisFileDirectory)", currentDirectory + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)
                .Replace("$(MSBuildProjectDirectory)", projectDirectory, StringComparison.OrdinalIgnoreCase);
            if (resolved.Length == 0 || resolved.Contains("$(", StringComparison.Ordinal) || HasWildcard(resolved))
                throw new InvalidOperationException($"Cannot resolve the authoring project import '{importPath}'.");
            return Path.GetFullPath(resolved, currentDirectory);
        }
    }

    private static IEnumerable<string> ReadReferences(ProjectInputs project, string configuration, string framework,
        Dictionary<string, ProjectInputs> projectReferences, Dictionary<string, SourceInventory> discovery,
        List<string> warnings, CancellationToken cancellationToken)
    {
        // Prefer declared compile references over assemblies the Recorder process happens to have loaded.
        var assetsPath = Path.Combine(project.Directory, "obj", "project.assets.json");
        if (File.Exists(assetsPath))
        {
            var assetsStamp = File.GetLastWriteTimeUtc(assetsPath);
            var assetsAreCurrent = project.BuildFiles.All(file => File.GetLastWriteTimeUtc(file) <= assetsStamp);
            using var assets = JsonDocument.Parse(File.ReadAllText(assetsPath));
            var root = assets.RootElement;
            if (root.GetProperty("targets").TryGetProperty(framework, out var target))
            {
                var libraries = root.GetProperty("libraries");
                var packageRoots = root.GetProperty("packageFolders").EnumerateObject().Select(static folder => folder.Name).ToArray();
                foreach (var library in target.EnumerateObject())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!library.Value.TryGetProperty("compile", out var compile)) continue;
                    var info = libraries.GetProperty(library.Name);
                    var path = info.GetProperty("path").GetString()!;
                    var isProject = info.GetProperty("type").GetString() == "project";
                    foreach (var file in compile.EnumerateObject())
                    {
                        if (!file.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!isProject)
                        {
                            foreach (var packageRoot in packageRoots) yield return Path.Combine(packageRoot, path, file.Name);
                            continue;
                        }

                        var projectPath = Path.GetFullPath(path, project.Directory);
                        var projectObj = Path.Combine(Path.GetDirectoryName(projectPath)!, "obj", configuration);
                        var fileName = Path.GetFileName(file.Name);
                        var direct = Path.Combine(projectObj, framework, "ref", fileName);
                        var reference = File.Exists(direct) ? direct : null;
                        if (reference is null && Directory.Exists(projectObj))
                        {
                            var compatible = Directory.EnumerateDirectories(projectObj)
                                .Select(build => Path.Combine(build, "ref", fileName)).Where(File.Exists).Take(2).ToArray();
                            if (compatible.Length == 1) reference = compatible[0];
                        }

                        if (assetsAreCurrent && reference is not null && IsFreshProjectReference(projectPath, reference,
                                configuration, projectReferences, discovery, cancellationToken))
                            yield return reference;
                        else
                            warnings.Add($"Rebuild the local project reference '{Path.GetFileName(projectPath)}' in {configuration}: its compiler inputs could not be verified against the reference assembly.");
                    }
                }
            }
        }

        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location);
        foreach (var path in (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            if (PathComparer.Equals(Path.GetDirectoryName(path), runtime)) yield return path;
    }

    private static bool IsFreshProjectReference(string projectPath, string reference, string configuration,
        Dictionary<string, ProjectInputs> projects, Dictionary<string, SourceInventory> discovery,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!projects.TryGetValue(projectPath, out var project))
                projects.Add(projectPath, project = ReadProjectInputs(projectPath, cancellationToken));
            if (!discovery.TryGetValue(project.Directory, out var sources))
                discovery.Add(project.Directory, sources = InventorySources(project.Directory, cancellationToken));

            var buildDirectory = Path.GetDirectoryName(Path.GetDirectoryName(reference))!;
            var values = EvaluateProperties(project, configuration, Path.GetFileName(buildDirectory));
            var compileItems = ReadCompileItems(project, values, sources.Files);
            var lastInputWrite = sources.LastDirectoryWrite;
            var assetsPath = Path.Combine(project.Directory, "obj", "project.assets.json");
            foreach (var input in project.BuildFiles.Concat(compileItems.Keys).Append(assetsPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(input)) return false;
                var stamp = File.GetLastWriteTimeUtc(input);
                if (stamp > lastInputWrite) lastInputWrite = stamp;
            }

            if (File.GetLastWriteTimeUtc(reference) >= lastInputWrite) return true;

            // MSBuild can retain an identical published ref across a source rebuild. Its fresh
            // intermediate image is evidence only when it is the very same reference surface.
            var intermediate = Path.Combine(buildDirectory, "refint", Path.GetFileName(reference));
            if (!File.Exists(intermediate) || File.GetLastWriteTimeUtc(intermediate) < lastInputWrite) return false;
            using var published = File.OpenRead(reference);
            using var rebuilt = File.OpenRead(intermediate);
            return published.Length == rebuilt.Length && SHA256.HashData(published).SequenceEqual(SHA256.HashData(rebuilt));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException
            or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private static SourceInventory InventorySources(string directory, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var mostRecentDirectoryWrite = DateTime.MinValue;
        var remaining = new Stack<DirectoryInfo>();
        remaining.Push(new DirectoryInfo(directory));
        while (remaining.TryPop(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Directory writes also invalidate a ref when a source was removed or moved.
            if (folder.LastWriteTimeUtc > mostRecentDirectoryWrite) mostRecentDirectoryWrite = folder.LastWriteTimeUtc;
            files.AddRange(folder.EnumerateFiles("*.cs").Select(static file => file.FullName));
            foreach (var child in folder.EnumerateDirectories())
                if ((child.Attributes & FileAttributes.ReparsePoint) == 0 && !child.Name.StartsWith('.')
                    && !child.Name.Equals("bin", StringComparison.OrdinalIgnoreCase)
                    && !child.Name.Equals("obj", StringComparison.OrdinalIgnoreCase)) remaining.Push(child);
        }
        return new(files, mostRecentDirectoryWrite);
    }

    private sealed record ProjectInputs(string Path, string Directory, XElement[] PropertyGroups, XElement[] ItemGroups,
        HashSet<string> RelevantProperties, HashSet<string> BuildFiles);

    private sealed record SourceInventory(IReadOnlyCollection<string> Files, DateTime LastDirectoryWrite);

    private static void AddFrameworkDefines(string target, HashSet<string> defines)
    {
        var parts = target.Split('-', 2);
        if (!parts[0].StartsWith("net", StringComparison.Ordinal) || !Version.TryParse(parts[0][3..], out var version)) return;
        defines.Add("NET");
        defines.Add("NETCOREAPP");
        defines.Add($"NET{version.Major}_{version.Minor}");
        for (var major = 5; major <= version.Major; major++) defines.Add($"NET{major}_0_OR_GREATER");
        defines.UnionWith(["NETCOREAPP1_0_OR_GREATER", "NETCOREAPP1_1_OR_GREATER", "NETCOREAPP2_0_OR_GREATER",
            "NETCOREAPP2_1_OR_GREATER", "NETCOREAPP2_2_OR_GREATER", "NETCOREAPP3_0_OR_GREATER", "NETCOREAPP3_1_OR_GREATER"]);
        if (parts.Length > 1 && parts[1].StartsWith("windows", StringComparison.Ordinal))
        {
            defines.Add("WINDOWS");
            var platform = parts[1]["windows".Length..];
            var platformDefine = "WINDOWS" + (platform.Length == 0 ? "7.0" : platform).Replace('.', '_');
            defines.Add(platformDefine);
            defines.Add("WINDOWS7_0_OR_GREATER");
            defines.Add(platformDefine + "_OR_GREATER");
        }
    }

    private static bool IsSetting(IReadOnlyDictionary<string, string> values, string name, string expected) =>
        string.Equals(values.GetValueOrDefault(name), expected, StringComparison.OrdinalIgnoreCase);

    private static bool Matches(XElement element, IReadOnlyDictionary<string, string> values)
    {
        if (element.Attribute("Condition") is not { Value: var condition }) return true;
        var expression = Expand(condition, values);
        var comparison = Regex.Match(expression, @"^\s*'([^']*)'\s*(==|!=)\s*'([^']*)'\s*$");
        if (!comparison.Success)
            throw new InvalidOperationException($"Cannot determine the active authoring project condition '{condition}'.");
        var equal = string.Equals(comparison.Groups[1].Value, comparison.Groups[3].Value, StringComparison.OrdinalIgnoreCase);
        return comparison.Groups[2].Value == "==" ? equal : !equal;
    }

    private static string Expand(string? value, IReadOnlyDictionary<string, string> values)
    {
        var expanded = PropertyReference.Replace(value ?? string.Empty, property =>
            values.TryGetValue(property.Groups[1].Value, out var resolved) ? resolved
                : throw new InvalidOperationException($"Cannot verify compiler inputs: property '{property.Groups[1].Value}' is unresolved."));
        if (expanded.Contains("$(", StringComparison.Ordinal) || expanded.Contains("@(", StringComparison.Ordinal)
            || expanded.Contains("%(", StringComparison.Ordinal))
            throw new InvalidOperationException("Cannot verify compiler inputs that use an unsupported MSBuild expression.");
        return expanded;
    }

    private static string[] Split(string? value) =>
        (value ?? string.Empty).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static bool HasWildcard(string pattern) => pattern.Contains('*') || pattern.Contains('?');

    private static bool MatchAny(string directory, string file, IReadOnlyList<string> patterns)
    {
        foreach (var pattern in patterns)
        {
            if (!HasWildcard(pattern))
            {
                if (PathComparer.Equals(Path.GetFullPath(pattern, directory), file)) return true;
                continue;
            }
            var regex = Regex.Escape(pattern.Replace('\\', '/')).Replace(@"\*\*/", "(?:.*/)?")
                .Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
            if (Regex.IsMatch(Path.GetRelativePath(directory, file).Replace('\\', '/'), "^" + regex + "$",
                    OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None))
                return true;
        }
        return false;
    }
}
