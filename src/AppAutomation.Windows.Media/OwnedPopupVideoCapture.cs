using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;

namespace AppAutomation.Windows.Media;

[SupportedOSPlatform("windows10.0.18362")]
internal sealed unsafe class OwnedPopupVideoCapture(WindowCaptureScope scope, NativeGraphicsCapture primary, nint excluded)
    : IDisposable
{
    private const int MaxSources = 4;
    private readonly Dictionary<nint, PopupSource> _sources = new();
    private readonly List<PopupWindow> _candidates = new(MaxSources);
    private readonly List<nint> _windows = new();
    private readonly List<VideoWindowLayer> _layers = new();
    private nint _owner;
    private WindowFrame? _composed;

    public WindowFrame ReadFrame(nint owner, WindowFrame main, out bool changed)
    {
        var showedPopups = _layers.Count != 0;
        _layers.Clear();
        _candidates.Clear();
        if (owner != _owner)
        {
            DisposeSources();
            _owner = owner;
        }

        if (!scope.CanCapture(owner, excluded) || !TryReadBounds(owner, out var mainBounds)
            || mainBounds.Size != new Size(main.Width, main.Height) || !ReadWindowOrder())
        {
            DisposeSources();
            changed = showedPopups;
            return main;
        }

        // Enumerate window identities in Z order; capture only verified descendants of the current target.
        foreach (var window in _windows)
        {
            if (!scope.TryGetOwnedWindow(window, owner, excluded, out var threadId)
                || !TryReadBounds(window, out var bounds))
                continue;

            _candidates.Add(new PopupWindow(window, threadId, bounds));
            if (_candidates.Count == MaxSources)
                break;
        }

        foreach (var window in _sources.Keys.Where(window => !_candidates.Exists(candidate => candidate.Handle == window)).ToArray())
            RemoveSource(window);

        foreach (var candidate in _candidates)
            if (TryReadLayer(candidate, owner) is { } layer)
                _layers.Add(layer);

        if (_layers.Count > 0
            && (!scope.CanCapture(owner, excluded) || !TryReadBounds(owner, out var currentBounds) || currentBounds != mainBounds))
        {
            _layers.Clear();
            DisposeSources();
        }

        // The base window can be static while a popup opens, redraws or closes.
        changed = showedPopups || _layers.Count != 0;
        if (_layers.Count == 0)
            return main;

        _composed = VideoWindowComposition.Compose(main, mainBounds, _layers, _composed);
        return _composed;
    }

    private VideoWindowLayer? TryReadLayer(PopupWindow popup, nint owner)
    {
        var (window, threadId, bounds) = popup;
        if (!scope.TryGetOwnedWindow(window, owner, excluded, out var currentThread) || currentThread != threadId)
            return null;

        if (!_sources.TryGetValue(window, out var source) || source.ThreadId != threadId)
        {
            RemoveSource(window);
            _sources.Add(window, source = new PopupSource(threadId));
        }

        if (source.Unavailable)
            return null;

        try
        {
            var capture = source.Capture ??= primary.OpenOwnedWindow(window);
            if (capture.ReadFrame(source.Frame) is { } frame)
            {
                source.Frame = frame;
                source.Revision = capture.SourceRevision;
            }

            if (source.Frame is not { } current || source.Revision != capture.SourceRevision
                || bounds.Size != new Size(current.Width, current.Height)
                || !scope.TryGetOwnedWindow(window, owner, excluded, out currentThread) || currentThread != threadId
                || !TryReadBounds(window, out var currentBounds) || currentBounds != bounds)
                return null;

            return new VideoWindowLayer(bounds, current);
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException
            or ArgumentException or UnauthorizedAccessException)
        {
            // Popups can disappear between enumeration and CreateForWindow. The base recording continues.
            source.Dispose();
            source.Unavailable = true;
            return null;
        }
    }

    private bool ReadWindowOrder()
    {
        _windows.Clear();
        var list = GCHandle.Alloc(_windows);
        try
        {
            return PInvoke.EnumWindows(&AppendWindow, new LPARAM(GCHandle.ToIntPtr(list)));
        }
        finally
        {
            list.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static BOOL AppendWindow(HWND window, LPARAM parameter)
    {
        ((List<nint>)GCHandle.FromIntPtr(parameter.Value).Target!).Add((nint)window.Value);
        return true;
    }

    private static bool TryReadBounds(nint window, out Rectangle bounds)
    {
        var handle = new HWND((void*)window);
        RECT rect = default;
        uint cloaked = 0;
        if (PInvoke.DwmGetWindowAttribute(handle, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(uint)).Failed
            || cloaked != 0
            || PInvoke.DwmGetWindowAttribute(handle, DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS, &rect, (uint)sizeof(RECT)).Failed)
        {
            bounds = default;
            return false;
        }

        bounds = Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom);
        return VideoWindowComposition.IsSupportedSize(bounds);
    }

    private void RemoveSource(nint window)
    {
        if (_sources.Remove(window, out var source))
            source.Dispose();
    }

    private void DisposeSources()
    {
        foreach (var source in _sources.Values)
            source.Dispose();
        _sources.Clear();
    }

    public void Dispose() => DisposeSources();

    private readonly record struct PopupWindow(nint Handle, uint ThreadId, Rectangle Bounds);

    private sealed class PopupSource(uint threadId) : IDisposable
    {
        public uint ThreadId { get; } = threadId;
        public NativeGraphicsCapture? Capture { get; set; }
        public WindowFrame? Frame { get; set; }
        public int Revision { get; set; }
        public bool Unavailable { get; set; }

        public void Dispose()
        {
            Capture?.Dispose();
            Capture = null;
            Frame = null;
        }
    }
}
