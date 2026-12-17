using System.Security;
using System.Text.Json;
using AppAutomation.Abstractions;
using AppAutomation.Recorder.Avalonia.CodeGeneration;
using AppAutomation.Recorder.Avalonia.SourceScanning;
using AppAutomation.Recorder.Avalonia.UI;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Core;

namespace AppAutomation.Recorder.Avalonia.Tests;

public sealed partial class RecorderScenarioDestinationTests
{
    [Test]
    public async Task MethodCatalogBindsTheSelectedPartialClassAndItsRealAncestors()
    {
        using var project = CreateMethodProject(includeOther: true);
        var oldGlobalUsings = project.SourcePath("obj/Debug/net10.0/Authoring.GlobalUsings.g.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(oldGlobalUsings)!);
        await File.WriteAllTextAsync(oldGlobalUsings, """
            global using CatalogNumber = global::System.Threading.Tasks.Task;
            global using CatalogTask = global::System.Int32;
            """);
        await File.WriteAllTextAsync(project.SourcePath("AliasedHelpers.cs"), """
            namespace Sample.Authoring.Tests;
            public partial class MethodScenarios<T>
            {
                private CatalogNumber NotATask() => default;
                private CatalogTask FromCurrentAlias() => global::System.Threading.Tasks.Task.CompletedTask;
            }
            """);
        var catalog = await ReadMethodCatalogAsync(project, MethodContext(project));
        await Assert.That(catalog.Error).IsNull();
        await Assert.That(catalog.Choices.Select(static choice => choice.Name)).IsEquivalentTo(
            ["Conditional", "FromCurrentAlias", "Finish", "Hidden", "Overridden", "Start", "PrepareAsync", "FromRoot",
                "Setup", "Batch", "ConditionalSetup", "SetupElsewhere", "SetupInDebug"]);
        await Assert.That(catalog.Choices.Single(choice => choice.Name == "Overridden").DeclaringName)
            .IsEqualTo("MethodScenarios");
        var hidden = catalog.Choices.Single(choice => choice.Name == "Hidden").Reference;
        await Assert.That(hidden.FormatStatement(qualifyInstance: false)).IsEqualTo("global::Sample.Authoring.Tests.MethodScenarios<T>.Hidden();");
        await Assert.That(catalog.Choices.Single(choice => choice.Name == "PrepareAsync").Reference.ReturnsTask).IsTrue();
        var setup = catalog.Choices.Single(choice => choice.Name == "Setup");
        await Assert.That(catalog.Choices.Single(choice => choice.Name == "Batch").DirectCalls).IsEquivalentTo([setup.Reference]);
        foreach (var name in new[] { "ConditionalSetup", "SetupElsewhere", "SetupInDebug" })
            await Assert.That(catalog.Choices.Single(choice => choice.Name == name).DirectCalls).IsEmpty();

        var other = await ReadMethodCatalogAsync(project, MethodContext(project, "OtherScenarios"));
        await Assert.That(other.Choices.Select(static choice => choice.Name)).IsEquivalentTo(["OtherOnly"]);
        var wrongTarget = await project.SaveAsync(MethodContext(project, "OtherScenarios"), [Call(catalog, "Start")]);
        await Assert.That(wrongTarget.Success).IsFalse();

        var source = project.SourcePath("Methods.cs");
        await File.WriteAllTextAsync(source, (await File.ReadAllTextAsync(source))
            .Replace("#if METHOD_FIXTURE && NETCOREAPP", "#if DEBUG && METHOD_FIXTURE && NETCOREAPP", StringComparison.Ordinal));
        var wrongConfiguration = await project.SaveAsync(MethodContext(project), [Call(catalog, "Conditional")]);
        await Assert.That(wrongConfiguration.Success).IsFalse();
        await Assert.That(wrongConfiguration.Message).Contains("build configurations");
        await Assert.That(Directory.Exists(project.SourcePath("Recorded"))).IsFalse();
    }

    [Test]
    public async Task MethodOnlyScenarioSavesAndAwaitsTheOrdinaryCalls()
    {
        using var project = CreateMethodProject();
        var context = MethodContext(project);
        var catalog = await ReadMethodCatalogAsync(project, context);
        RecordedStep[] steps = [Call(catalog, "Start"), Call(catalog, "PrepareAsync"), Call(catalog, "Finish")];

        await Assert.That(project.Generator.GeneratePreviewForStep(steps[1], steps)).IsEqualTo("await PrepareAsync();");
        var next = RecorderTestSteps.CreateButtonClick("Next") with { StepId = Guid.NewGuid() };
        await Assert.That(project.Generator.GeneratePreviewForStep(next, [.. steps, next]))
            .IsEqualTo("Page.ClickButton(static page => page.Next);");

        var sync = await project.SaveAsync(context with { ScenarioName = "Sync call" }, [steps[0]]);
        await Assert.That(sync.Success).IsTrue().Because(sync.Message);
        var result = await project.SaveAsync(context with { ScenarioName = "Async calls" }, steps);
        await Assert.That(result.Success).IsTrue().Because(result.Message);
        await Assert.That(result.PageFilePath).IsNull();
        var source = await File.ReadAllTextAsync(result.ScenarioFilePath!);
        await Assert.That(source).Contains("await PrepareAsync();");
        await Assert.That(source).DoesNotContain("this.");
        await Assert.That(source).Contains("async global::System.Threading.Tasks.Task ");

        var replay = RecorderGeneratedSourceCompiler.LoadReplayProject(project.RootPath)
            .GetType("Sample.Authoring.Tests.MethodScenarios`1")!.MakeGenericType(typeof(object));
        var instance = Activator.CreateInstance(replay);
        replay.GetMethods().Single(static method => method.Name != "ExistingTest" && method.ReturnType == typeof(void)
                && method.IsDefined(typeof(TestAttribute), inherit: false))
            .Invoke(instance, null);
        await Assert.That(replay.GetProperty("Trace")!.GetValue(instance)).IsEqualTo("A");
        instance = Activator.CreateInstance(replay);
        var asynchronous = replay.GetMethods().Single(static method => method.ReturnType == typeof(Task)
            && method.IsDefined(typeof(TestAttribute), inherit: false));
        await (Task)asynchronous.Invoke(instance, null)!;
        await Assert.That(replay.GetProperty("Trace")!.GetValue(instance)).IsEqualTo("ABC");

        var checkpoint = new RecordedStep(RecordedActionKind.CaptureCheckpoint,
            new RecordedControlDescriptor("Input", UiControlType.TextBox, "Input", UiLocatorKind.AutomationId,
                FallbackToName: false, AvaloniaTypeName: nameof(TextBox), Warning: null),
            StepId: Guid.NewGuid(), ValueKind: RecorderValueKind.Text, ValueAccessorKind: RecorderValueAccessorKind.Text,
            CheckpointId: Guid.NewGuid(), CheckpointVariableName: "Start", PreserveVariableName: true);
        // Even a later declaration of Start shadows the short call in the same scope.
        RecordedStep[] shadowedSteps = [steps[0], checkpoint];
        await Assert.That(project.Generator.GeneratePreviewForStep(steps[0], shadowedSteps)).IsEqualTo("this.Start();");
        var shadowed = await project.SaveAsync(context with { ScenarioName = "Shadowed call" }, shadowedSteps);
        await Assert.That(shadowed.Success).IsTrue().Because(shadowed.Message);
        var shadowedSource = await File.ReadAllTextAsync(shadowed.ScenarioFilePath!);
        await Assert.That(shadowedSource).Contains("this.Start();");
        await Assert.That(shadowedSource).Contains("var Start = Page.Input.Text;");
        await Assert.That(RecorderGeneratedSourceCompiler.Compile(project.RootPath)).IsEmpty();
    }

    [Test]
    public async Task RenamedMethodBlocksSaveAndExportButSurvivesDraftRecovery()
    {
        using var project = CreateMethodProject();
        var context = MethodContext(project);
        var catalog = await ReadMethodCatalogAsync(project, context);
        var call = Call(catalog, "PrepareAsync");
        var saved = await project.SaveAsync(context, [call]);
        await Assert.That(saved.Success).IsTrue().Because(saved.Message);
        var before = await File.ReadAllTextAsync(saved.ScenarioFilePath!);
        using var outsideProject = new TemporaryDirectory();
        var export = await project.SaveAsync(context, [call], outsideProject.Path);
        await Assert.That(export.Success).IsFalse();
        await Assert.That(Directory.EnumerateFiles(outsideProject.Path)).IsEmpty();
        var outsideContext = context with { Destination = context.Destination with { OutputSubdirectory = outsideProject.Path } };
        await Assert.That((await project.SaveAsync(outsideContext, [call])).Success).IsFalse();
        await Assert.That(Directory.EnumerateFiles(outsideProject.Path)).IsEmpty();
        var excludedDirectory = project.SourcePath("NotCompiled");
        var excludedContext = context with { Destination = context.Destination with { OutputSubdirectory = "NotCompiled" } };
        var excludedSave = await project.SaveAsync(excludedContext, [call]);
        await Assert.That(excludedSave.Success).IsFalse();
        await Assert.That(excludedSave.Message).Contains("Compile items");
        await Assert.That((await project.SaveAsync(context, [call], excludedDirectory)).Success).IsFalse();
        await Assert.That(Directory.Exists(excludedDirectory)).IsFalse();
        var duplicateContext = context with { Destination = context.Destination with { OutputSubdirectory = "DuplicateCompile" } };
        var duplicateSave = await project.SaveAsync(duplicateContext, [call]);
        await Assert.That(duplicateSave.Success).IsFalse();
        await Assert.That(duplicateSave.Message).Contains("more than once in Release");
        var duplicateDirectory = project.SourcePath("DuplicateCompile");
        await Assert.That((await project.SaveAsync(context, [call], duplicateDirectory)).Success).IsFalse();
        await Assert.That(Directory.Exists(duplicateDirectory)).IsFalse();

        await File.WriteAllTextAsync(project.SourcePath("Methods.cs"),
            MethodScenarios.Replace("PrepareAsync()", "PrepareAgainAsync()", StringComparison.Ordinal));
        var failed = await project.SaveAsync(context, [call]);
        await Assert.That(failed.Success).IsFalse();
        await Assert.That(failed.Message).Contains("PrepareAsync");
        await Assert.That(await File.ReadAllTextAsync(saved.ScenarioFilePath!)).IsEqualTo(before);
        var exportInside = Path.Combine(project.RootPath, "Export");
        await Assert.That((await project.SaveAsync(context, [call], exportInside)).Success).IsFalse();
        await Assert.That(Directory.Exists(exportInside)).IsFalse();

        var draftContext = context with { Destination = context.Destination with { OutputSubdirectory = "FirstDraft" } };
        await Assert.That(Directory.Exists(project.SourcePath("FirstDraft"))).IsFalse();
        var autosave = await project.AutosaveAsync(draftContext, [call]);
        await Assert.That(autosave.Success).IsTrue().Because(autosave.Message);
        await Assert.That(autosave.PageFilePath).IsNull();
        var autosaveSource = await File.ReadAllTextAsync(autosave.ScenarioFilePath!);
        await Assert.That(autosaveSource).Contains(RecorderAutosaveStateSerializer.MarkerPrefix);
        await Assert.That(autosaveSource).DoesNotContain("PrepareAsync();");

        var freshGenerator = new AuthoringCodeGenerator(new AuthoringProjectScanner(), logger: null);
        var restored = await freshGenerator.RestoreAutosaveAsync(RecorderTestWindow.CreateStub(), project.Options,
            outputDirectoryOverride: null, draftContext);
        var step = restored.Steps.Single();
        await Assert.That(step.StepId).IsEqualTo(call.StepId);
        await Assert.That(step.MethodCall).IsEqualTo(call.MethodCall);
        await Assert.That(step.TargetControl).IsNull();
        await Assert.That(step.CanPersist).IsFalse();

        var updated = await ReadMethodCatalogAsync(project, context);
        var repaired = await project.SaveAsync(context, [call with { IsIgnored = true }, Call(updated, "PrepareAgainAsync")], exportInside);
        await Assert.That(repaired.Success).IsTrue().Because(repaired.Message);
        var exported = await File.ReadAllTextAsync(repaired.ScenarioFilePath!);
        await Assert.That(exported).Contains("await PrepareAgainAsync();");
        await Assert.That(exported).DoesNotContain("PrepareAsync();");
    }

    [Test]
    public async Task ProjectReferenceSourceChangeInvalidatesARecordedMethodUntilRebuild()
    {
        using var shared = new TemporaryDirectory();
        const string assemblyName = "SharedScenarios";
        const string original = "namespace Shared; public class BaseScenarios { protected void Prepare() {} }";
        var sharedProject = Path.Combine(shared.Path, assemblyName + ".csproj");
        var sharedSource = Path.Combine(shared.Path, "BaseScenarios.cs");
        await File.WriteAllTextAsync(sharedProject, """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>
            """);
        await File.WriteAllTextAsync(sharedSource, original);
        using var project = RecorderScenarioDestinationProject.Create(
            new("Authoring.csproj", $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><ProjectReference Include="{SecurityElement.Escape(sharedProject)}" /></ItemGroup>
                </Project>
                """),
            new("Scenarios.cs", """
                namespace Sample.Authoring.Tests;
                public partial class ReferenceScenarios : Shared.BaseScenarios { private void OwnHelper() {} }
                """),
            RecorderScenarioDestinationSources.MainWindowPage);
        Directory.CreateDirectory(project.SourcePath("obj"));
        Directory.CreateDirectory(Path.Combine(shared.Path, "obj"));
        await File.WriteAllTextAsync(Path.Combine(shared.Path, "obj", "project.assets.json"), "{}");
        await File.WriteAllTextAsync(project.SourcePath("obj/project.assets.json"), $$"""
            {
              "targets": {
                "net10.0": {
                  "SharedScenarios/1.0.0": { "compile": { "bin/placeholder/SharedScenarios.dll": {} } }
                }
              },
              "libraries": {
                "SharedScenarios/1.0.0": {
                  "type": "project",
                  "path": {{JsonSerializer.Serialize(Path.GetRelativePath(project.RootPath, sharedProject))}}
                }
              },
              "packageFolders": {}
            }
            """);
        var builtAt = DateTime.UtcNow.AddMinutes(1);
        await WriteReferencesAsync(original, builtAt);

        var context = MethodContext(project, "ReferenceScenarios");
        var catalog = await ReadMethodCatalogAsync(project, context);
        await Assert.That(catalog.Choices.Select(static choice => choice.Name)).IsEquivalentTo(["OwnHelper", "Prepare"]);
        var call = Call(catalog, "Prepare");
        var saved = await project.SaveAsync(context, [call]);
        await Assert.That(saved.Success).IsTrue().Because(saved.Message);
        var before = await File.ReadAllTextAsync(saved.ScenarioFilePath!);

        var renamed = original.Replace("Prepare", "PrepareAgain", StringComparison.Ordinal);
        await File.WriteAllTextAsync(sharedSource, renamed);
        File.SetLastWriteTimeUtc(sharedSource, builtAt.AddMinutes(1));
        var stale = await ReadMethodCatalogAsync(project, context);
        await Assert.That(stale.Choices.Select(static choice => choice.Name)).IsEquivalentTo(["OwnHelper"]);
        var rejected = await project.SaveAsync(context, [call]);
        await Assert.That(rejected.Success).IsFalse();
        await Assert.That(rejected.Message).Contains("Rebuild the local project reference 'SharedScenarios.csproj'");
        await Assert.That(await File.ReadAllTextAsync(saved.ScenarioFilePath!)).IsEqualTo(before);

        await WriteReferencesAsync(renamed, builtAt.AddMinutes(2));
        var current = await ReadMethodCatalogAsync(project, context);
        await Assert.That(current.Choices.Select(static choice => choice.Name)).IsEquivalentTo(["OwnHelper", "PrepareAgain"]);
        var repaired = await project.SaveAsync(context, [Call(current, "PrepareAgain")]);
        await Assert.That(repaired.Success).IsTrue().Because(repaired.Message);

        async Task WriteReferencesAsync(string source, DateTime writeTimeUtc)
        {
            var compilation = CSharpCompilation.Create(assemblyName, [CSharpSyntaxTree.ParseText(source)],
                [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var image = new MemoryStream();
            var emitted = compilation.Emit(image);
            await Assert.That(emitted.Success).IsTrue().Because(string.Join(Environment.NewLine, emitted.Diagnostics));
            var bytes = image.ToArray();
            foreach (var configuration in new[] { "Debug", "Release" })
            {
                var referenceDirectory = Path.Combine(shared.Path, "obj", configuration, "net10.0", "ref");
                Directory.CreateDirectory(referenceDirectory);
                var reference = Path.Combine(referenceDirectory, assemblyName + ".dll");
                await File.WriteAllBytesAsync(reference, bytes);
                File.SetLastWriteTimeUtc(reference, writeTimeUtc);
            }
        }
    }

    [Test]
    public async Task MethodPickerAppendsOneCallWithoutStoppingRecordingOrOvertakingPendingInput()
    {
        using var project = CreateMethodProject(includeOther: true);
        var headless = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RecorderScenarioDestinationTests).Assembly);
        await headless.Dispatch<bool>(async () =>
        {
            var input = new TextBox();
            var search = new TextBox();
            var searchPicker = new StackPanel { Children = { search } };
            var results = new ListBox { ItemsSource = new[] { "Chosen label" } };
            AutomationProperties.SetAutomationId(input, "ScenarioText");
            AutomationProperties.SetAutomationId(searchPicker, "ScenarioSearch");
            AutomationProperties.SetAutomationId(search, "ScenarioSearchInput");
            AutomationProperties.SetAutomationId(results, "ScenarioSearchResults");
            results.SelectionChanged += (_, _) => search.Text = results.SelectedItem as string;
            project.Options.SearchPickerHints.Add(new RecorderSearchPickerHint("ScenarioSearch", SearchPickerParts.ByAutomationIds(
                "ScenarioSearchInput", "ScenarioSearchResults", resultsKind: SearchPickerResultsKind.ListBox)));
            var root = new StackPanel { Children = { input, searchPicker, results } };
            var app = new Window { Content = root };
            app.Show();
            using var session = new RecorderSession(app, project.Options, () => root, attachWindowHandlers: true,
                autosaveOperation: (_, _, _) => Task.FromResult(
                    RecorderSaveResult.Completed("Fixture autosave.", null, null, 0, 0)));
            var overlay = new RecorderOverlay();
            overlay.Attach(session, project.Options);
            var recorderWindow = new Window { Width = 660, Height = 650, Content = overlay };
            recorderWindow.Show();
            try
            {
                await session.ScenarioDiscoveryTaskForTesting;
                var button = overlay.GetControl<Button>("CallMethodButton");
                await Assert.That(button.IsEnabled).IsFalse();
                await Assert.That(session.TrySelectScenarioDestination(MethodContext(project).Destination)).IsTrue();

                var stalePicker = overlay.OpenMethodPickerAsync();
                await Assert.That(session.TrySelectScenarioDestination(MethodContext(project, "OtherScenarios").Destination)).IsTrue();
                await stalePicker;
                await Assert.That(overlay.MethodPickerContentForTesting).IsNull();
                await Assert.That(session.StepCount).IsEqualTo(0);
                await Assert.That(session.TrySelectScenarioDestination(MethodContext(project).Destination)).IsTrue();

                await overlay.OpenMethodPickerAsync();
                PressMethodKey(overlay, Key.Escape);
                await Assert.That(overlay.MethodPickerContentForTesting).IsNull();
                await Assert.That(session.StepCount).IsEqualTo(0);

                await overlay.OpenMethodPickerAsync();
                FindChoice(overlay, "Start");
                PressMethodKey(overlay, Key.Down);
                await Assert.That(session.StepCount).IsEqualTo(0);
                PressMethodKey(overlay, Key.Enter);
                await Assert.That(session.StepJournal.Single().Preview).IsEqualTo("Start();");
                await Assert.That(session.State).IsEqualTo(RecorderSessionState.Off);

                var startId = session.StepJournal.Single().StepId;
                await Assert.That(MethodStepWarning(overlay, startId)).IsEqualTo(string.Empty);
                await overlay.OpenMethodPickerAsync();
                await Assert.That(ChoiceLabel(overlay, "Start")).Contains("Уже добавлен: шаг 1");
                var nested = FindChoice(overlay, "FromRoot");
                await Assert.That(AutomationProperties.GetName(nested)).Contains("Входит в шаг 1: Start()");
                nested.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Assert.That(session.StepJournal[1].Preview).IsEqualTo("FromRoot();");
                var nestedId = session.StepJournal[1].StepId;
                await Assert.That(MethodStepWarning(overlay, startId)).Contains("FromRoot(), который также добавлен в шаге 2");
                await Assert.That(MethodStepWarning(overlay, nestedId)).Contains("FromRoot() также вызывается внутри шага 1: Start()");
                await Assert.That(session.MoveStep(nestedId, RecorderStepMoveDirection.Earlier)).IsTrue();
                await Assert.That(MethodStepWarning(overlay, startId)).Contains("в шаге 1");
                await Assert.That(MethodStepWarning(overlay, nestedId)).Contains("внутри шага 2: Start()");
                session.SetStepIgnored(nestedId, true);
                await Assert.That(MethodStepWarning(overlay, startId)).IsEqualTo(string.Empty);
                await Assert.That(MethodStepWarning(overlay, nestedId)).IsEqualTo(string.Empty);
                session.SetStepIgnored(nestedId, false);
                await Assert.That(MethodStepWarning(overlay, startId)).Contains("в шаге 1");
                session.RemoveStep(startId);
                await Assert.That(MethodStepWarning(overlay, nestedId)).IsEqualTo(string.Empty);
                await overlay.OpenMethodPickerAsync();
                await Assert.That(ChoiceLabel(overlay, "Start")).Contains("Повторит вызов из шага 1: FromRoot()");
                session.SetStepIgnored(nestedId, true);
                await Assert.That(ChoiceLabel(overlay, "Start")).DoesNotContain("Повторит вызов");
                session.SetStepIgnored(nestedId, false);
                session.RemoveStep(nestedId);
                await Assert.That(ChoiceLabel(overlay, "Start")).DoesNotContain("Повторит вызов");
                FindChoice(overlay, "Start").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                session.Start();
                await overlay.OpenMethodPickerAsync();
                var finish = FindChoice(overlay, "Finish");
                input.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "A" });
                input.Text = "A";
                await Assert.That(session.StepCount).IsEqualTo(1);
                finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Assert.That(session.State).IsEqualTo(RecorderSessionState.Recording);
                session.AddRecordedStepForTesting(RecorderTestSteps.CreateButtonClick("Next"));
                await Assert.That(session.StepJournal.Select(static step => step.Preview).ToArray()).IsEquivalentTo(
                    ["Start();", "Page.EnterText(static page => page.ScenarioText, \"A\");", "Finish();",
                        "Page.ClickButton(static page => page.Next);"]);
                await Assert.That(session.StepJournal[1].Preview).IsEqualTo("Page.EnterText(static page => page.ScenarioText, \"A\");");
                await Assert.That(session.StepJournal[2].Preview).IsEqualTo("Finish();");

                var id = session.StepJournal[2].StepId;
                await Assert.That(session.StepJournal[1].CanEdit).IsTrue();
                await Assert.That(session.StepJournal[2].CanEdit).IsFalse();
                await Assert.That(session.RetryStepValidation(id)).IsFalse();
                session.RemoveStep(id);
                await overlay.OpenMethodPickerAsync();
                FindChoice(overlay, "PrepareAsync").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Assert.That(session.StepJournal.Any(entry => entry.StepId == id)).IsFalse();
                await Assert.That(session.StepJournal[^1].Preview).IsEqualTo("await PrepareAsync();");
                await Assert.That(session.StepJournal[^1].CanEdit).IsFalse();

                await overlay.OpenMethodPickerAsync();
                session.RegisterKeyboardInputForTesting(search);
                search.Text = "ab";
                FindChoice(overlay, "Finish").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Assert.That(session.StepCount).IsEqualTo(4);
                PressMethodKey(overlay, Key.Escape);
                session.RegisterKeyboardInputForTesting(results);
                results.SelectedIndex = 0;
                const string searchStatement = "Page.SearchAndSelect(static page => page.ScenarioSearch, \"ab\", \"Chosen label\");";
                var searchStep = session.StepJournal[4];
                await Assert.That(searchStep.Preview.Split(" // ", 2)[0]).IsEqualTo(searchStatement);
                await Assert.That(searchStep.CanPersist).IsTrue().Because(searchStep.StatusMessage);
                await overlay.OpenMethodPickerAsync();
                FindChoice(overlay, "FromRoot").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Assert.That(MethodStepWarning(overlay, session.StepJournal[^1].StepId)).Contains("внутри шага 1: Start()");

                session.Stop();
                var savedPath = project.SourcePath("Recorded/MethodScenarios.RecorderScenarios.g.cs");
                var notificationsAfterWrite = 0;
                void RejectNotificationAfterWrite(object? sender, EventArgs args)
                {
                    if (!File.Exists(savedPath)) return;
                    notificationsAfterWrite++;
                    throw new InvalidOperationException("Test subscriber failed after save.");
                }

                session.SessionChanged += RejectNotificationAfterWrite;
                try
                {
                    var saved = await session.SaveAsync();
                    await Assert.That(saved.Success).IsTrue().Because(saved.Message);
                    await Assert.That(notificationsAfterWrite).IsGreaterThan(0);
                    var source = await File.ReadAllTextAsync(savedPath);
                    await Assert.That(source).Contains("await PrepareAsync();");
                    await Assert.That(source).DoesNotContain("Finish();");
                    await Assert.That(source).Contains(searchStatement);
                    await Assert.That(source).Contains("FromRoot();");
                    await Assert.That(source).DoesNotContain("также вызывается");
                }
                finally
                {
                    session.SessionChanged -= RejectNotificationAfterWrite;
                }

                var context = MethodContext(project);
                var catalog = await ReadMethodCatalogAsync(project, context);
                RecordedStep[] draftCalls = [Call(catalog, "Start"), Call(catalog, "FromRoot"), Call(catalog, "FromRoot")];
                var autosave = await project.AutosaveAsync(context, draftCalls);
                await Assert.That(autosave.Success).IsTrue().Because(autosave.Message);
                session.Clear();
                await Assert.That(session.TrySetScenarioName(context.ScenarioName)).IsTrue();
                await Assert.That(await session.RestoreAutosaveAsync()).IsTrue();
                await Assert.That(overlay.MethodPickerContentForTesting).IsNull();
                await Assert.That(MethodStepWarning(overlay, draftCalls[0].StepId)).Contains("также добавлен в шаге 2");
                await Assert.That(MethodStepWarning(overlay, draftCalls[2].StepId)).Contains("Повторный вызов FromRoot()");
                await Assert.That(session.PersistableStepCount).IsEqualTo(3);
            }
            finally
            {
                recorderWindow.Close();
                app.Close();
            }

            return true;
        }, CancellationToken.None);
    }

    private static Button FindChoice(RecorderOverlay overlay, string name)
    {
        var picker = (StackPanel)overlay.MethodPickerContentForTesting!;
        var search = picker.Children.OfType<TextBox>().Single();
        search.Text = name;
        Dispatcher.UIThread.RunJobs();
        var rows = picker.Children.OfType<ListBox>().Single();
        return rows.Items.OfType<ListBoxItem>().Select(static item => (Button)item.Content!)
            .Single(button => AutomationProperties.GetAutomationId(button) == "RecorderMethod_" + name);
    }

    private static void PressMethodKey(RecorderOverlay overlay, Key key)
    {
        var picker = (StackPanel)overlay.MethodPickerContentForTesting!;
        picker.Children.OfType<TextBox>().Single().RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
    }

    private static string ChoiceLabel(RecorderOverlay overlay, string name)
    {
        var button = FindChoice(overlay, name);
        return AutomationProperties.GetName(button) ?? button.Content?.ToString() ?? string.Empty;
    }

    private static string MethodStepWarning(RecorderOverlay overlay, Guid stepId)
    {
        var card = overlay.GetControl<Panel>("StepJournalPanel").Children.OfType<Border>().Single(border => Equals(border.Tag, stepId));
        return ((StackPanel)card.Child!).Children.OfType<TextBlock>()
            .SingleOrDefault(text => text.IsVisible && AutomationProperties.GetAutomationId(text) == $"RecorderStepMethodWarning_{stepId:N}")?.Text
            ?? string.Empty;
    }

    private static RecordedStep Call(AuthoringMethodCatalog catalog, string name) =>
        new(RecordedActionKind.CallMethod, TargetControl: null, StepId: Guid.NewGuid())
        {
            MethodCall = catalog.Choices.Single(method => method.Name == name).Reference
        };

    private static RecorderScenarioSaveContext MethodContext(RecorderScenarioDestinationProject project, string className = "MethodScenarios") =>
        new(project.Discover().Destinations.Single(destination => destination.ScenarioClassName == className),
            "Method flow", "method-draft");

    private static Task<AuthoringMethodCatalog> ReadMethodCatalogAsync(
        RecorderScenarioDestinationProject project, RecorderScenarioSaveContext context) =>
        project.Generator.ReadMethodsAsync(RecorderTestWindow.CreateStub(), project.Options, context, CancellationToken.None);

    private static RecorderScenarioDestinationProject CreateMethodProject(bool includeOther = false)
    {
        var tunit = SecurityElement.Escape(typeof(TestAttribute).Assembly.Location);
        return RecorderScenarioDestinationProject.Create(
            new("Authoring.csproj",
                $"""
                 <Project Sdk="Microsoft.NET.Sdk">
                   <PropertyGroup>
                     <TargetFramework>net10.0</TargetFramework>
                     <Configurations>$(Configurations);Continuous</Configurations>
                     <DefaultItemExcludesInProjectFolder>$(DefaultItemExcludesInProjectFolder);HiddenInProject.cs</DefaultItemExcludesInProjectFolder>
                   </PropertyGroup>
                   <Import Project="MethodConstants.props" />
                   <ItemGroup>
                     <Reference Include="TUnit.Core"><HintPath>{tunit}</HintPath></Reference>
                     <Compile Remove="Excluded.cs;NotCompiled/**/*.cs" />
                     <Using Include="System.Int32" Alias="CatalogNumber" />
                     <Using Include="System.Threading.Tasks.Task" Alias="CatalogTask" />
                   </ItemGroup>
                   <ItemGroup Condition="'$(Configuration)' == 'Release'">
                     <Compile Include="DuplicateCompile/**/*.cs" />
                   </ItemGroup>
                 </Project>
                 """),
            new("MethodConstants.props",
                """
                <Project>
                  <PropertyGroup>
                    <MethodFixtureFlavor>Minimal</MethodFixtureFlavor>
                    <MethodFixtureSymbols>METHOD_FIXTURE</MethodFixtureSymbols>
                    <DefineConstants>$(DefineConstants);$(MethodFixtureSymbols)</DefineConstants>
                    <DefineConstants Condition="'$(MethodFixtureFlavor)' != 'Minimal'">$(DefineConstants);OTHER_FLAVOR</DefineConstants>
                    <DefineConstants Condition="'$(Configuration)' != 'Continuous'">$(DefineConstants);DESKTOP_HELPER</DefineConstants>
                  </PropertyGroup>
                </Project>
                """),
            new("Methods.cs", MethodScenarios + (includeOther ? "\npublic partial class OtherScenarios { private void OtherOnly() {} }" : "")),
            RecorderScenarioDestinationSources.CompilableMainWindowPage,
            new("Excluded.cs", "namespace Sample.Authoring.Tests; public partial class MethodScenarios<T> { private void Excluded() {} }"),
            new("HiddenInProject.cs", "namespace Sample.Authoring.Tests; public partial class MethodScenarios<T> { private void HiddenInProject() {} }"));
    }

    private const string MethodScenarios = """
        using System.Threading.Tasks;
        namespace Sample.Authoring.Tests;

        public class MethodRoot
        {
            public string Trace { get; protected set; } = "";
            protected void FromRoot() { }
            private void AncestorSecret() { }
            protected void Hidden() { }
            protected virtual void Overridden() { }
        }

        public class MethodBase<TSession> : MethodRoot
        {
            protected async Task PrepareAsync() { await Task.Yield(); Trace += "B"; }
            protected void Setup() => FromRoot();
            protected void Batch() => Setup();
            protected void ConditionalSetup() { if (Trace.Length == 0) Setup(); }
            protected void SetupElsewhere() => new MethodBase<TSession>().Setup();
            protected void SetupInDebug()
            {
        #if DEBUG
                Setup();
        #endif
            }
        }

        public partial class MethodScenarios<T> : MethodBase<T>
        {
            private const string DesktopUiConstraint = "DesktopUi";
            private Sample.Authoring.Pages.MainWindowPage Page => null!;
            private void Start() { FromRoot(); Trace += "A"; }
            private void Finish()
            {
                if (Trace != "AB") throw new System.InvalidOperationException(Trace);
                Trace += "C";
            }
            private new static void Hidden() { }
            protected override void Overridden() { }
            private void HasParameter(int optional = 0) { }
            private sealed class Task;
            private async void AsyncVoid() { await global::System.Threading.Tasks.Task.Yield(); }
            private global::System.Threading.Tasks.Task<int> ReturnsValue() => global::System.Threading.Tasks.Task.FromResult(0);
            private void Generic<TArg>() { }
            [TUnit.Core.Test] public void ExistingTest() { }
        #if METHOD_FIXTURE && NETCOREAPP
            private void Conditional() { }
        #else
            private void Inactive() { }
        #endif
        #if OTHER_FLAVOR
            private void DifferentFlavor() { }
        #endif
        #if DEBUG || RELEASE
            private void OnlyDefaultConfigurations() { }
        #endif
        #if DEBUG
            private void DebugOnly() { }
        #endif
        #if RELEASE
            private void ReleaseOnly() { }
        #endif
        #if DESKTOP_HELPER
            private void NotInContinuous() { }
        #endif
        }
        """;
}
