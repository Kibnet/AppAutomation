using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AppAutomation.Abstractions;

namespace AppAutomation.Recorder.Avalonia;

/// <summary>Trusted local host path and the manifest fingerprint printed by its explicit --describe command.</summary>
public sealed record RecorderMethodRunner(string ExecutablePath, string ManifestSha256);

internal enum MethodRunResult { NotStarted, Completed, Failed, Cancelled, Unknown }

internal readonly record struct MethodRunOutcome(MethodRunResult Status, RecorderRunFailure? Failure = null)
{
    internal static MethodRunOutcome FromReply(Guid attempt, RecorderRunMessage? reply)
    {
        if (reply?.Attempt != attempt) return new(MethodRunResult.Unknown);
        return reply.State switch
        {
            "completed" when reply.Failure is null => new(MethodRunResult.Completed),
            "cancelled" when reply.Failure is null => new(MethodRunResult.Cancelled),
            "notStarted" when reply.Failure?.Stage == RecorderRunStage.WindowBinding =>
                new(MethodRunResult.NotStarted, reply.Failure),
            "failed" when reply.Failure is null or { Stage: RecorderRunStage.Execution } =>
                new(MethodRunResult.Failed, reply.Failure),
            "unknown" when reply.Failure?.Stage is RecorderRunStage.Execution or RecorderRunStage.Detach =>
                new(MethodRunResult.Unknown, reply.Failure),
            _ => new(MethodRunResult.Unknown)
        };
    }
}

internal interface IRecorderMethodRunner
{
    Task<IReadOnlySet<RecordedMethodReference>> ReadMethodsAsync(CancellationToken token);
    Task<MethodRunOutcome> RunAsync(RecordedMethodReference reference, Func<(nint Window, nint Overlay)> confirm, CancellationToken token);
}

internal sealed class LocalMethodRunner(RecorderMethodRunner options, string? projectDirectory) : IRecorderMethodRunner
{
    private RecorderRunManifest ReadManifest()
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(options.ExecutablePath)
            || options.ExecutablePath[0] is '\\' or '/'
            || !options.ExecutablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A local Windows method host is required.");
        var manifest = RecorderRunManifest.Load(options.ExecutablePath, options.ManifestSha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        var file = Directory.EnumerateFiles(Path.GetFullPath(projectDirectory), "*.csproj").Single();
        var key = RecorderRunManifest.ProjectKey(file);
        if (manifest.Methods.Any(method => method.ProjectKey != key))
            throw new InvalidDataException("A different authoring project is registered.");
        return manifest;
    }

    public Task<IReadOnlySet<RecordedMethodReference>> ReadMethodsAsync(CancellationToken token) =>
        Task.Run<IReadOnlySet<RecordedMethodReference>>(() => ReadManifest().Methods.Select(method => new RecordedMethodReference(
            method.ProjectKey, method.ScenarioType, method.DeclaringAssembly, method.DeclaringType,
            method.Name, method.StaticReceiver, method.ReturnsTask)).ToHashSet(), token);

    public async Task<MethodRunOutcome> RunAsync(RecordedMethodReference reference,
        Func<(nint Window, nint Overlay)> confirm, CancellationToken token)
    {
        var method = new RecorderMethodId(reference.ProjectKey, reference.ScenarioType, reference.DeclaringAssembly,
            reference.DeclaringType, reference.Name, reference.StaticReceiver, reference.ReturnsTask);
        var sent = false;
        var stage = RecorderRunStage.Preparation;
        using var owner = Process.GetCurrentProcess();
        using var host = new Process();
        try
        {
            var executable = options.ExecutablePath;
            await Task.Run(() =>
            {
                var manifest = ReadManifest();
                if (!manifest.Methods.Contains(method)) throw new InvalidDataException();
                manifest.Verify(executable, token);
                SourceScanning.AuthoringMethodProject.VerifyRunInputs(manifest.Inputs.Keys, manifest.Configuration, token);
            }, token);

            stage = RecorderRunStage.WindowBinding;
            var window = confirm();
            if (window.Window == 0) return new(MethodRunResult.NotStarted, new(stage));
            stage = RecorderRunStage.Preparation;
            var request = new RecorderRunRequest(Guid.NewGuid(), method, owner.Id,
                owner.StartTime.ToUniversalTime().Ticks, window.Window, window.Overlay, options.ManifestSha256);
            host.StartInfo = new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                ArgumentList = { "--run" }
            };
            host.StartInfo.Environment.Remove("APPAUTOMATION_POINTER_TRACE_FILE");
            token.ThrowIfCancellationRequested();
            if (!host.Start()) return new(MethodRunResult.NotStarted, new(stage));
            _ = host.StandardError.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
            var input = host.StandardInput;
            MethodRunOutcome result;
            try
            {
                await input.WriteLineAsync(JsonSerializer.Serialize(request));
                await input.FlushAsync(token);
                var readyLine = await host.StandardOutput.ReadLineAsync(token);
                var ready = readyLine is null ? null : JsonSerializer.Deserialize<RecorderRunMessage>(readyLine);
                if (ready != new RecorderRunMessage(request.Attempt, "ready"))
                {
                    var refusal = ready?.Attempt == request.Attempt && ready is
                        { State: "notStarted", Failure.Stage: RecorderRunStage.Preparation or RecorderRunStage.WindowBinding }
                        ? ready.Failure : new(stage);
                    return new(MethodRunResult.NotStarted, refusal);
                }
                stage = RecorderRunStage.WindowBinding;
                if (confirm() != window) return new(MethodRunResult.NotStarted, new(stage));
                token.ThrowIfCancellationRequested();
                // After this point even a failed write may have reached the host. Never retry.
                sent = true;
                stage = RecorderRunStage.Execution;
                await input.WriteLineAsync(JsonSerializer.Serialize(new RecorderRunMessage(request.Attempt, "invoke")));
                await input.FlushAsync(CancellationToken.None);
                using var interrupt = token.Register(() => Close(input));
                var line = await host.StandardOutput.ReadLineAsync(CancellationToken.None);
                result = MethodRunOutcome.FromReply(request.Attempt,
                    line is null ? null : JsonSerializer.Deserialize<RecorderRunMessage>(line));
                stage = RecorderRunStage.Detach;
            }
            finally
            {
                Close(input);
                if (!sent && !host.HasExited) host.Kill();
                await host.WaitForExitAsync(CancellationToken.None);
            }
            return host.ExitCode == 0 ? result : new(MethodRunResult.Unknown, new(stage));
        }
        catch (OperationCanceledException) when (!sent && token.IsCancellationRequested)
        {
            return new(MethodRunResult.NotStarted);
        }
        catch (Exception error)
        {
            return new(sent ? MethodRunResult.Unknown : MethodRunResult.NotStarted, RecorderRunFailure.Capture(stage, error));
        }

        static void Close(StreamWriter input)
        {
            try { input.Close(); }
            catch (IOException) { /* The host has already disconnected. */ }
        }
    }
}
