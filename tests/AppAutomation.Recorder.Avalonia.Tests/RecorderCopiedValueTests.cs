using AppAutomation.Abstractions;
using AppAutomation.Recorder.Avalonia.CodeGeneration;
using AppAutomation.Recorder.Avalonia.SourceScanning;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;

namespace AppAutomation.Recorder.Avalonia.Tests;

[NotInParallel]
public sealed class RecorderCopiedValueTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ValueSourceUsesConfiguredNameButNotCapturedDisplayTextAsLocator(bool configured)
    {
        const string capturedText = "old-record-52754";
        var locator = configured ? "FixedSourceName" : capturedText;
        var input = new TextBox { Text = capturedText };
        AutomationProperties.SetName(input, locator);
        var root = new StackPanel { Children = { input } };
        var options = new AppAutomationRecorderOptions { AllowNameLocators = true };
        if (configured)
            options.ControlHints.Add(new RecorderControlHint(locator, RecorderActionHint.None,
                UiControlType.TextBox, UiLocatorKind.Name, FallbackToName: true));
        var resolved = new RecorderSelectorResolver(options, () => root).Resolve(input, UiControlType.TextBox);
        await Assert.That(resolved.Success).IsTrue();
        var step = CopiedValueDefinition(locator, Guid.NewGuid()) with { Control = resolved.Control!, StringValue = capturedText };
        var graph = RecorderScenarioGraphValidator.Validate([step]);
        await Assert.That(graph.Success).IsEqualTo(configured);
        var preview = new AuthoringCodeGenerator(new AuthoringProjectScanner(), logger: null).GeneratePreview(step);
        await Assert.That(preview).DoesNotContain(capturedText);
        if (configured) await Assert.That(preview).Contains("Page.FixedSourceName.Text");
    }

    [Test]
    public async Task CopiedValue_IsRecordedStandaloneAndReusedAsLocalVariableForPaste()
    {
        var source = TextBox("SourceValue", "Search result");
        var target = TextBox("TargetValue");
        var root = new StackPanel { Children = { source, target } };
        using var session = CreateSession(root);
        RecorderCopiedValueTargetSelection? selection = null;
        session.CopiedValueTargetSelected += (_, eventArgs) => selection = eventArgs.Selection;
        session.Start();
        session.RefreshObservedControlsForTesting();

        session.BeginCopiedValueTargetSelection();
        session.SelectCopiedValueTargetForTesting(source);
        await session.CommitCopiedValueAsync(selection!, static (_, _) => Task.CompletedTask);

        session.RegisterCopiedValuePasteForTesting(target);
        session.RegisterKeyboardInputForTesting(target);
        target.Text = "Search result";
        session.FlushPendingStateForTesting();

        using (Assert.Multiple())
        {
            await Assert.That(session.StepCount).IsEqualTo(2);
            await Assert.That(session.PersistableStepCount).IsEqualTo(2);
            await Assert.That(session.CopiedValues.Count).IsEqualTo(1);
            await Assert.That(session.StepJournal[0].StatusMessage)
                .Contains("Copy SourceValue.Text");
            await Assert.That(session.StepJournal[1].StatusMessage)
                .Contains("Enter copied value");
            await Assert.That(session.StepJournal[1].CanPersist).IsTrue();
        }
    }

    [Test]
    public async Task ClipboardPaste_IntoConfiguredSearchInput_RecordsLogicalSearchWithCopiedValue()
    {
        var source = TextBox("SourceValue", "Search result");
        var searchInput = TextBox("TableSearchInput");
        var searchRoot = new StackPanel { Children = { searchInput } };
        AutomationProperties.SetAutomationId(searchRoot, "TableSearch");
        var root = new StackPanel { Children = { source, searchRoot } };
        using var session = CreateSession(root, configureSearchControl: true);
        RecorderCopiedValueTargetSelection? selection = null;
        session.CopiedValueTargetSelected += (_, eventArgs) => selection = eventArgs.Selection;
        session.Start();
        session.RefreshObservedControlsForTesting();

        session.BeginCopiedValueTargetSelection();
        session.SelectCopiedValueTargetForTesting(source);
        await session.CommitCopiedValueAsync(selection!, static (_, _) => Task.CompletedTask);

        session.RegisterCopiedValuePasteForTesting(searchInput);
        session.RegisterKeyboardInputForTesting(searchInput);
        searchInput.Text = "Search result";
        session.FlushPendingStateForTesting();

        var preview = session.ExportPreview();
        using (Assert.Multiple())
        {
            await Assert.That(session.StepCount).IsEqualTo(2);
            await Assert.That(session.PersistableStepCount).IsEqualTo(2);
            await Assert.That(session.StepJournal[^1].CanPersist).IsTrue();
            await Assert.That(session.StepJournal[^1].StatusMessage).Contains("Enter copied value");
            await Assert.That(preview).Contains(
                "Page.EnterSearch(static page => page.TableSearch, copiedSourceValue);");
            await Assert.That(preview).DoesNotContain(
                "Page.EnterSearch(static page => page.TableSearch, \"Search result\");");
            await Assert.That(preview).DoesNotContain("Page.EnterText(static page => page.TableSearchInput");
        }
    }

    [Test]
    public async Task ClipboardPaste_WithDifferentText_RemainsLiteralEnterText()
    {
        var source = TextBox("SourceValue", "Search result");
        var target = TextBox("TargetValue");
        var root = new StackPanel { Children = { source, target } };
        using var session = CreateSession(root);
        RecorderCopiedValueTargetSelection? selection = null;
        session.CopiedValueTargetSelected += (_, eventArgs) => selection = eventArgs.Selection;
        session.Start();
        session.RefreshObservedControlsForTesting();
        session.BeginCopiedValueTargetSelection();
        session.SelectCopiedValueTargetForTesting(source);
        await session.CommitCopiedValueAsync(selection!, static (_, _) => Task.CompletedTask);

        session.RegisterCopiedValuePasteForTesting(target);
        session.RegisterKeyboardInputForTesting(target);
        target.Text = "Different text";
        session.FlushPendingStateForTesting();

        var preview = session.ExportPreview();
        using (Assert.Multiple())
        {
            await Assert.That(preview).Contains(
                "Page.EnterText(static page => page.TargetValue, \"Different text\");");
            await Assert.That(session.StepJournal[^1].CanPersist).IsTrue();
        }
    }

    [Test]
    public async Task CopiedValueGraph_RejectsForwardReferenceAndRemovalInvalidatesUse()
    {
        var copiedValueId = Guid.NewGuid();
        var definition = CopiedValueDefinition("SourceValue", copiedValueId);
        var use = CopiedValueUse("TargetValue", copiedValueId);
        var forward = RecorderScenarioGraphValidator.Validate([use, definition]);
        var root = new StackPanel();
        using var session = CreateSession(root);
        session.AddRecordedStepForTesting(definition);
        session.AddRecordedStepForTesting(use);
        session.RemoveStep(definition.StepId);

        using (Assert.Multiple())
        {
            await Assert.That(forward.Success).IsFalse();
            await Assert.That(forward.Error).Contains("missing or later copied value");
            await Assert.That(session.StepJournal.Count).IsEqualTo(1);
            await Assert.That(session.StepJournal[0].CanPersist).IsFalse();
            await Assert.That(session.StepJournal[0].StatusMessage)
                .Contains("missing or later copied value");
        }
    }

    [Test]
    public async Task CopiedValueGraph_RejectsInputWithGeneratedAndCopiedSources()
    {
        var copiedValueId = Guid.NewGuid();
        var conflictingUse = CopiedValueUse("TargetValue", copiedValueId) with
        {
            GeneratedValueId = Guid.NewGuid()
        };

        var validation = RecorderScenarioGraphValidator.Validate(
            [CopiedValueDefinition("SourceValue", copiedValueId), conflictingUse]);

        using (Assert.Multiple())
        {
            await Assert.That(validation.Success).IsFalse();
            await Assert.That(validation.StepErrors[conflictingUse.StepId])
                .Contains("cannot use a generated value and a copied value at the same time");
        }
    }

    [Test]
    public async Task ClipboardCommit_SerializesChoicesAndBlocksStopOrClearUntilStepExists()
    {
        var source = TextBox("SourceValue", "Search result");
        using var session = CreateSession(source);
        RecorderCopiedValueTargetSelection? selection = null;
        session.CopiedValueTargetSelected += (_, eventArgs) => selection = eventArgs.Selection;
        session.Start();
        session.RefreshObservedControlsForTesting();
        session.BeginCopiedValueTargetSelection();
        session.SelectCopiedValueTargetForTesting(source);
        var releaseWrite = new TaskCompletionSource();
        var writeCount = 0;

        var firstCommit = session.CommitCopiedValueAsync(
            selection!,
            (_, _) =>
            {
                writeCount++;
                return releaseWrite.Task;
            });
        var nextAction = RecorderTestSteps.CreateButtonClick("NextAction");
        session.AddRecordedStepForTesting(nextAction);
        var secondCommit = session.CommitCopiedValueAsync(
            selection!,
            (_, _) =>
            {
                writeCount++;
                return Task.CompletedTask;
            });
        session.Stop();
        session.Clear();

        using (Assert.Multiple())
        {
            await Assert.That(writeCount).IsEqualTo(1);
            await Assert.That(session.State).IsEqualTo(RecorderSessionState.Recording);
            await Assert.That(session.StepCount).IsEqualTo(2);
            await Assert.That(session.StepJournal[0].StatusMessage)
                .Contains("Copy SourceValue.Text");
            await Assert.That(session.StepJournal[1].StepId).IsEqualTo(nextAction.StepId);
        }

        releaseWrite.SetResult();
        await Task.WhenAll(firstCommit, secondCommit);

        using (Assert.Multiple())
        {
            await Assert.That(session.StepCount).IsEqualTo(2);
            await Assert.That(session.CopiedValues.Count).IsEqualTo(1);
            await Assert.That(session.StepJournal[0].CanPersist).IsTrue();
        }
    }

    [Test]
    public Task ClipboardCommit_ReentrantChoiceDoesNotAutosaveAnUnconfirmedStep() =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(RecorderCopiedValueTests).Assembly)
            .Dispatch(async () =>
            {
                var source = TextBox("SourceValue", "Search result");
                var autosavedStepIds = new List<Guid[]>();
                using var session = CreateSession(source, autosaveOperation: (steps, _, _) =>
                {
                    autosavedStepIds.Add(steps.Select(static step => step.StepId).ToArray());
                    return Task.FromResult(RecorderSaveResult.Completed("Autosaved.", null, null, steps.Count, 0));
                });
                RecorderCopiedValueTargetSelection? selection = null;
                session.CopiedValueTargetSelected += (_, args) => selection = args.Selection;
                session.Start();
                session.RefreshObservedControlsForTesting();
                session.BeginCopiedValueTargetSelection();
                session.SelectCopiedValueTargetForTesting(source);
                var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task? secondCommit = null;
                var startNextChoice = false;
                session.SessionChanged += (_, _) =>
                {
                    if (!startNextChoice || session.IsBusy) return;
                    startNextChoice = false;
                    session.BeginCopiedValueTargetSelection();
                    session.SelectCopiedValueTargetForTesting(source);
                    secondCommit = session.CommitCopiedValueAsync(selection!, (_, _) => releaseSecond.Task);
                };
                var firstCommit = session.CommitCopiedValueAsync(selection!, (_, _) => releaseFirst.Task);
                Guid firstStepId;
                try
                {
                    firstStepId = session.StepJournal.Single().StepId;
                    startNextChoice = true;
                    releaseFirst.SetResult();
                    await firstCommit;

                    using (Assert.Multiple())
                    {
                        await Assert.That(secondCommit).IsNotNull();
                        await Assert.That(secondCommit!.IsCompleted).IsFalse();
                        await Assert.That(session.StepCount).IsEqualTo(2);
                        await Assert.That(autosavedStepIds).IsNotEmpty();
                    }
                }
                finally
                {
                    startNextChoice = false;
                    releaseFirst.TrySetResult();
                    releaseSecond.TrySetException(new InvalidOperationException("Clipboard unavailable"));
                    await firstCommit;
                    if (secondCommit is not null) await secondCommit;
                }
                await Assert.That(session.StepJournal.Single().StepId).IsEqualTo(firstStepId);
                await Assert.That(autosavedStepIds.All(ids => ids is [var id] && id == firstStepId)).IsTrue();
                return true;
            }, CancellationToken.None);

    [Test]
    public async Task ClipboardCommit_RollsBackReservedStepWhenClipboardWriteFails()
    {
        var source = TextBox("SourceValue", "Search result");
        using var session = CreateSession(source);
        RecorderCopiedValueTargetSelection? selection = null;
        session.CopiedValueTargetSelected += (_, eventArgs) => selection = eventArgs.Selection;
        session.Start();
        session.RefreshObservedControlsForTesting();
        session.BeginCopiedValueTargetSelection();
        session.SelectCopiedValueTargetForTesting(source);

        await session.CommitCopiedValueAsync(
            selection!,
            static (_, _) => throw new InvalidOperationException("Clipboard unavailable"));

        using (Assert.Multiple())
        {
            await Assert.That(session.StepCount).IsEqualTo(0);
            await Assert.That(session.CopiedValues).IsEmpty();
            await Assert.That(session.LatestStatus).Contains("Clipboard unavailable");
        }
    }

    [Test]
    public async Task ClipboardCommit_DisposeCancelsContinuationWithoutEventsOrAutosave()
    {
        var source = TextBox("SourceValue", "Search result");
        var autosaveCount = 0;
        var session = CreateSession(
            source,
            autosaveOperation: (steps, _, _) =>
            {
                autosaveCount++;
                return Task.FromResult(RecorderSaveResult.Completed(
                    "Autosaved.",
                    pageFilePath: null,
                    scenarioFilePath: null,
                    persistedStepCount: steps.Count,
                    skippedStepCount: 0));
            });
        RecorderCopiedValueTargetSelection? selection = null;
        session.CopiedValueTargetSelected += (_, eventArgs) => selection = eventArgs.Selection;
        session.Start();
        session.RefreshObservedControlsForTesting();
        session.BeginCopiedValueTargetSelection();
        session.SelectCopiedValueTargetForTesting(source);
        var releaseWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commit = session.CommitCopiedValueAsync(
            selection!,
            (_, _) => releaseWrite.Task);
        var transientStep = RecorderTestSteps.CreateButtonClick("TransientAction");
        session.AddRecordedStepForTesting(transientStep);
        session.RemoveStep(transientStep.StepId);

        var eventCount = 0;
        session.SessionChanged += (_, _) => eventCount++;
        session.Dispose();
        var stepCountAfterDispose = session.StepCount;
        var statusAfterDispose = session.LatestStatus;

        releaseWrite.SetResult();
        await commit;

        using (Assert.Multiple())
        {
            await Assert.That(eventCount).IsEqualTo(0);
            await Assert.That(autosaveCount).IsEqualTo(0);
            await Assert.That(session.StepCount).IsEqualTo(stepCountAfterDispose);
            await Assert.That(session.LatestStatus).IsEqualTo(statusAfterDispose);
        }
    }

    [Test]
    public async Task Save_CopiedValueGraphGeneratesCompilableAsyncScenario()
    {
        var scenarioSource = RecorderScenarioDestinationSources.CompilableScenario;
        using var project = RecorderScenarioDestinationProject.Create(
            RecorderScenarioDestinationSources.CompilableMainWindowPage,
            scenarioSource with { Content = scenarioSource.Content.Replace("private MainWindowPage Page => null!;",
                "public MainWindowPage Page { get; set; } = null!;", StringComparison.Ordinal) });
        var context = project.CreateSaveContext("Copy value flow", "copy-value-draft");
        var copiedValueId = Guid.NewGuid();
        var steps = new[]
        {
            CopiedValueDefinition("SourceValue", copiedValueId),
            CopiedValueUse("TargetValue", copiedValueId),
            new RecordedStep(
                RecordedActionKind.EnterSearch,
                new RecordedControlDescriptor(
                    "TableSearch",
                    UiControlType.Search,
                    "TableSearch",
                    UiLocatorKind.AutomationId,
                    FallbackToName: false,
                    AvaloniaTypeName: nameof(StackPanel),
                    Warning: null),
                StringValue: "Search result",
                InputCopiedValueId: copiedValueId)
        };
        var autosave = await project.AutosaveAsync(context, steps);
        var autosaveRead = RecorderAutosaveStateSerializer.TryRead(
            autosave.ScenarioFilePath!,
            out var autosaveState,
            out var autosaveError);
        var save = await project.SaveAsync(context, steps);
        var source = await File.ReadAllTextAsync(save.ScenarioFilePath!);

        using (Assert.Multiple())
        {
            await Assert.That(autosaveRead).IsTrue();
            await Assert.That(autosaveError).IsNull();
            await Assert.That(autosaveState!.Steps[0].CopiedValueId).IsEqualTo(copiedValueId);
            await Assert.That(autosaveState.Steps[1].InputCopiedValueId).IsEqualTo(copiedValueId);
            await Assert.That(autosaveState.Steps[2].InputCopiedValueId).IsEqualTo(copiedValueId);
            await Assert.That(save.Success).IsTrue();
            await Assert.That(source).Matches(@"\bpublic async Task CopyValueFlow_\d{8}_\d{6}\(");
            await Assert.That(source).Contains(
                "var copiedSourceValue = Page.SourceValue.Text ?? string.Empty;");
            await Assert.That(source).Contains(
                "await Page.CopyTextToClipboardAsync(copiedSourceValue);");
            await Assert.That(source).Contains(
                "await Page.PasteTextFromClipboardAsync(static page => page.TargetValue, copiedSourceValue);");
            await Assert.That(source).Contains(
                "Page.EnterSearch(static page => page.TableSearch, copiedSourceValue);");
        }

        const string playbackText = "New search result";
        var runtime = new CopiedValueReplayRuntime(playbackText);
        var playback = RecorderGeneratedSourceCompiler.LoadReplayProject(project.RootPath);
        var page = Activator.CreateInstance(playback.GetType("Sample.Authoring.Pages.MainWindowPage")!, runtime);
        var scenarioType = playback.GetType("Sample.Authoring.Tests.Scenarios`2")!
            .MakeGenericType(typeof(MemoryStream), typeof(object));
        var scenario = Activator.CreateInstance(scenarioType);
        scenarioType.GetProperty("Page")!.SetValue(scenario, page);
        var method = scenarioType.GetMethods().Single(candidate => candidate.Name.StartsWith("CopyValueFlow_", StringComparison.Ordinal));
        await (Task)method.Invoke(scenario, null)!;
        await Assert.That(runtime.Clipboard).IsEqualTo(playbackText);
        await Assert.That(runtime.PastedText).IsEqualTo(playbackText);
        await Assert.That(runtime.SearchText).IsEqualTo(playbackText);
    }

    private sealed class CopiedValueReplayRuntime(string sourceText) : IUiControlResolver, IUiClipboardRuntime
    {
        private readonly ReplayField _source = new("SourceValue") { Text = sourceText };
        private readonly ReplayField _target = new("TargetValue");
        private readonly ReplayField _search = new("TableSearch");
        public UiRuntimeCapabilities Capabilities => new("copy-value-replay") { SupportsClipboardText = true };
        public string Clipboard { get; private set; } = string.Empty;
        public string PastedText => _target.Text;
        public string SearchText => _search.Text;
        public Task SetTextAsync(string text, CancellationToken cancellationToken = default)
        {
            Clipboard = text;
            _target.ReadClipboard = () => Clipboard;
            return Task.CompletedTask;
        }

        public TControl Resolve<TControl>(UiControlDefinition definition) where TControl : class => (TControl)(object)(definition.LocatorValue switch
        {
            "SourceValue" => _source,
            "TargetValue" => _target,
            "TableSearch" => _search,
            _ => throw new InvalidOperationException($"Unexpected locator '{definition.LocatorValue}'.")
        });

        private sealed class ReplayField(string id) : IClipboardPasteTarget, ISearchControl
        {
            public string AutomationId => id;
            public string Name => id;
            public bool IsEnabled => true;
            public string Text { get; set; } = string.Empty;
            public IReadOnlyList<string> HistoryItems => [];
            public bool IsHistoryOpen => false;
            public Func<string>? ReadClipboard { get; set; }
            public void Enter(string value) => Text = value;
            public void EnterSearch(string value) => Enter(value);
            public void ClearSearch() => Text = string.Empty;
            public void OpenHistory() => throw new NotSupportedException();
            public void ApplySearchFromHistory(string value) => throw new NotSupportedException();
            public Task PasteFromClipboardAsync(int timeoutMs, CancellationToken cancellationToken = default)
            {
                Text = ReadClipboard!();
                return Task.CompletedTask;
            }
        }
    }

    private static TextBox TextBox(string automationId, string? text = null)
    {
        var textBox = new TextBox { Text = text };
        AutomationProperties.SetAutomationId(textBox, automationId);
        return textBox;
    }

    private static RecorderSession CreateSession(
        Control root,
        Func<IReadOnlyList<RecordedStep>, string?, CancellationToken, Task<RecorderSaveResult>>? autosaveOperation = null,
        bool configureSearchControl = false)
    {
        var options = new AppAutomationRecorderOptions
        {
            Validation = new RecorderValidationOptions
            {
                ValidateSelectors = true,
                ValidateRuntimeTargets = false,
                CaptureInvalidSteps = true
            }
        };
        if (configureSearchControl)
        {
            options.SearchControlHints.Add(new RecorderSearchControlHint(
                "TableSearch",
                SearchControlParts.ByAutomationIds("TableSearchInput", "SearchHistoryItemButton")));
        }

        return new RecorderSession(
            RecorderTestWindow.CreateStub(),
            options,
            validationRootProvider: () => root,
            attachWindowHandlers: false,
            autosaveOperation: autosaveOperation);
    }

    private static RecordedStep CopiedValueDefinition(string automationId, Guid copiedValueId) =>
        new(
            RecordedActionKind.CaptureCopiedValue,
            Descriptor(automationId),
            StringValue: "Search result",
            ValueKind: RecorderValueKind.Text,
            ValueAccessorKind: RecorderValueAccessorKind.Text,
            CopiedValueId: copiedValueId,
            CopiedValueVariableName: "copiedSourceValue",
            StepId: Guid.NewGuid());

    private static RecordedStep CopiedValueUse(string automationId, Guid copiedValueId) =>
        new(
            RecordedActionKind.EnterText,
            Descriptor(automationId),
            StringValue: "Search result",
            InputCopiedValueId: copiedValueId,
            StepId: Guid.NewGuid());

    private static RecordedControlDescriptor Descriptor(string automationId) =>
        new(
            automationId,
            UiControlType.TextBox,
            automationId,
            UiLocatorKind.AutomationId,
            FallbackToName: false,
            AvaloniaTypeName: nameof(TextBox),
            Warning: null);
}
