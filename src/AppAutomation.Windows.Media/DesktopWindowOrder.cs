using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace AppAutomation.Windows.Media;

[SupportedOSPlatform("windows5.0")]
internal static unsafe class DesktopWindowOrder
{
    internal static bool TryRead(List<nint> windows)
    {
        windows.Clear();
        var list = GCHandle.Alloc(windows);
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
}
