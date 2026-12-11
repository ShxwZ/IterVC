#nullable enable
using System.Runtime.InteropServices;

namespace IterVC.SteamVR;

/// <summary>
/// Minimal Direct3D 11 interop that keeps one BGRA texture and updates it from CPU pixels, so the
/// wrist menu can be handed to SteamVR with <c>SetOverlayTexture</c>. Calls COM vtables directly
/// to avoid a graphics dependency. Not thread-safe: use it from a single thread.
/// </summary>
internal sealed unsafe class D3D11TextureUploader : IDisposable
{
    // Vtable slots (IUnknown: 0 QueryInterface, 1 AddRef, 2 Release).
    private const int ReleaseSlot = 2;
    private const int DeviceCreateTexture2DSlot = 5;
    private const int ContextUpdateSubresourceSlot = 48;
    private const int ContextFlushSlot = 111;

    private const int DriverTypeUnknown = 0;
    private const int DriverTypeHardware = 1;
    private const int FactoryEnumAdaptersSlot = 7;
    private static readonly Guid DxgiFactory1Id = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private const uint CreateDeviceBgraSupport = 0x20;
    private const uint SdkVersion = 7;
    private const uint FormatB8G8R8A8Unorm = 87;
    private const uint UsageDefault = 0;
    private const uint BindShaderResource = 0x8;

    private IntPtr _device;
    private IntPtr _context;
    private IntPtr _texture;
    private int _width;
    private int _height;

    private D3D11TextureUploader(IntPtr device, IntPtr context)
    {
        _device = device;
        _context = context;
    }

    /// <summary>
    /// Creates a hardware device on the given DXGI adapter (the one SteamVR renders on), falling back to the
    /// default adapter. Returns null when Direct3D 11 is unavailable.
    /// </summary>
    public static D3D11TextureUploader? TryCreate(int adapterIndex = -1)
    {
        try
        {
            var adapter = adapterIndex >= 0 ? TryGetAdapter(adapterIndex) : IntPtr.Zero;
            int result;
            IntPtr device, context;
            try
            {
                // A specific adapter requires the "unknown" driver type.
                result = D3D11CreateDevice(adapter, adapter == IntPtr.Zero ? DriverTypeHardware : DriverTypeUnknown,
                    IntPtr.Zero, CreateDeviceBgraSupport, IntPtr.Zero, 0, SdkVersion, out device, out _, out context);
            }
            finally { Release(adapter); }

            if (result < 0 && adapter != IntPtr.Zero)
            {
                result = D3D11CreateDevice(IntPtr.Zero, DriverTypeHardware, IntPtr.Zero, CreateDeviceBgraSupport,
                    IntPtr.Zero, 0, SdkVersion, out device, out _, out context);
            }
            if (result < 0 || device == IntPtr.Zero || context == IntPtr.Zero)
            {
                Release(context);
                Release(device);
                return null;
            }

            return new D3D11TextureUploader(device, context);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static IntPtr TryGetAdapter(int index)
    {
        if (CreateDXGIFactory1(DxgiFactory1Id, out var factory) < 0 || factory == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            var enumAdapters = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)
                Slot(factory, FactoryEnumAdaptersSlot);
            return enumAdapters(factory, (uint)index, out var adapter) >= 0 ? adapter : IntPtr.Zero;
        }
        finally { Release(factory); }
    }

    /// <summary>Uploads a tightly packed BGRA frame and returns the native texture pointer.</summary>
    public IntPtr Upload(ReadOnlySpan<byte> bgraPixels, int width, int height)
    {
        ObjectDisposedException.ThrowIf(_device == IntPtr.Zero, this);
        if (bgraPixels.Length < width * height * 4)
            throw new ArgumentException("The frame is smaller than its declared size.", nameof(bgraPixels));

        EnsureTexture(width, height);
        var update = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, byte*, uint, uint, void>)
            Slot(_context, ContextUpdateSubresourceSlot);
        fixed (byte* pixels = bgraPixels)
            update(_context, _texture, 0, IntPtr.Zero, pixels, (uint)(width * 4), (uint)(width * height * 4));

        // SteamVR reads the texture from its own device; make sure the copy was submitted.
        ((delegate* unmanaged[Stdcall]<IntPtr, void>)Slot(_context, ContextFlushSlot))(_context);
        return _texture;
    }

    private void EnsureTexture(int width, int height)
    {
        if (_texture != IntPtr.Zero && _width == width && _height == height) return;

        Release(_texture);
        _texture = IntPtr.Zero;
        var description = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = FormatB8G8R8A8Unorm,
            SampleCount = 1,
            Usage = UsageDefault,
            BindFlags = BindShaderResource
        };

        var create = (delegate* unmanaged[Stdcall]<IntPtr, Texture2DDescription*, IntPtr, out IntPtr, int>)
            Slot(_device, DeviceCreateTexture2DSlot);
        var result = create(_device, &description, IntPtr.Zero, out var texture);
        if (result < 0 || texture == IntPtr.Zero)
            throw new InvalidOperationException($"CreateTexture2D failed with 0x{result:X8}.");

        _texture = texture;
        _width = width;
        _height = height;
    }

    public void Dispose()
    {
        Release(_texture);
        Release(_context);
        Release(_device);
        _texture = _context = _device = IntPtr.Zero;
    }

    private static IntPtr Slot(IntPtr comObject, int slot) => (*(IntPtr**)comObject)[slot];

    private static void Release(IntPtr comObject)
    {
        if (comObject == IntPtr.Zero) return;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(comObject, ReleaseSlot))(comObject);
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr factory);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel,
        out IntPtr immediateContext);

    [StructLayout(LayoutKind.Sequential)]
    private struct Texture2DDescription
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }
}
