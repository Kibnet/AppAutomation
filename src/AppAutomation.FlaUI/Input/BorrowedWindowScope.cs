using System.Diagnostics;
using System.Runtime.InteropServices;
using AppAutomation.Abstractions;
using FlaUI.Core.AutomationElements;

namespace AppAutomation.FlaUI.Input;

// Only the one-shot method host installs a scope. All its threads, including delayed
// callbacks, must obey the same boundary. Do not remove the revoked scope on cancellation.
internal sealed class BorrowedWindowScope
{
    private readonly RecorderRunRequest _request;
    private readonly object _input = new();
    private volatile bool _revoked;
    private static volatile BorrowedWindowScope? _current;
    internal static BorrowedWindowScope? Current => _current;

    internal BorrowedWindowScope(RecorderRunRequest request)
    {
        _request = request;
        using var owner = Process.GetProcessById(request.ProcessId);
        if (owner.StartTime.ToUniversalTime().Ticks != request.StartedUtcTicks ||
            request.Window == 0 || !Owns((nint)request.Window))
            throw new InvalidOperationException("The recording window is no longer available.");
    }

    internal void Enter()
    {
        if (_current is not null) throw new InvalidOperationException("Only one method can run in a host.");
        _current = this;
        Verify();
    }

    internal void Revoke()
    {
        _revoked = true;
        // Drain the currently injected key chord/value write before the host may exit.
        // Pointer gestures have their own cancellation and release in PointerSession.
        lock (_input) { }
    }

    internal static void Send(AutomationElement target, Action input)
    {
        if (Current is null) { input(); return; }
        Send(input, DesktopPointerTargetResolver.FindWindow(target));
    }

    internal static void Send(Action input, nint? target = null)
    {
        if (Current is not { } scope) { input(); return; }
        lock (scope._input)
        {
            scope.Verify(target);
            input();
        }
    }

    internal void Verify(nint? target = null)
    {
        if (!_revoked && (target is null || Owns(target.Value)) && Owns(WindowsPointerBackend.ForegroundWindow))
            return;

        // A later focus change must not let a retry or a fallback resume input.
        _revoked = true;
        throw new PointerInterferenceException("The recording window lost ownership.");
    }

    internal bool Owns(nint handle) =>
        BelongsTo(handle, (nint)_request.Window, _request.ProcessId, this);

    internal static bool BelongsTo(nint handle, nint owner, int processId, BorrowedWindowScope? scope = null)
    {
        for (var root = WindowsPointerBackend.RootWindow(handle); root != 0; root = GetWindow(root, 4 /* GW_OWNER */))
        {
            if (scope is not null && (scope._revoked || root == (nint)scope._request.Overlay)
                || WindowsPointerBackend.WindowProcess(root) != processId) return false;
            if (root == owner) return true;
        }
        return false;
    }

    internal static AutomationElement[] Roots(AutomationElement[] roots)
    {
        if (Current is not { } scope) return roots;
        scope.Verify();
        return roots.Where(root => scope.Owns(root.Properties.NativeWindowHandle.ValueOrDefault)).ToArray();
    }

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);
}

internal static class ScopedKeyboard
{
    internal static void Type(string text) => BorrowedWindowScope.Send(() => global::FlaUI.Core.Input.Keyboard.Type(text));
    internal static void Type(global::FlaUI.Core.WindowsAPI.VirtualKeyShort key) =>
        BorrowedWindowScope.Send(() => global::FlaUI.Core.Input.Keyboard.Type(key));
    internal static void TypeSimultaneously(global::FlaUI.Core.WindowsAPI.VirtualKeyShort first, global::FlaUI.Core.WindowsAPI.VirtualKeyShort second) =>
        BorrowedWindowScope.Send(() => global::FlaUI.Core.Input.Keyboard.TypeSimultaneously(first, second));
}
