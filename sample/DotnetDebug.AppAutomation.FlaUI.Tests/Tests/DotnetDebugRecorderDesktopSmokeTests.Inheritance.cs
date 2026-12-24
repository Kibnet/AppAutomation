using System.Text.Json;
using System.Xml.Linq;
using AppAutomation.Abstractions;
using AppAutomation.FlaUI;
using AppAutomation.FlaUI.Session;
using AppAutomation.Recorder.Avalonia;
using AppAutomation.Recorder.Avalonia.SourceScanning;
using AppAutomation.TestHost.Avalonia;
using DotnetDebug.AppAutomation.Authoring.Tests.UIAutomationTests;
using DotnetDebug.AppAutomation.FlaUI.Tests.Infrastructure;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

public sealed partial class DotnetDebugRecorderDesktopSmokeTests
{
    [Test]
    public async Task RecorderMethodHostDoesNotGrantHiddenMethodsOrLifecycleHooks()
    {
        var open = typeof(Helpers<,>);
        var declaration = RecorderMethodDeclaration.Marked(open).Single();
        await Assert.That(declaration).IsEqualTo(RecorderMethodDeclaration.Find(open, "Run"));
        System.Reflection.MethodInfo? Bind(Type target, Type implementation) =>
            RecorderMethodDeclaration.Bind(target, target.BaseType!, implementation, declaration);

        await Assert.That(Bind(typeof(Hidden), typeof(Hidden))).IsNull();
        await Assert.That(Bind(typeof(Optional), typeof(Optional))).IsNull();
        await Assert.That(Bind(typeof(Variadic), typeof(Variadic))).IsNull();
        var adapter = new Adapter();
        var exact = Bind(typeof(Required), typeof(Adapter));
        exact!.Invoke(adapter, null);
        await Assert.That(adapter.Count).IsEqualTo(1);
        await Assert.That(exact.DeclaringType).IsEqualTo(typeof(Helpers<int, string>));
        var host = new RecorderMethodHost();
        await Assert.That(() => host.Allow(open, "TestStep")).Throws<ArgumentException>();
        await Assert.That(() => host.Allow(open, "Setup")).Throws<ArgumentException>();

        var target = typeof(MainWindowScenariosBase<>);
        host.Register<MainWindowFlaUiRuntimeTests>(target, (_, _, _) => throw new InvalidOperationException());
        await Assert.That(() => host.Register<MainWindowFlaUiRuntimeTests>(
            target, (_, _, _) => throw new InvalidOperationException())).Throws<ArgumentException>();
        await Assert.That(() => host.Register<MainWindowFlaUiRuntimeTests>(
            open, (_, _, _) => throw new InvalidOperationException())).Throws<ArgumentException>();
        await Assert.That(() => new RecorderMethodHost().Register<Adapter>(
            typeof(Required), (_, _, _) => throw new InvalidOperationException())).Throws<InvalidDataException>();
    }

    [AttributeUsage(AttributeTargets.Method)]
    private sealed class TestMethodAttribute : Attribute;
    [AttributeUsage(AttributeTargets.Method)]
    private sealed class SetUpAttribute : Attribute;

    private static class Foreign
    {
        [AttributeUsage(AttributeTargets.Method)]
        public sealed class RecorderMethodAttribute : Attribute;
    }

    private class Helpers<T,U>
    {
        public int Count { get; private set; }
        [RecorderMethod] protected void Run() => Count++;
        protected void UnexpectedCall() => throw new InvalidOperationException(GetType().Name);
        [RecorderMethod] protected void UnexpectedCall(int value = 0) => UnexpectedCall();
        [RecorderMethod] protected void UnexpectedCall<TValue>() => UnexpectedCall();
        [RecorderMethod, TestMethod] public void TestStep() => UnexpectedCall();
        [RecorderMethod, SetUp] public void Setup() => UnexpectedCall();
        [RecorderMethod] public virtual void Virtual() => UnexpectedCall();
        [Foreign.RecorderMethod] public void WrongMarker() => UnexpectedCall();
    }

    private sealed class Hidden : Helpers<int, string> { public new void Run() => UnexpectedCall(); }
    private sealed class Optional : Helpers<int, string> { public void Run(int x = 0) => UnexpectedCall(); }
    private sealed class Variadic : Helpers<int, string> { public void Run(params int[] x) => UnexpectedCall(); }
    private class Required : Helpers<int, string> { public void Run(int x) => UnexpectedCall(); }
    private sealed class Adapter : Required { public new void Run() => UnexpectedCall(); }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public async Task RecorderMethodHostDistributesOnlyInheritedPermissionsAndChecksIntermediateInputs()
    {
        using var workspace = TemporaryDirectory.Create("RecorderInheritance");
        var project = workspace.CreateDirectory("Authoring");
        var (host, hash) = await BuildIsolatedHost(workspace, project, multiple: true);
        var runner = new LocalMethodRunner(new(host, hash), project);
        var registered = await runner.ReadMethodsAsync(CancellationToken.None);
        var scanner = new AuthoringProjectScanner();
        var output = Path.Combine(project, "Recorded", "Live");
        AuthoringMethodCatalog Catalog(string target) => scanner.ScanMethods(new AuthoringTargetConfiguration(
            project, output, output, "DotnetDebug.AppAutomation.Authoring.Pages", "MainWindowPage",
            "DotnetDebug.AppAutomation.Authoring.Tests.Live", target, 2, null, "Example", "DotnetDebug"),
            CancellationToken.None);

        using var description = JsonDocument.Parse(await File.ReadAllBytesAsync(host + ".recorder.json"));
        var methods = description.RootElement.GetProperty("Methods").EnumerateArray().ToArray();
        await Assert.That(methods.Length).IsEqualTo(7);
        foreach (var target in new[] { "CreateTests", "UpdateTests", "ContactsTests" })
        {
            var name = $"DotnetDebug.AppAutomation.Authoring.Tests.Live.{target}`2";
            var entries = methods.Where(entry => entry.GetProperty("ScenarioType").GetString() == name).ToArray();
            var catalog = Catalog(target);
            await Assert.That(catalog.Error).IsNull();
            var choices = catalog.Choices.Select(choice => choice.Reference).Where(registered.Contains).ToArray();
            await Assert.That(choices.Length).IsEqualTo(entries.Length);
            var common = entries.Single(item => item.GetProperty("Name").GetString() == "OpenWorkspace");
            var contacts = target == "ContactsTests";
            await Assert.That(common.GetProperty("DeclaringAssembly").GetString()).IsEqualTo("Common");
            await Assert.That(common.GetProperty("DeclaringType").GetString()).IsEqualTo(
                contacts ? "global::Sample.CommonBase<global::Sample.Container<T>.Item<string>, U[]>"
                    : "global::Sample.CommonBase<U, T>");
            await Assert.That(entries.Length).IsEqualTo(contacts ? 1 : 3);
            if (contacts) continue;
            var order = entries.Single(item => item.GetProperty("Name").GetString() == "CreateEmpty");
            await Assert.That(order.GetProperty("DeclaringType").GetString()).IsEqualTo("global::Sample.OrdersBase<T, U>");
            var other = entries.Single(item => item.GetProperty("Name").GetString() == "CreateWithItem");
            await Assert.That(other.GetProperty("StaticReceiver").GetString())
                .IsEqualTo($"global::DotnetDebug.AppAutomation.Authoring.Tests.Live.{target}<T, U>");
        }

        var inputs = description.RootElement.GetProperty("Inputs").EnumerateObject().Select(entry => entry.Name).ToArray();
        var middle = inputs.Single(path => Path.GetFileName(path) == "Middle.cs");
        await Assert.That(inputs.Count(path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))).IsEqualTo(3);
        var requests = 0;
        (nint, nint) Confirm() { requests++; return default; }
        var method = registered.First();
        await runner.RunAsync(method, Confirm, default);
        await Assert.That(requests).IsEqualTo(1);
        var added = Path.Combine(Path.GetDirectoryName(middle)!, "Added.cs");
        await File.WriteAllTextAsync(added, "// new intermediate source");
        await runner.RunAsync(method, Confirm, default);
        File.Delete(added);
        await File.AppendAllTextAsync(middle, """

            public partial class OrdersBase<T,U>
            {
                [RecorderMethod] protected System.Threading.Tasks.Task ExtraAsync() =>
                    throw new System.InvalidOperationException("Describing a host must not execute a helper.");
            }
            """);
        await runner.RunAsync(method, Confirm, default);
        await Assert.That(requests).IsEqualTo(1);
        await Assert.That(async () => { await RunToolAsync(host, "--describe"); }).Throws<InvalidOperationException>();

        // Only the base class changed. Rebuild the same host without editing its registration.
        await RunToolAsync("dotnet", "build", project, "-c", "Debug", "--no-restore", "-v:q");
        await RunToolAsync("dotnet", "build", Path.Combine(workspace.FullPath, "Host"), "-c", "Release", "--no-restore", "-v:q");
        var updatedHash = (await RunToolAsync(host, "--describe")).Trim();
        await Assert.That(async () => { await runner.ReadMethodsAsync(default); }).Throws<InvalidDataException>();
        var updated = new LocalMethodRunner(new(host, updatedHash), project);
        var after = await updated.ReadMethodsAsync(default);
        RecordedMethodReference Extra(string target) =>
            Catalog(target).Choices.Single(choice => choice.Name == "ExtraAsync").Reference;
        var expected = new[] { Extra("CreateTests"), Extra("UpdateTests") };
        await Assert.That(Catalog("ContactsTests").Choices.Any(choice => choice.Name == "ExtraAsync")).IsFalse();
        await Assert.That(after.SetEquals(registered.Concat(expected))).IsTrue();
        await updated.RunAsync(expected[0], Confirm, default);
        await Assert.That(requests).IsEqualTo(2);
    }

    [Test]
    [NotInParallel(DesktopUiConstraint)]
    public Task RecorderRunsInheritedMethodsAfterSwitchingDestinationsInOneWindow() =>
        RunInheritedMethodsInOneWindow(automatic: false, "Release");

    [Test]
    [Arguments("Debug")]
    [Arguments("Release")]
    [NotInParallel(DesktopUiConstraint)]
    public Task RecorderRunsDiscoveredMethodsAfterSwitchingDestinationsInOneWindow(string configuration) =>
        RunInheritedMethodsInOneWindow(automatic: true, configuration);

    private static async Task RunInheritedMethodsInOneWindow(bool automatic, string configuration)
    {
        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        using var workspace = TemporaryDirectory.Create("RecorderSwitch");
        var project = workspace.CreateDirectory("Authoring");
        var (host, fingerprint) = automatic
            ? await BuildIsolatedHost(workspace, project, program: DiscoveredHost, destinations: DiscoveryDestinations,
                configuration: configuration)
            : await BuildIsolatedHost(workspace, project, multiple: true);
        var manifest = RecorderRunManifest.Load(host, fingerprint);
        await Assert.That(manifest.Configuration).IsEqualTo(configuration);
        var output = Path.Combine(project, "Recorded");
        var options = CreateInteractiveRecorderLaunchOptions(project, output);
        var environment = (Dictionary<string, string?>)options.EnvironmentVariables;
        environment["APPAUTOMATION_METHOD_HOST"] = host;
        environment["APPAUTOMATION_METHOD_HOST_SHA256"] = fingerprint;
        using var session = DesktopAppSession.Launch(options);
        using var automation = new UIA3Automation();
        var conditions = automation.ConditionFactory;
        foreach (var (operation, method, result) in new[]
        {
            ("Create", "OpenWorkspace", 11), ("Create", "CreateEmpty", 12),
            ("Update", "OpenWorkspace", 21), ("Update", "CreateEmpty", 22),
            ("Contacts", "OpenWorkspace", 31)
        })
        {
            var (overlay, save) = await RecordMethodAndContinue(session, automation, method, result, (window, wait) =>
            {
                var operations = FindElement(window, session, "RecorderScenarioDestination").AsComboBox();
                var entity = FindElement(window, session, "RecorderScenarioEntity").AsTextBox();
                UiWait.Until(() => entity.IsEnabled, enabled => enabled, wait, "Destination selection is disabled.");
                if (entity.Text != "Live")
                {
                    FindElement(window, session, "RecorderScenarioEntityOpen").AsButton().Invoke();
                    UiWait.Until(() => window.FindFirstDescendant(conditions.ByName("Live").And(
                            conditions.ByControlType(global::FlaUI.Core.Definitions.ControlType.Button))),
                        button => button is { IsOffscreen: false }, wait, "Live entity not found.")!.AsButton().Invoke();
                }
                UiWait.Until(() => operations.IsEnabled, enabled => enabled, wait, "Operations not loaded.");
                var name = FindElement(window, session, "RecorderScenarioName").AsTextBox();
                if (name.Text != operation) operations.Select(operation);
                var record = FindElement(window, session, "RecordButton").AsButton();
                UiWait.Until(() => name.Text == operation && record.IsEnabled, ready => ready, wait, "Wrong destination.");
                record.Invoke();
                UiWait.Until(() => record.Name == "Stop" && record.IsEnabled, ready => ready, wait, "Not recording.");
            });
            if (operation != "Contacts")
            {
                overlay.FindFirstDescendant(conditions.ByName("Clear"))!.AsButton().Invoke();
                continue;
            }

            save.Invoke();
            var file = await WaitForScenarioFileAsync(Path.Combine(output, "Live"), operation,
                patternOverride: "ContactsTests.RecorderScenarios.g.cs");
            var source = await File.ReadAllTextAsync(file);
            await Assert.That(source.Split("OpenWorkspace();").Length).IsEqualTo(2);
            await Assert.That(source).DoesNotContain("CalculateButton");
            await Assert.That(source).Contains("7 5");
            await RunToolAsync("dotnet", "build", project, "-c", configuration, "--no-restore", "-v:q");
        }
    }

    // Separate projects exercise both generic substitution and the intermediate assembly's inputs.
    private static void AddMethodDestinations(TemporaryDirectory workspace, string project, XDocument authoring, string import)
    {
        string Reference(string assembly, string code, string dependency)
        {
            var directory = workspace.CreateDirectory(assembly);
            var file = Path.Combine(directory, assembly + ".csproj");
            new XDocument(new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                new XElement("PropertyGroup", new XElement("TargetFramework", "net10.0")),
                new XElement("ItemGroup",
                    new XElement("ProjectReference", new XAttribute("Include", dependency))),
                new XElement("Import", new XAttribute("Project", import)))).Save(file);
            File.WriteAllText(Path.Combine(directory, assembly + ".cs"), code);
            return file;
        }

        var abstractions = authoring.Descendants("ProjectReference").Attributes("Include")
            .Single(item => Path.GetFileName(item.Value) == "AppAutomation.Abstractions.csproj").Value;
        var common = Reference("Common", """
            using AppAutomation.Abstractions;
            namespace Sample;
            public class Container<T> { public class Item<U> {} }
            public class CommonBase<T,U>
            {
                protected const string DesktopUiConstraint = "DesktopUi";
                public System.Action<int> Calculate { get; set; }
                [RecorderMethod] protected void OpenWorkspace() => Calculate(1);
            }
            """, abstractions);
        var middle = Reference("Middle", """
            using AppAutomation.Abstractions;
            namespace Sample;
            public partial class OrdersBase<T,U> : CommonBase<U,T>
            {
                [RecorderMethod] protected void CreateEmpty() => Calculate(2);
                protected static void CreateWithItem() {}
            }
            """, common);
        authoring.Root!.Add(new XElement("ItemGroup", new XElement("ProjectReference", new XAttribute("Include", middle))));
        File.WriteAllText(Path.Combine(project, "Destinations.cs"), """
            using Sample;
            namespace DotnetDebug.AppAutomation.Authoring.Tests.Live;
            public partial class CreateTests<T,U> : OrdersBase<T,U> {}
            public partial class UpdateTests<T,U> : OrdersBase<T,U> {}
            public partial class ContactsTests<T,U> : CommonBase<Container<T>.Item<string>, U[]>
            {
                public global::DotnetDebug.AppAutomation.Authoring.Pages.MainWindowPage Page { get; set; } = null!;
            }
            public partial class NotRegistered<T,U> : OrdersBase<T,U> {}
            """);
    }

    private const string HostUsings = """
        using AppAutomation.Abstractions;
        using AppAutomation.FlaUI;
        using AppAutomation.FlaUI.Session;
        using DotnetDebug.AppAutomation.Authoring.Tests.Live;
        using DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;
        using Sample;
        """;

    private const string MultipleDestinationHost = HostUsings + """
        return await new RecorderMethodHost()
            .Allow(typeof(CommonBase<,>), "OpenWorkspace")
            .Register<CreateTests<int, string>>(typeof(CreateTests<,>), (s,d,f) => WithPage(s,d,f,10))
            .Register<LiveUpdate>(typeof(UpdateTests<,>), (s,d,f) => WithPage(s,d,f,20))
            .Register<ContactsTests<string, int>>(typeof(ContactsTests<,>), (s,d,f) => WithPage(s,d,f,30))
            .Allow(typeof(OrdersBase<,>), "CreateWithItem")
            .Allow(typeof(CommonBase<,>), "OpenWorkspace")
            .RunAsync(args);

        """ + BorrowedPageFactory + """
        sealed class LiveUpdate : UpdateTests<int, string>
        {
            public new void OpenWorkspace() => throw new InvalidOperationException("Not the recorded helper.");
        }
        """;

    private const string BorrowedPageFactory = """
        static Task WithPage<T,U>(CommonBase<T,U> scenario, DesktopAppSession desktop, Func<Task> invoke, int offset)
        {
            var page = MainWindowFlaUiPageFactory.Create(desktop);
            scenario.Calculate = value =>
            {
                var number = offset + value;
                page.EnterText(p => p.NumbersInput, $"{number} {2 * number}");
                page.SelectComboItem(p => p.OperationCombo, "GCD");
                page.ClickButton(p => p.CalculateButton);
                page.WaitUntilNameEquals(p => p.ResultText, $"GCD = {number}");
            };
            return invoke();
        }

        """;
}
