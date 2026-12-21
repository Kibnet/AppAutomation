using System.Diagnostics;
using System.Runtime.InteropServices;
using AppAutomation.Session.Contracts;
using AppAutomation.FlaUI.Input;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Tools;
using FlaUI.UIA3;
using System.Runtime.ExceptionServices;

namespace AppAutomation.FlaUI.Session;

public sealed class DesktopAppSession : IDisposable
{
    private const int UiAutomationTimeoutHResult = unchecked((int)0x80131505);

    private readonly Application? _application;
    private readonly UIA3Automation _automation;
    private readonly Action? _disposeCallback;
    private readonly IDisposable _pointerSession;
    private readonly IDesktopFailureCapture? _failureMedia;
    private bool _disposed;

    private DesktopAppSession(
        Application? application,
        UIA3Automation automation,
        Window mainWindow,
        ConditionFactory conditionFactory,
        Action? disposeCallback,
        IDesktopFailureCapture? failureMedia)
    {
        _application = application;
        _automation = automation;
        _disposeCallback = disposeCallback;
        _failureMedia = failureMedia;
        MainWindow = mainWindow;
        ConditionFactory = conditionFactory;
        _pointerSession = DesktopPointer.RegisterSession(mainWindow);
    }

    public Window MainWindow { get; }

    public ConditionFactory ConditionFactory { get; }

    internal static DesktopAppSession Borrow(IntPtr handle)
    {
        var automation = new UIA3Automation();
        try
        {
            var window = automation.FromHandle(handle).AsWindow();
            return new DesktopAppSession(null, automation, window,
                new ConditionFactory(new UIA3PropertyLibrary()), null, null);
        }
        catch
        {
            automation.Dispose();
            throw;
        }
    }

    public static DesktopAppSession Launch(DesktopAppLaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.ExecutablePath))
        {
            throw new ArgumentException("ExecutablePath is required.", nameof(options));
        }

        if (options.MainWindowTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MainWindowTimeout must be greater than zero.");
        }

        if (options.PollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "PollInterval must be greater than zero.");
        }

        var executablePath = Path.GetFullPath(options.ExecutablePath);
        if (!File.Exists(executablePath))
        {
            throw new FileNotFoundException("Desktop app executable was not found.", executablePath);
        }

        var workingDirectory = options.WorkingDirectory;
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            workingDirectory = Path.GetDirectoryName(executablePath);
        }

        var startInfo = CreateProcessStartInfo(options, executablePath, workingDirectory);

        var application = Application.Launch(startInfo);
        var automation = new UIA3Automation();
        IDesktopFailureCapture? failureMedia = null;

        try
        {
            var mainWindow = WaitForMainWindow(
                () => application.GetMainWindow(automation),
                options.MainWindowTimeout,
                options.PollInterval);

            failureMedia = StartFailureMedia(mainWindow, application.ProcessId);
            DesktopWindowPlacementService.Apply(application, mainWindow, options);
            WaitForAutomationTree(mainWindow, options.MainWindowTimeout, options.PollInterval);

            var conditionFactory = new ConditionFactory(new UIA3PropertyLibrary());
            return new DesktopAppSession(application, automation, mainWindow, conditionFactory, options.DisposeCallback, failureMedia);
        }
        catch (Exception launchException)
        {
            var cleanupExceptions = new List<Exception>();
            // A setup error may occur just after the source was armed. Detach
            // within the capture budget before destroying the available window.
            if (failureMedia is not null)
                TryCleanup(() => failureMedia.DetachAsync().GetAwaiter().GetResult(), cleanupExceptions);
            TryCleanup(automation.Dispose, cleanupExceptions);
            TryCleanup(() => TryTerminateApplication(application), cleanupExceptions);
            TryCleanup(application.Dispose, cleanupExceptions);
            TryCleanup(options.DisposeCallback, cleanupExceptions);
            AttachCleanupExceptions(launchException, cleanupExceptions);
            ExceptionDispatchInfo.Capture(launchException).Throw();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _failureMedia?.RequestStop();
        var cleanupExceptions = new List<Exception>();
        try
        {
            // Pointer cleanup needs the application and automation tree to remain alive.
            TryCleanup(_pointerSession.Dispose, cleanupExceptions);
            TryCleanup(_automation.Dispose, cleanupExceptions);
            if (_application is not null)
            {
                TryCleanup(() => TryTerminateApplication(_application), cleanupExceptions);
                TryCleanup(_application.Dispose, cleanupExceptions);
            }
        }
        finally
        {
            try
            {
                TryCleanup(_disposeCallback, cleanupExceptions);
            }
            finally
            {
                GC.SuppressFinalize(this);
            }
        }

        if (cleanupExceptions.Count > 0)
        {
            throw new AggregateException("Desktop session cleanup failed.", cleanupExceptions);
        }
    }

    private static IDesktopFailureCapture? StartFailureMedia(Window mainWindow, int processId) =>
        DesktopFailureMedia.Register?.Invoke(path => new FlaUiFailureCapture(mainWindow, processId, path));

    internal static ProcessStartInfo CreateProcessStartInfo(
        DesktopAppLaunchOptions options,
        string executablePath,
        string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        if (options.Arguments.Any(static argument => argument is null))
        {
            throw new ArgumentException("Arguments cannot contain null values.", nameof(options));
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? Path.GetDirectoryName(executablePath) ?? string.Empty
                : workingDirectory,
            UseShellExecute = false
        };

        foreach (var argument in options.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var environmentVariable in options.EnvironmentVariables)
        {
            if (string.IsNullOrWhiteSpace(environmentVariable.Key))
            {
                throw new ArgumentException("Environment variable names cannot be empty.", nameof(options));
            }

            if (environmentVariable.Value is null)
            {
                _ = startInfo.Environment.Remove(environmentVariable.Key);
            }
            else
            {
                startInfo.Environment[environmentVariable.Key] = environmentVariable.Value;
            }
        }

        return startInfo;
    }

    internal static T WaitForMainWindow<T>(Func<T?> findWindow, TimeSpan timeout, TimeSpan pollInterval)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(findWindow);

        Exception? lastTransientFailure = null;
        var result = Retry.WhileNull(
            () =>
            {
                try
                {
                    return findWindow();
                }
                catch (TimeoutException exception)
                {
                    lastTransientFailure = exception;
                    return null;
                }
                catch (COMException exception) when (exception.HResult == UiAutomationTimeoutHResult)
                {
                    lastTransientFailure = exception;
                    return null;
                }
            },
            timeout: timeout,
            interval: pollInterval,
            throwOnTimeout: false);

        return result.Result
            ?? throw new TimeoutException("Main window was not found within timeout.", lastTransientFailure);
    }

    private static void WaitForAutomationTree(Window mainWindow, TimeSpan timeout, TimeSpan pollInterval)
    {
        var stopwatch = Stopwatch.StartNew();

        while (stopwatch.Elapsed < timeout)
        {
            try
            {
                if (mainWindow.IsAvailable && mainWindow.FindAllDescendants().Length > 0)
                {
                    return;
                }
            }
            catch
            {
                // The automation tree can be transient while the window is initializing.
            }

            Thread.Sleep(pollInterval);
        }

        throw new TimeoutException("Main window automation tree was not ready within timeout.");
    }

    private static void TryTerminateApplication(Application application)
    {
        try
        {
            if (!application.HasExited)
            {
                application.Close();
            }
        }
        catch
        {
            // Best effort close.
        }

        try
        {
            if (!application.HasExited)
            {
                application.Kill();
            }
        }
        catch
        {
            // Best effort kill.
        }
    }

    private static void TryCleanup(Action? cleanupAction, List<Exception> exceptions)
    {
        if (cleanupAction is null)
        {
            return;
        }

        try
        {
            cleanupAction();
        }
        catch (Exception ex)
        {
            exceptions.Add(ex);
        }
    }

    private static void AttachCleanupExceptions(Exception launchException, List<Exception>? cleanupExceptions)
    {
        if (cleanupExceptions is null || cleanupExceptions.Count == 0)
        {
            return;
        }

        launchException.Data["AppAutomation.CleanupException"] = cleanupExceptions.Count == 1
            ? cleanupExceptions[0]
            : new AggregateException(cleanupExceptions);
    }
}
