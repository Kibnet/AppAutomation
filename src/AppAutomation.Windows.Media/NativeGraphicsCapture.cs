using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.System.WinRT;
using Windows.Win32.System.WinRT.Direct3D11;
using Windows.Win32.System.WinRT.Graphics.Capture;

namespace AppAutomation.Windows.Media;

[SupportedOSPlatform("windows10.0.18362")]
internal sealed unsafe class NativeGraphicsCapture : IDisposable
{
    // WinRT methods are not in the Win32 projection. These are the public
    // IInspectable-derived capture interfaces in Windows.Graphics.Capture.
    private static readonly Guid CaptureItemInterface = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid FreeThreadedPoolFactory = new("589b103f-6bbc-5df5-a991-02e28b3b66d5");
    private static readonly Guid Direct3DDeviceInterface = new("a37624ab-8d5f-4650-9d3e-9eae3d9bc670");
    private const int Inspectable = 6;
    private const int PixelFormat = (int)DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM;

    private nint _device;
    private nint _context;
    private nint _graphicsDevice;
    private nint _pool;
    private nint _session;
    private nint _readback;
    private nint _window;
    private SizeInt32 _size;
    public int SourceRevision { get; private set; }

    public NativeGraphicsCapture(nint handle)
    {
        try
        {
            ID3D11Device* device = null;
            ID3D11DeviceContext* context = null;
            PInvoke.D3D11CreateDevice(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, default,
                D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT, null, 0,
                7, &device, null, &context).ThrowOnFailure();
            _device = (nint)device;
            _context = (nint)context;

            var dxgiDevice = NativeCom.Query(_device, NativeCom.DxgiDevice);
            try
            {
                IInspectable* inspectable = null;
                PInvoke.CreateDirect3D11DeviceFromDXGIDevice((IDXGIDevice*)dxgiDevice, &inspectable).ThrowOnFailure();
                try
                {
                    _graphicsDevice = NativeCom.Query((nint)inspectable, Direct3DDeviceInterface);
                }
                finally
                {
                    NativeCom.Release((nint)inspectable);
                }
            }
            finally
            {
                NativeCom.Release(dxgiDevice);
            }

            OpenWindow(handle);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private NativeGraphicsCapture(NativeGraphicsCapture primary, nint handle)
    {
        _device = NativeCom.Retain(primary._device);
        _context = NativeCom.Retain(primary._context);
        _graphicsDevice = NativeCom.Retain(primary._graphicsDevice);
        try
        {
            OpenWindow(handle);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public NativeGraphicsCapture OpenOwnedWindow(nint handle) => new(this, handle);

    public void OpenWindow(nint handle) => OpenWindow(handle, null);

    private void OpenWindow(nint handle, SizeInt32? renderedSize)
    {
        CloseWindow();
        var factory = NativeCom.Activate("Windows.Graphics.Capture.GraphicsCaptureItem", NativeCom.CaptureItemInterop);
        nint item = 0;
        try
        {
            var iid = CaptureItemInterface;
            ((IGraphicsCaptureItemInterop*)factory)->CreateForWindow(new HWND((void*)handle), &iid, (void**)&item);
            var size = renderedSize.GetValueOrDefault();
            if (!renderedSize.HasValue)
            {
                var itemVtable = NativeCom.Vtable(item);
                NativeCom.Check(((delegate* unmanaged[Stdcall]<nint, SizeInt32*, int>)itemVtable[Inspectable + 1])(item, &size));
            }
            ValidateSize(size);
            var poolFactory = NativeCom.Activate("Windows.Graphics.Capture.Direct3D11CaptureFramePool", FreeThreadedPoolFactory);
            try
            {
                nint pool = 0;
                NativeCom.Check(((delegate* unmanaged[Stdcall]<nint, nint, int, int, SizeInt32, nint*, int>)
                    NativeCom.Vtable(poolFactory)[Inspectable])(poolFactory, _graphicsDevice, PixelFormat, 2, size, &pool));
                _pool = pool;
            }
            finally
            {
                NativeCom.Release(poolFactory);
            }

            nint session = 0;
            NativeCom.Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)
                NativeCom.Vtable(_pool)[Inspectable + 4])(_pool, item, &session));
            _session = session;
            NativeCom.Check(((delegate* unmanaged[Stdcall]<nint, int>)NativeCom.Vtable(_session)[Inspectable])(_session));
            _window = handle;
            _size = size;
            SourceRevision++;
        }
        finally
        {
            NativeCom.Release(item);
            NativeCom.Release(factory);
        }
    }

    public WindowFrame? ReadFrame(WindowFrame? reusable)
    {
        nint frame = 0;
        NativeCom.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)
            NativeCom.Vtable(_pool)[Inspectable + 1])(_pool, &frame));
        if (frame == 0)
            return null;

        var size = default(SizeInt32);
        try
        {
            var vtable = NativeCom.Vtable(frame);
            NativeCom.Check(((delegate* unmanaged[Stdcall]<nint, SizeInt32*, int>)vtable[Inspectable + 2])(frame, &size));
            if (size == _size)
            {
                long renderedAtTicks;
                NativeCom.Check(((delegate* unmanaged[Stdcall]<nint, long*, int>)vtable[Inspectable + 1])(frame, &renderedAtTicks));
                nint surface = 0;
                NativeCom.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)vtable[Inspectable])(frame, &surface));
                try
                {
                    var result = CopySurface(surface, size, reusable);
                    result.SystemRelativeTime = TimeSpan.FromTicks(renderedAtTicks);
                    result.CapturedAt = DateTimeOffset.UtcNow - (Stopwatch.GetElapsedTime(0) - result.SystemRelativeTime);
                    return result;
                }
                finally
                {
                    NativeCom.Release(surface);
                }
            }
        }
        finally
        {
            NativeCom.Close(frame);
        }

        // The size-change frame can be clipped by the old pool. Starting a
        // source for the verified window again obtains an initial frame even
        // if the new content becomes static after that size-change event.
        if (size.Width > 0 && size.Height > 0)
            OpenWindow(_window, size);

        return null;
    }

    private WindowFrame CopySurface(nint surface, SizeInt32 size, WindowFrame? reusable)
    {
        var access = NativeCom.Query(surface, NativeCom.DxgiInterfaceAccess);
        nint texture = 0;
        try
        {
            var iid = NativeCom.Texture2D;
            ((IDirect3DDxgiInterfaceAccess*)access)->GetInterface(&iid, (void**)&texture);
            D3D11_TEXTURE2D_DESC description;
            ((ID3D11Texture2D*)texture)->GetDesc(&description);
            if (description.Width < size.Width || description.Height < size.Height)
                throw new InvalidOperationException("The capture surface is smaller than the window frame.");

            if (_readback == 0)
            {
                description.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
                description.BindFlags = 0;
                description.CPUAccessFlags = D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
                description.MiscFlags = 0;
                ID3D11Texture2D* readback = null;
                ((ID3D11Device*)_device)->CreateTexture2D(&description, null, &readback);
                _readback = (nint)readback;
            }

            var context = (ID3D11DeviceContext*)_context;
            context->CopyResource((ID3D11Resource*)_readback, (ID3D11Resource*)texture);
            D3D11_MAPPED_SUBRESOURCE mapped;
            context->Map((ID3D11Resource*)_readback, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped);
            try
            {
                var result = reusable is not null && reusable.Width == size.Width && reusable.Height == size.Height
                    ? reusable : new WindowFrame(size.Width, size.Height);
                var rowBytes = checked(size.Width * 4);
                for (var y = 0; y < size.Height; y++)
                    new ReadOnlySpan<byte>((byte*)mapped.pData + y * mapped.RowPitch, rowBytes)
                        .CopyTo(result.Pixels.AsSpan(y * rowBytes, rowBytes));
                return result;
            }
            finally
            {
                context->Unmap((ID3D11Resource*)_readback, 0);
            }
        }
        finally
        {
            NativeCom.Release(texture);
            NativeCom.Release(access);
        }
    }

    private static void ValidateSize(SizeInt32 size)
    {
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > WindowFrame.MaximumPixels)
            throw new InvalidOperationException("Unsupported window capture size.");
    }

    private void CloseWindow()
    {
        NativeCom.Close(_session);
        _session = 0;
        NativeCom.Close(_pool);
        _pool = 0;
        NativeCom.Release(ref _readback);
    }

    public void Dispose()
    {
        CloseWindow();
        NativeCom.Release(ref _graphicsDevice);
        NativeCom.Release(ref _context);
        NativeCom.Release(ref _device);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SizeInt32(int Width, int Height);
}

[SupportedOSPlatform("windows8.0")]
internal sealed class WindowsCaptureApartment : IDisposable
{
    public WindowsCaptureApartment() =>
        PInvoke.RoInitialize(RO_INIT_TYPE.RO_INIT_MULTITHREADED).ThrowOnFailure();

    public void Dispose() => PInvoke.RoUninitialize();
}

[SupportedOSPlatform("windows8.0")]
internal static unsafe class NativeCom
{
    public static readonly Guid DxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    public static readonly Guid DxgiInterfaceAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");
    public static readonly Guid Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    public static readonly Guid CaptureItemInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid Closable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

    public static nint* Vtable(nint instance) => *(nint**)instance;
    public static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    public static nint Activate(string className, Guid iid)
    {
        HSTRING classId;
        fixed (char* name = className)
            PInvoke.WindowsCreateString(name, (uint)className.Length, &classId).ThrowOnFailure();
        try
        {
            nint result;
            PInvoke.RoGetActivationFactory(classId, &iid, (void**)&result).ThrowOnFailure();
            return result;
        }
        finally
        {
            PInvoke.WindowsDeleteString(classId);
        }
    }

    public static nint Query(nint instance, Guid iid)
    {
        nint result;
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Vtable(instance)[0])(instance, &iid, &result));
        return result;
    }

    public static void Release(nint instance)
    {
        if (instance != 0)
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Vtable(instance)[2])(instance);
    }

    public static nint Retain(nint instance)
    {
        _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Vtable(instance)[1])(instance);
        return instance;
    }

    public static void Release(ref nint instance)
    {
        Release(instance);
        instance = 0;
    }

    public static void Close(nint instance)
    {
        if (instance == 0)
            return;
        var iid = Closable;
        nint closable = 0;
        if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Vtable(instance)[0])(instance, &iid, &closable) >= 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, int>)Vtable(closable)[6])(closable);
            Release(closable);
        }
        Release(instance);
    }
}
