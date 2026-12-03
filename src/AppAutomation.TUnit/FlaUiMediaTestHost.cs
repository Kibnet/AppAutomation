using AppAutomation.Session.Contracts;
using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Capabilities.TestFramework;
using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Configurations;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.TestFramework;
using Microsoft.Testing.Platform.Logging;
using Microsoft.Testing.Platform.Messages;
using Microsoft.Testing.Platform.Requests;
using Microsoft.Testing.Platform.TestHost;
using Microsoft.Testing.Platform.TestHostControllers;
using Microsoft.Testing.Platform.TestHostOrchestrator;

namespace AppAutomation.TUnit;

/// <summary>Adds final-result media at TUnit registration in the FlaUI test project.</summary>
public static class FlaUiMediaTestHost
{
    public static void RegisterTUnit(
        ITestApplicationBuilder builder, string[] args, Action<ITestApplicationBuilder, string[]> registerTUnit)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(registerTUnit);
        var setting = Environment.GetEnvironmentVariable("APPAUTOMATION_FLAUI_FAILURE_MEDIA")?.Trim();
        var recordVideo = string.IsNullOrEmpty(setting) || string.Equals(setting, "png-and-mp4", StringComparison.OrdinalIgnoreCase);
        if (!recordVideo && !string.Equals(setting, "png-only", StringComparison.OrdinalIgnoreCase))
        {
            registerTUnit(builder, args);
            return;
        }

        var results = new FlaUiMediaResults(recordVideo);
        // Only TUnit sees the forwarding builder. Other hooks, including TRX,
        // are registered by MTP, against the original application builder.
        registerTUnit(new MediaBuilder(builder, results), args);
        DesktopFailureMedia.Register = results.BeginForCurrentTest;
        FlaUiMediaResults.BeforeWindowCleanup = results.DetachBeforeCleanupAsync;
    }

    // Keep the registered framework and its capabilities. A consumer of the
    // already-published result would race TRX/IDE readers of its properties.
    private sealed class MediaBuilder(ITestApplicationBuilder builder, FlaUiMediaResults results) : ITestApplicationBuilder
    {
        public ITestHostManager TestHost => builder.TestHost;
        public ITestHostControllersManager TestHostControllers => builder.TestHostControllers;
        public ICommandLineManager CommandLine => builder.CommandLine;
        // These are forwarding members of the pinned builder interface only.
#pragma warning disable TPEXP
        public ITestHostOrchestratorManager TestHostOrchestrator => builder.TestHostOrchestrator;
        public IConfigurationManager Configuration => builder.Configuration;
        public ILoggingManager Logging => builder.Logging;
#pragma warning restore TPEXP

        public ITestApplicationBuilder RegisterTestFramework(
            Func<IServiceProvider, ITestFrameworkCapabilities> capabilitiesFactory,
            Func<ITestFrameworkCapabilities, IServiceProvider, ITestFramework> frameworkFactory)
        {
            builder.RegisterTestFramework(capabilitiesFactory,
                (capabilities, services) => new MediaFramework(frameworkFactory(capabilities, services), results));
            return this;
        }

        public Task<ITestApplication> BuildAsync() => builder.BuildAsync();
    }

    private sealed class MediaFramework(ITestFramework framework, FlaUiMediaResults results) : ITestFramework, IDataProducer
    {
        public string Uid => framework.Uid;
        public string Version => framework.Version;
        public string DisplayName => framework.DisplayName;
        public string Description => framework.Description;
        public Type[] DataTypesProduced => (framework as IDataProducer)?.DataTypesProduced ?? [];

        public Task<bool> IsEnabledAsync() => framework.IsEnabledAsync();
        public Task<CreateTestSessionResult> CreateTestSessionAsync(CreateTestSessionContext context) => framework.CreateTestSessionAsync(context);
        public async Task<CloseTestSessionResult> CloseTestSessionAsync(CloseTestSessionContext context)
        {
            try { return await framework.CloseTestSessionAsync(context).ConfigureAwait(false); }
            finally { await results.DiscardUnreportedAsync(context.SessionUid.Value).ConfigureAwait(false); }
        }
        // The pinned MTP 2.3.2 exposes context construction as a preview API.
        // Forward the same request, completion notification and cancellation.
#pragma warning disable TPEXP
        public Task ExecuteRequestAsync(ExecuteRequestContext context)
        {
            if (context.Request is RunTestExecutionRequest && !context.CancellationToken.IsCancellationRequested)
                FailureMediaAttempt.DeleteExpiredMedia();

            return framework.ExecuteRequestAsync(new ExecuteRequestContext(
                context.Request, new MediaMessageBus(context.MessageBus, results, context.CancellationToken),
                new CompletionNotifier(context), context.CancellationToken));
        }
#pragma warning restore TPEXP
    }

#pragma warning disable TPEXP
    private sealed class CompletionNotifier(ExecuteRequestContext context) : IExecuteRequestCompletionNotifier
#pragma warning restore TPEXP
    {
        public void Complete() => context.Complete();
    }

    private sealed class MediaMessageBus(IMessageBus bus, FlaUiMediaResults results, CancellationToken runCancellation) : IMessageBus
    {
        public async Task PublishAsync(IDataProducer producer, IData data)
        {
            if (data is TestNodeUpdateMessage update)
                data = await results.CompleteAsync(update, runCancellation).ConfigureAwait(false);
            await bus.PublishAsync(producer, data).ConfigureAwait(false);
        }
    }
}
