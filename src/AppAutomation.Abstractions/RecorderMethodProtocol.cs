using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AppAutomation.Abstractions;

// Data only: no assembly loading, evaluation or command line supplied by a recording.
internal sealed record RecorderMethodId(string ProjectKey, string ScenarioType, string DeclaringAssembly,
    string DeclaringType, string Name, string? StaticReceiver, bool ReturnsTask)
{
    private static readonly HashSet<string> ExcludedAttributes = new(StringComparer.Ordinal)
    {
        "Test", "TestCase", "TestCaseSource", "TestMethod", "DataTestMethod", "Fact", "Theory",
        "TestTemplate", "Before", "After", "BeforeEvery", "AfterEvery", "SetUp", "TearDown",
        "OneTimeSetUp", "OneTimeTearDown", "TestInitialize", "TestCleanup", "ClassInitialize",
        "ClassCleanup", "AssemblyInitialize", "AssemblyCleanup"
    };

    internal static bool IsTestAttribute(string name) =>
        ExcludedAttributes.Contains(name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name);
}

internal sealed record RecorderRunRequest(Guid Attempt, RecorderMethodId Method, int ProcessId,
    long StartedUtcTicks, long Window, long Overlay, string ManifestHash);

internal sealed record RecorderRunMessage(Guid Attempt, string State, RecorderRunFailure? Failure = null);

internal sealed record RecorderRunManifest(int Protocol, string Configuration, RecorderMethodId[] Methods,
    Dictionary<string, string> Inputs, Dictionary<string, string> Runtime)
{
    internal const int Version = 1;
    internal const string Suffix = ".recorder.json";
    internal const string SourceAttribute = "AppAutomation.Recorder.Inputs";

    internal static string ProjectKey(string file) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            OperatingSystem.IsWindows() ? file.ToUpperInvariant() : file)));

    internal static string Digest(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static RecorderRunManifest Load(string executable, string expectedHash)
    {
        var bytes = File.ReadAllBytes(executable + Suffix);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expectedHash, StringComparison.OrdinalIgnoreCase)
            || JsonSerializer.Deserialize<RecorderRunManifest>(bytes) is not { Protocol: Version, Methods.Length: > 0 } manifest
            || manifest.Methods.Distinct().Count() != manifest.Methods.Length)
            throw new InvalidDataException("Untrusted method host.");
        return manifest;
    }

    internal static IEnumerable<string> RuntimeFiles(string executable) =>
        Directory.EnumerateFiles(Path.GetDirectoryName(executable)!, "*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".runtimeconfig.dev.json", StringComparison.OrdinalIgnoreCase));

    internal void Verify(string executable, CancellationToken token)
    {
        if (!Runtime.ContainsKey(executable) || Inputs.Count == 0
            || RuntimeFiles(executable).Any(file => !Runtime.ContainsKey(file)))
            throw new InvalidDataException("The registered host changed.");
        foreach (var (file, hash) in Runtime.Concat(Inputs))
        {
            token.ThrowIfCancellationRequested();
            if (!string.Equals(Digest(file), hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Outdated build.");
        }
    }
}
