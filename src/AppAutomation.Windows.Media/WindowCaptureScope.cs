using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace AppAutomation.Windows.Media;

[SupportedOSPlatform("windows5.0")]
internal readonly unsafe struct WindowCaptureScope
{
    private readonly HWND _root;
    private readonly uint _processId;
    private readonly uint _threadId;

    public WindowCaptureScope(nint handle, uint processId)
    {
        _root = new HWND((void*)handle);
        _processId = processId;
        _threadId = PInvoke.GetWindowThreadProcessId(_root, out var actualProcess);
        if (_threadId == 0 || actualProcess != processId)
            throw new InvalidOperationException("The window no longer belongs to the capture session.");
    }

    public bool IsAlive =>
        PInvoke.GetWindowThreadProcessId(_root, out var owner) == _threadId && owner == _processId;

    public nint GetActiveTarget(nint excluded)
    {
        var foreground = (nint)PInvoke.GetForegroundWindow().Value;
        return TryGetOwnedWindow(foreground, (nint)_root.Value, excluded, out _) ? foreground : (nint)_root.Value;
    }

    public nint RequireOwnedWindow(nint window, nint excluded) =>
        TryGetOwnedWindow(window, (nint)_root.Value, excluded, out _)
            ? window : throw new InvalidOperationException("The selected owned window is no longer available for capture.");

    public bool CanCapture(nint window, nint excluded) =>
        IsAlive && (window == (nint)_root.Value || TryGetOwnedWindow(window, (nint)_root.Value, excluded, out _));

    public bool TryGetOwnedWindow(nint window, nint owner, nint excluded, out uint threadId)
    {
        threadId = 0;
        if (window == 0 || window == owner || window == excluded)
            return false;

        var candidate = new HWND((void*)window);
        threadId = PInvoke.GetWindowThreadProcessId(candidate, out var processId);
        if (threadId == 0 || processId != _processId
            || !PInvoke.IsWindowVisible(candidate) || PInvoke.IsIconic(candidate))
            return false;

        return HasVerifiedOwner(window, owner, excluded, _processId, ReadOwner);
    }

    internal static bool HasVerifiedOwner(nint window, nint owner, nint excluded, uint processId,
        Func<nint, (uint ProcessId, nint Owner)> readOwner)
    {
        if (window == owner || owner == 0 || owner == excluded)
            return false;

        for (var depth = 0; depth < 16 && window != 0 && window != excluded; depth++)
        {
            var actual = readOwner(window);
            if (actual.ProcessId != processId)
                return false;
            if (actual.Owner == owner)
                return true;
            window = actual.Owner;
        }

        return false;
    }

    private static (uint ProcessId, nint Owner) ReadOwner(nint window)
    {
        var handle = new HWND((void*)window);
        if (PInvoke.GetWindowThreadProcessId(handle, out var processId) == 0)
            return default;

        return (processId, (nint)PInvoke.GetWindow(handle, GET_WINDOW_CMD.GW_OWNER).Value);
    }
}
