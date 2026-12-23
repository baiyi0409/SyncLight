using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using ResultCode = Vortice.DXGI.ResultCode;

namespace SyncLight.Services.ScreenCapture
{
    public enum CaptureOutcome
    {
        Success,
        /// <summary>
        /// 桌面没有新帧，调用方缓冲区保持上一次成功捕获的内容（几何未变化时仍然有效）
        /// </summary>
        NoChange,
        Failed
    }

    internal interface IScreenCaptureSession : IDisposable
    {
        string Name { get; }

        CaptureOutcome Capture(IReadOnlyList<Rectangle> strips, IReadOnlyList<byte[]> buffers, int timeoutMs, out int[] strides);
    }

    /// <summary>
    /// 屏幕条带捕获器：优先使用 DXGI Desktop Duplication（GPU 端只拷边缘条带，适合游戏/全屏/低占用），
    /// 失败时自动回退到 GDI CopyFromScreen。
    /// </summary>
    public sealed class ScreenCaptureSession : IDisposable
    {
        private readonly Screen _screen;
        private IScreenCaptureSession? _inner;
        private bool _dxgiUnavailable;
        private bool _disposed;

        public ScreenCaptureSession(Screen screen)
        {
            _screen = screen;
        }

        public string BackendName => _inner?.Name ?? "None";

        public bool IsDxgi => _inner is DxgiScreenCaptureSession;

        public CaptureOutcome Capture(IReadOnlyList<Rectangle> strips, IReadOnlyList<byte[]> buffers, int timeoutMs, out int[] strides)
        {
            strides = new int[strips.Count];
            if (_disposed)
                return CaptureOutcome.Failed;

            if (_inner == null)
            {
                if (!_dxgiUnavailable)
                {
                    var dxgi = DxgiScreenCaptureSession.TryCreate(_screen);
                    if (dxgi != null)
                    {
                        _inner = dxgi;
                    }
                    else
                    {
                        _dxgiUnavailable = true;
                    }
                }

                _inner ??= new GdiScreenCaptureSession(_screen);
            }

            CaptureOutcome outcome;
            try
            {
                outcome = _inner.Capture(strips, buffers, timeoutMs, out strides);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Screen capture failed: " + ex.Message);
                outcome = CaptureOutcome.Failed;
            }

            if (outcome == CaptureOutcome.Failed && _inner is DxgiScreenCaptureSession)
            {
                // DXGI 失效（显卡切换、远程桌面、分辨率变化等）时回退 GDI
                _dxgiUnavailable = true;
                DisposeInner();
                _inner = new GdiScreenCaptureSession(_screen);
                try
                {
                    return _inner.Capture(strips, buffers, timeoutMs, out strides);
                }
                catch
                {
                    return CaptureOutcome.Failed;
                }
            }

            return outcome;
        }

        private void DisposeInner()
        {
            try { _inner?.Dispose(); } catch { /* ignored */ }
            _inner = null;
        }

        /// <summary>
        /// 重置捕获会话，下一次 Capture 会重新初始化底层捕获（DXGI 首次捕获必定拿到最新一帧）
        /// </summary>
        public void Reset()
        {
            DisposeInner();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            DisposeInner();
        }
    }

    /// <summary>
    /// GDI 回退实现：每条边带用一张小位图截取并拷贝为 BGRA 字节
    /// </summary>
    internal sealed class GdiScreenCaptureSession : IScreenCaptureSession
    {
        private sealed class StripBitmap : IDisposable
        {
            public Bitmap? Bitmap;
            public Graphics? Graphics;
            public int Width;
            public int Height;

            public void Ensure(int width, int height)
            {
                if (Bitmap != null && Width == width && Height == height)
                    return;
                Dispose();
                Width = width;
                Height = height;
                Bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                Graphics = Graphics.FromImage(Bitmap);
            }

            public void Dispose()
            {
                Graphics?.Dispose();
                Bitmap?.Dispose();
                Graphics = null;
                Bitmap = null;
            }
        }

        private readonly Screen _screen;
        private readonly Dictionary<int, StripBitmap> _bitmaps = new();

        public GdiScreenCaptureSession(Screen screen)
        {
            _screen = screen;
        }

        public string Name => "GDI";

        public CaptureOutcome Capture(IReadOnlyList<Rectangle> strips, IReadOnlyList<byte[]> buffers, int timeoutMs, out int[] strides)
        {
            strides = new int[strips.Count];
            var bounds = _screen.Bounds;

            for (int i = 0; i < strips.Count; i++)
            {
                var strip = strips[i];
                int width = Math.Max(1, strip.Width);
                int height = Math.Max(1, strip.Height);
                int rowBytes = width * 4;

                if (buffers[i].Length < rowBytes * height)
                    return CaptureOutcome.Failed;

                if (!_bitmaps.TryGetValue(i, out var bitmap))
                {
                    bitmap = new StripBitmap();
                    _bitmaps[i] = bitmap;
                }
                bitmap.Ensure(width, height);

                try
                {
                    bitmap.Graphics!.CopyFromScreen(bounds.X + strip.X, bounds.Y + strip.Y, 0, 0,
                        new System.Drawing.Size(width, height), CopyPixelOperation.SourceCopy);

                    var data = bitmap.Bitmap!.LockBits(new Rectangle(0, 0, width, height),
                        ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        for (int y = 0; y < height; y++)
                        {
                            Marshal.Copy(data.Scan0 + y * data.Stride, buffers[i], y * rowBytes, rowBytes);
                        }
                    }
                    finally
                    {
                        bitmap.Bitmap.UnlockBits(data);
                    }

                    strides[i] = rowBytes;
                }
                catch
                {
                    // 截图失败：清空该条带为黑色
                    Array.Clear(buffers[i], 0, rowBytes * height);
                    strides[i] = rowBytes;
                }
            }

            return CaptureOutcome.Success;
        }

        public void Dispose()
        {
            foreach (var bitmap in _bitmaps.Values)
                bitmap.Dispose();
            _bitmaps.Clear();
        }
    }

    /// <summary>
    /// DXGI Desktop Duplication 实现：每帧把需要的条带直接从 GPU 纹理拷到小 staging 纹理，
    /// 只读回边缘的几万字节，CPU/内存占用都很低，并且能抓到硬件加速的全屏画面。
    /// </summary>
    internal sealed class DxgiScreenCaptureSession : IScreenCaptureSession
    {
        private readonly ID3D11Device _device;
        private readonly ID3D11DeviceContext _context;
        private readonly IDXGIOutputDuplication _duplication;
        private readonly Rectangle _outputBounds;
        private readonly Rectangle _screenBounds;
        private readonly Dictionary<(int Width, int Height, Format Format), ID3D11Texture2D> _stagingTextures = new();
        private bool _disposed;

        private DxgiScreenCaptureSession(ID3D11Device device, ID3D11DeviceContext context,
            IDXGIOutputDuplication duplication, Rectangle outputBounds, Rectangle screenBounds)
        {
            _device = device;
            _context = context;
            _duplication = duplication;
            _outputBounds = outputBounds;
            _screenBounds = screenBounds;
        }

        public string Name => "DXGI";

        public static DxgiScreenCaptureSession? TryCreate(Screen screen)
        {
            try
            {
                var screenBounds = screen.Bounds;
                var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();

                for (int adapterIndex = 0; adapterIndex < 8; adapterIndex++)
                {
                    if (factory.EnumAdapters1(adapterIndex, out var adapter).Failure)
                        break;

                    try
                    {
                        for (int outputIndex = 0; outputIndex < 8; outputIndex++)
                        {
                            if (adapter.EnumOutputs(outputIndex, out var output).Failure)
                                break;

                            try
                            {
                                var desc = output.Description;
                                var rect = desc.DesktopCoordinates;
                                bool nameMatch = string.Equals(desc.DeviceName, screen.DeviceName, StringComparison.OrdinalIgnoreCase);
                                bool boundsMatch = rect.Left == screenBounds.Left && rect.Top == screenBounds.Top &&
                                                   rect.Right == screenBounds.Right && rect.Bottom == screenBounds.Bottom;
                                if (!nameMatch && !boundsMatch)
                                    continue;
                                if (!desc.AttachedToDesktop || desc.Rotation != ModeRotation.Identity)
                                    continue;

                                var levels = new[]
                                {
                                    FeatureLevel.Level_11_1,
                                    FeatureLevel.Level_11_0,
                                    FeatureLevel.Level_10_1,
                                    FeatureLevel.Level_10_0
                                };

                                var createResult = D3D11.D3D11CreateDevice(adapter, DriverType.Unknown,
                                    DeviceCreationFlags.BgraSupport, levels,
                                    out ID3D11Device device, out ID3D11DeviceContext context);
                                if (createResult.Failure || device == null || context == null)
                                {
                                    device?.Dispose();
                                    context?.Dispose();
                                    continue;
                                }

                                IDXGIOutputDuplication? duplication = null;
                                try
                                {
                                    using var output1 = output.QueryInterface<IDXGIOutput1>();
                                    duplication = output1.DuplicateOutput(device);
                                }
                                catch (Exception ex)
                                {
                                    Debug.WriteLine("DuplicateOutput failed: " + ex.Message);
                                }

                                if (duplication == null)
                                {
                                    device.Dispose();
                                    context.Dispose();
                                    continue;
                                }

                                var outputBounds = new Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                                return new DxgiScreenCaptureSession(device, context, duplication, outputBounds, screenBounds);
                            }
                            finally
                            {
                                output.Dispose();
                            }
                        }
                    }
                    finally
                    {
                        adapter.Dispose();
                    }
                }

                factory.Dispose();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("DXGI capture init failed: " + ex.Message);
            }

            return null;
        }

        public CaptureOutcome Capture(IReadOnlyList<Rectangle> strips, IReadOnlyList<byte[]> buffers, int timeoutMs, out int[] strides)
        {
            strides = new int[strips.Count];
            if (_disposed)
                return CaptureOutcome.Failed;

            IDXGIResource? desktopResource = null;
            bool frameAcquired = false;

            try
            {
                var acquire = _duplication.AcquireNextFrame(timeoutMs, out _, out desktopResource);
                if (acquire.Code == ResultCode.WaitTimeout.Code)
                    return CaptureOutcome.NoChange;
                if (acquire.Failure || desktopResource == null)
                    return CaptureOutcome.Failed;

                frameAcquired = true;
                using var texture = desktopResource.QueryInterface<ID3D11Texture2D>();
                var texDesc = texture.Description;
                var format = texDesc.Format;

                bool swapRedBlue;
                if (format == Format.B8G8R8A8_UNorm || format == Format.B8G8R8X8_UNorm || format == Format.B8G8R8A8_UNorm_SRgb)
                {
                    swapRedBlue = false;
                }
                else if (format == Format.R8G8B8A8_UNorm || format == Format.R8G8B8A8_UNorm_SRgb)
                {
                    swapRedBlue = true;
                }
                else
                {
                    // 不支持的格式（如 HDR FP16）让上层回退 GDI
                    return CaptureOutcome.Failed;
                }

                for (int i = 0; i < strips.Count; i++)
                {
                    var strip = strips[i];
                    int width = Math.Max(1, strip.Width);
                    int height = Math.Max(1, strip.Height);
                    int rowBytes = width * 4;
                    if (buffers[i].Length < rowBytes * height)
                        return CaptureOutcome.Failed;

                    int x = strip.X + _screenBounds.Left - _outputBounds.Left;
                    int y = strip.Y + _screenBounds.Top - _outputBounds.Top;
                    if (x < 0 || y < 0 || x + width > texDesc.Width || y + height > texDesc.Height)
                        return CaptureOutcome.Failed;

                    var staging = GetStagingTexture(width, height, format);
                    _context.CopySubresourceRegion(staging, 0, 0, 0, 0, texture, 0,
                        new Box(x, y, 0, x + width, y + height, 1));

                    var mapped = _context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    try
                    {
                        for (int row = 0; row < height; row++)
                        {
                            IntPtr src = mapped.DataPointer + row * mapped.RowPitch;
                            int dstOffset = row * rowBytes;
                            Marshal.Copy(src, buffers[i], dstOffset, rowBytes);

                            if (swapRedBlue)
                            {
                                var buffer = buffers[i];
                                for (int px = dstOffset; px < dstOffset + rowBytes; px += 4)
                                {
                                    (buffer[px], buffer[px + 2]) = (buffer[px + 2], buffer[px]);
                                }
                            }
                        }
                    }
                    finally
                    {
                        _context.Unmap(staging, 0);
                    }

                    strides[i] = rowBytes;
                }

                return CaptureOutcome.Success;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("DXGI capture failed: " + ex.Message);
                return CaptureOutcome.Failed;
            }
            finally
            {
                desktopResource?.Dispose();
                if (frameAcquired)
                {
                    try { _duplication.ReleaseFrame(); } catch { /* ignored */ }
                }
            }
        }

        private ID3D11Texture2D GetStagingTexture(int width, int height, Format format)
        {
            var key = (width, height, format);
            if (_stagingTextures.TryGetValue(key, out var texture))
                return texture;

            var description = new Texture2DDescription(
                format, width, height, 1, 1,
                BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read,
                1, 0, ResourceOptionFlags.None);
            texture = _device.CreateTexture2D(description);
            _stagingTextures[key] = texture;
            return texture;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            foreach (var texture in _stagingTextures.Values)
            {
                try { texture.Dispose(); } catch { /* ignored */ }
            }
            _stagingTextures.Clear();

            try { _duplication.Dispose(); } catch { /* ignored */ }
            try { _context.Dispose(); } catch { /* ignored */ }
            try { _device.Dispose(); } catch { /* ignored */ }
        }
    }
}
