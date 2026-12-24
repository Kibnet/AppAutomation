using AppAutomation.Abstractions;
using AppAutomation.FlaUI;
using AppAutomation.Recorder.Avalonia;
using AppAutomation.TestHost.Avalonia;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

public sealed partial class DotnetDebugRecorderDesktopSmokeTests
{
    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderMethodHostDiscoversNewAdaptersOnlyAfterTrustedRebuild()
    {
        using var workspace = TemporaryDirectory.Create("RecorderDiscovery");
        var project = workspace.CreateDirectory("Authoring");
        var (host, hash) = await BuildIsolatedHost(workspace, project, program: DiscoveredHost,
            destinations: DiscoveryDestinations, configuration: "Debug");
        var manifest = RecorderRunManifest.Load(host, hash);
        await Assert.That(manifest.Configuration).IsEqualTo("Debug");
        await VerifyDiscoveredMethods(manifest, "Contacts", "Create", "Update");
        var runner = new LocalMethodRunner(new(host, hash), project);
        var method = (await runner.ReadMethodsAsync(default)).First();
        var requests = 0;
        (nint, nint) Confirm() { requests++; return default; }
        await runner.RunAsync(method, Confirm, default);
        await Assert.That(requests).IsEqualTo(1);

        var directory = Path.Combine(workspace.FullPath, "Host");
        // A new destination and its adapter, without modifying Program.cs or its registration.
        await File.WriteAllTextAsync(Path.Combine(project, "Delete.cs"), """
            namespace DotnetDebug.AppAutomation.Authoring.Tests.Live;
            public partial class DeleteTests<T,U> : Sample.OrdersBase<T,U> {}
            """);
        await File.WriteAllTextAsync(Path.Combine(directory, "LiveDelete.cs"), """
            sealed class LiveDelete : DotnetDebug.AppAutomation.Authoring.Tests.Live.DeleteTests<int,string>
            {
                public LiveDelete() => throw new InvalidOperationException("Description must not create scenarios.");
            }
            """);
        await runner.RunAsync(method, Confirm, default);
        await Assert.That(requests).IsEqualTo(1);
        var (_, newHash) = await BuildAndDescribeHost(directory, "Debug");
        await Assert.That(async () => { await runner.ReadMethodsAsync(default); }).Throws<InvalidDataException>();
        await VerifyDiscoveredMethods(RecorderRunManifest.Load(host, newHash), "Contacts", "Create", "Update", "Delete");
        var updated = new LocalMethodRunner(new(host, newHash), project);
        await updated.RunAsync(method, Confirm, default);
        await Assert.That(requests).IsEqualTo(2);

        // Replacing an adapter assembly invalidates trust even when its authoring inputs are unchanged.
        await File.AppendAllTextAsync(Path.ChangeExtension(host, ".dll"), "changed");
        await updated.RunAsync(method, Confirm, default);
        await Assert.That(requests).IsEqualTo(2);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderMethodHostRestrictsDiscoveredAdaptersToTheExplicitSubset()
    {
        using var workspace = TemporaryDirectory.Create("RecorderSubset");
        var project = workspace.CreateDirectory("Authoring");
        var (host, hash) = await BuildIsolatedHost(workspace, project, program: SubsetHost, destinations: DiscoveryDestinations);
        var manifest = RecorderRunManifest.Load(host, hash);
        await Assert.That(manifest.Configuration).IsEqualTo("Release");
        await VerifyDiscoveredMethods(manifest, "Create", "Contacts");
        await Assert.That(() => RecorderRunManifest.Load(host, new string('0', 64))).Throws<InvalidDataException>();

        // A trusted runtime path alone does not permit mixing Debug destinations into a Release host.
        await RunToolAsync("dotnet", "build", project, "-c", "Debug", "--no-restore", "-v:q");
        const string assembly = "DotnetDebug.AppAutomation.Authoring.dll";
        File.Copy(Path.Combine(project, "bin", "Debug", "net10.0", assembly),
            Path.Combine(Path.GetDirectoryName(host)!, assembly), overwrite: true);
        await Assert.That(async () => { await RunToolAsync(host, "--describe"); }).Throws<InvalidOperationException>();
    }

    private static async Task VerifyDiscoveredMethods(RecorderRunManifest manifest, params string[] destinations)
    {
        var expected = destinations.SelectMany(target => (target == "Contacts"
                ? new[] { "OpenWorkspace" }
                : new[] { "OpenWorkspace", "CreateEmpty", "CreateWithItem" })
            .Select(name => ($"DotnetDebug.AppAutomation.Authoring.Tests.Live.{target}Tests`2", name))).ToHashSet();
        await Assert.That(manifest.Methods.Length).IsEqualTo(expected.Count);
        await Assert.That(expected.SetEquals(manifest.Methods.Select(method => (method.ScenarioType, method.Name)))).IsTrue();
    }

    private const string DiscoveryDestinations = """
        using AppAutomation.Abstractions;
        using Sample;
        namespace Sample
        {
            public sealed class TestMethodAttribute : Attribute {}
            public sealed class SetUpAttribute : Attribute {}
            public abstract class CommonBase<T,U>
            {
                protected const string DesktopUiConstraint = "DesktopUi";
                public Action<int> Calculate { get; set; } = null!;
                [RecorderMethod] protected void OpenWorkspace() => Calculate(1);
                [RecorderMethod, TestMethod] public void TestStep() => throw new Exception();
                [RecorderMethod, SetUp] public void Setup() => throw new Exception();
                [RecorderMethod] public virtual void Virtual() => throw new Exception();
                [RecorderMethod] public void RequiresArgument(int value) => throw new Exception();
                protected void NotGranted() => throw new Exception();
            }
            public abstract class OrdersBase<T,U> : CommonBase<T,U>
            {
                [RecorderMethod] protected void CreateEmpty() => Calculate(2);
                protected static void CreateWithItem() {}
            }
        }
        namespace DotnetDebug.AppAutomation.Authoring.Tests.Live
        {
            public partial class CreateTests<T,U> : OrdersBase<T,U> {}
            public partial class UpdateTests<T,U> : OrdersBase<T,U> {}
            public partial class ContactsTests<T,U> : CommonBase<T,U>
            {
                public global::DotnetDebug.AppAutomation.Authoring.Pages.MainWindowPage Page { get; set; } = null!;
            }
            public partial class HiddenTests<T,U> : CommonBase<T,U>
            {
                public new void OpenWorkspace() => throw new Exception();
            }
        }
        """;

    private const string DiscoveredHost = HostUsings + """
        return await new RecorderMethodHost()
            .RegisterScenarios<CommonBase<int,string>>(typeof(Program).Assembly,
                (s,d,f) => WithPage(s,d,f,s switch { LiveCreate => 10, LiveUpdate => 20, LiveContacts => 30, _ => 40 }))
            .Allow(typeof(CommonBase<,>), "OpenWorkspace")
            .Allow(typeof(OrdersBase<,>), "CreateWithItem")
            .RunAsync(args);
        """ + BorrowedPageFactory + LiveAdapters;

    private const string SubsetHost = HostUsings + """
        static Task Bind(CommonBase<int,string> scenario, DesktopAppSession desktop, Func<Task> invoke)
            => throw new InvalidOperationException("Description must not call a page factory.");
        var host = new RecorderMethodHost();
        foreach (var invalid in new[] { typeof(Duplicate), typeof(WrongBranch), typeof(Abstract), typeof(Open<>), typeof(NoDefault) })
        {
            try
            {
                host.RegisterScenarios<CommonBase<int,string>>(new[] { typeof(LiveCreate), invalid }, Bind);
                return 1;
            }
            catch (ArgumentException) {}
        }
        // LiveCreate must not have leaked into the registry on a failed registration.
        return await host.RegisterScenarios<CommonBase<int,string>>(
                new[] { typeof(LiveCreate), typeof(LiveContacts), typeof(LiveCreate) }, Bind)
            .Allow(typeof(OrdersBase<,>), "CreateWithItem")
            .RunAsync(args);
        sealed class Duplicate : CreateTests<int,string> {}
        """ + LiveAdapters;

    private const string LiveAdapters = """
        sealed class LiveCreate : CreateTests<int,string> {}
        sealed class LiveUpdate : UpdateTests<int,string> {}
        sealed class LiveContacts : ContactsTests<int,string> {}
        sealed class LiveHidden : HiddenTests<int,string> {}
        sealed class WrongBranch : CreateTests<string,int> {}
        abstract class Abstract : CreateTests<int,string> {}
        sealed class Open<T> : CreateTests<int,string> {}
        sealed class NoDefault : CreateTests<int,string> { public NoDefault(int value) {} }
        """;
}
