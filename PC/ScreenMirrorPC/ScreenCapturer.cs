using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ScreenMirrorPC;

/// <summary>
/// DXGI Desktop Duplication API kullanarak ekranı GPU üzerinden yakalar.
/// Her karede ekranın güncel BGRA32 pixel verisini CPU tarafına kopyalar
/// ve FFmpeg'e ham byte olarak beslenmek üzere hazır hale getirir.
/// </summary>
public sealed class ScreenCapturer : IDisposable
{
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGIOutputDuplication _duplication;
    private readonly int _width;
    private readonly int _height;

    public int Width => _width;
    public int Height => _height;

    public ScreenCapturer(int outputIndex = 0)
    {
        // D3D11 cihazını varsayılan adaptörle oluştur (NVENC de aynı GPU'yu paylaşacak)
        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
            out _device,
            out _context);

        using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
        using var adapterBase = dxgiDevice.GetAdapter();
        using var adapter = adapterBase.QueryInterface<IDXGIAdapter1>();

        var result = adapter.EnumOutputs((uint)outputIndex, out IDXGIOutput? output);
        if (result.Failure || output is null)
        {
            throw new InvalidOperationException($"Ekran çıkışı bulunamadı (index {outputIndex}). HRESULT: {result}");
        }

        using var outputDispose = output;
        using var output1 = output.QueryInterface<IDXGIOutput1>();

        var outputDesc = output.Description;
        _width = outputDesc.DesktopCoordinates.Right - outputDesc.DesktopCoordinates.Left;
        _height = outputDesc.DesktopCoordinates.Bottom - outputDesc.DesktopCoordinates.Top;

        _duplication = output1.DuplicateOutput(_device);
    }

    /// <summary>
    /// Bir sonraki ekran karesini bekler ve BGRA32 ham verisini döner.
    /// timeoutMs süresinde yeni kare gelmezse null döner (ekran değişmedi demektir).
    /// </summary>
    public byte[]? CaptureFrame(int timeoutMs = 500)
    {
        var result = _duplication.AcquireNextFrame((uint)timeoutMs, out var frameInfo, out var desktopResource);

        if (result.Failure)
        {
            // Timeout (DXGI_ERROR_WAIT_TIMEOUT) normaldir — ekranda değişiklik yoktur.
            return null;
        }

        try
        {
            using var texture = desktopResource.QueryInterface<ID3D11Texture2D>();
            var desc = texture.Description;

            // GPU'dan CPU'ya okunabilir bir staging texture oluştur
            var stagingDesc = desc with
            {
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None
            };

            using var stagingTexture = _device.CreateTexture2D(stagingDesc);
            _context.CopyResource(stagingTexture, texture);

            var dataBox = _context.Map(stagingTexture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                var buffer = new byte[_width * _height * 4];
                unsafe
                {
                    var srcPtr = (byte*)dataBox.DataPointer;
                    fixed (byte* dstPtr = buffer)
                    {
                        for (int y = 0; y < _height; y++)
                        {
                            Buffer.MemoryCopy(
                                srcPtr + y * dataBox.RowPitch,
                                dstPtr + y * _width * 4,
                                _width * 4,
                                _width * 4);
                        }
                    }
                }
                return buffer;
            }
            finally
            {
                _context.Unmap(stagingTexture, 0);
            }
        }
        finally
        {
            _duplication.ReleaseFrame();
            desktopResource.Dispose();
        }
    }

    public void Dispose()
    {
        _duplication.Dispose();
        _context.Dispose();
        _device.Dispose();
    }
}
