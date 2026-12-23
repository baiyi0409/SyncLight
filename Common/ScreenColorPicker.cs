using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Appearance;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Drawing.Color;
using Cursors = System.Windows.Input.Cursors;
using FlowDirection = System.Windows.FlowDirection;
using FontFamily = System.Windows.Media.FontFamily;
using ImageLockMode = System.Drawing.Imaging.ImageLockMode;
using Pen = System.Windows.Media.Pen;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using Point = System.Windows.Point;
using Rectangle = System.Drawing.Rectangle;
using WColor = System.Windows.Media.Color;

namespace SyncLight.Common
{
    /// <summary>
    /// 屏幕取色器：先截取全屏快照冻结画面，再在快照上显示全屏十字线与跟随鼠标的放大镜，
    /// 左键取色，右键或 Esc 取消。所有取色都从快照像素读取。
    /// </summary>
    public static class ScreenColorPicker
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        private const int GwlExStyle = -20;
        private const int WsExToolWindow = 0x00000080;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private static readonly IntPtr HwndTopmost = new(-1);

        /// <summary>
        /// 进入屏幕取色，返回用户点击处的屏幕颜色；按 Esc 或右键取消返回 null。
        /// </summary>
        public static Task<Color?> PickAsync()
        {
            var virtualScreen = System.Windows.Forms.SystemInformation.VirtualScreen;

            // 先截图，后续放大镜与取色都基于这份快照
            var snapshot = ScreenSnapshot.Capture(virtualScreen);
            if (snapshot == null)
                return Task.FromResult<Color?>(null);

            var tcs = new TaskCompletionSource<Color?>();
            var canvas = new PickerCanvas(snapshot);

            var window = new Window
            {
                // 显式清空 WPF-UI 的隐式 Window 样式，避免其模板自带的 1px 外框裁掉/缩放全屏快照
                Style = new Style(typeof(Window)),
                WindowStyle = WindowStyle.None,
                AllowsTransparency = false,
                Background = Brushes.Black,
                Topmost = true,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0,
                Top = 0,
                UseLayoutRounding = true,
                Cursor = Cursors.Cross,
                Title = "屏幕取色",
                Content = canvas
            };

            bool completed = false;

            void Finish(Color? result)
            {
                if (completed)
                    return;
                completed = true;
                try { window.Close(); } catch { /* ignored */ }
                snapshot.Dispose();
                tcs.TrySetResult(result);
            }

            void Refresh()
            {
                if (completed)
                    return;
                if (!GetCursorPos(out var cursor))
                    return;

                double scaleX = 1.0, scaleY = 1.0;
                try
                {
                    var dpi = VisualTreeHelper.GetDpi(window);
                    scaleX = dpi.DpiScaleX;
                    scaleY = dpi.DpiScaleY;
                }
                catch
                {
                    // 使用默认缩放
                }

                double localX = (cursor.X - virtualScreen.X) / scaleX;
                double localY = (cursor.Y - virtualScreen.Y) / scaleY;

                canvas.Update(cursor.X - virtualScreen.X, cursor.Y - virtualScreen.Y, localX, localY);
            }

            window.SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                int exStyle = GetWindowLong(hwnd, GwlExStyle);
                // 不使用分层窗口，避免桌面快照被 DWM 二次采样导致文字发虚与边缘出现描边
                exStyle |= WsExToolWindow;
                SetWindowLong(hwnd, GwlExStyle, exStyle);
                SetWindowPos(hwnd, HwndTopmost,
                    virtualScreen.X, virtualScreen.Y, virtualScreen.Width, virtualScreen.Height,
                    SwpNoActivate | SwpShowWindow);
            };

            window.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Finish(null);
                }
            };

            window.MouseMove += (_, _) => Refresh();

            window.MouseLeftButtonDown += (_, e) =>
            {
                Refresh();
                var picked = canvas.CenterColor;
                e.Handled = true;
                Finish(picked);
            };

            window.MouseRightButtonDown += (_, e) =>
            {
                e.Handled = true;
                Finish(null);
            };

            window.Loaded += (_, _) => Refresh();

            window.Closed += (_, _) =>
            {
                if (!completed)
                {
                    completed = true;
                    snapshot.Dispose();
                    tcs.TrySetResult(null);
                }
            };

            window.Show();
            window.Activate();
            return tcs.Task;
        }

        /// <summary>
        /// 全屏快照：保存像素字节供快速取色，同时生成可显示的 BitmapSource
        /// </summary>
        private sealed class ScreenSnapshot : IDisposable
        {
            private ScreenSnapshot(int width, int height, int stride, byte[] pixels)
            {
                Width = width;
                Height = height;
                Stride = stride;
                _pixels = pixels;

                var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
                image.Freeze();
                Image = image;
            }

            private byte[] _pixels;
            private bool _disposed;

            public int Width { get; }

            public int Height { get; }

            public int Stride { get; }

            public BitmapSource Image { get; }

            public static ScreenSnapshot? Capture(Rectangle bounds)
            {
                if (bounds.Width <= 0 || bounds.Height <= 0)
                    return null;

                try
                {
                    using var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
                    using (var graphics = Graphics.FromImage(bitmap))
                    {
                        graphics.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                    }

                    var data = bitmap.LockBits(new Rectangle(0, 0, bounds.Width, bounds.Height),
                        ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        int stride = Math.Abs(data.Stride);
                        var pixels = new byte[stride * bounds.Height];
                        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                        return new ScreenSnapshot(bounds.Width, bounds.Height, stride, pixels);
                    }
                    finally
                    {
                        bitmap.UnlockBits(data);
                    }
                }
                catch
                {
                    return null;
                }
            }

            /// <summary>
            /// 读取快照中指定像素（坐标相对于虚拟屏幕左上角）
            /// </summary>
            public Color GetPixel(int x, int y)
            {
                if (_disposed || _pixels.Length == 0)
                    return Color.Black;

                x = Math.Clamp(x, 0, Width - 1);
                y = Math.Clamp(y, 0, Height - 1);
                int idx = y * Stride + x * 4;
                if (idx + 2 >= _pixels.Length)
                    return Color.Black;

                return Color.FromArgb(_pixels[idx + 2], _pixels[idx + 1], _pixels[idx]);
            }

            public void Dispose()
            {
                _disposed = true;
                _pixels = Array.Empty<byte>();
            }
        }

        /// <summary>
        /// 取色层绘制：冻结的屏幕快照 + 十字线 + 鼠标旁放大镜面板
        /// </summary>
        private sealed class PickerCanvas : FrameworkElement
        {
            public const int SampleSize = 13;
            private const double CellSize = 10;
            private const double PanelPadding = 8;
            private const double InfoHeight = 26;
            private const double PanelGap = 4;

            private readonly ScreenSnapshot _snapshot;
            private readonly bool _isDark;
            private readonly Color[,] _pixels = new Color[SampleSize, SampleSize];
            private double _cursorX;
            private double _cursorY;
            private bool _hasCursor;

            public PickerCanvas(ScreenSnapshot snapshot)
            {
                _snapshot = snapshot;
                SnapsToDevicePixels = true;
                UseLayoutRounding = true;

                // 快照按 1:1 物理像素直接绘制，禁止位图插值以免文字发虚、边缘出现半透明采样线
                RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);

                // 跟随应用当前亮暗主题
                try
                {
                    _isDark = ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark;
                }
                catch
                {
                    _isDark = true;
                }
            }

            public Color CenterColor => _pixels[SampleSize / 2, SampleSize / 2];

            /// <summary>
            /// 更新光标位置（screenRelX/Y 为相对虚拟屏幕左上角的物理像素坐标，localX/Y 为窗口内 DIP 坐标）
            /// </summary>
            public void Update(int screenRelX, int screenRelY, double localX, double localY)
            {
                int half = SampleSize / 2;
                for (int y = 0; y < SampleSize; y++)
                {
                    for (int x = 0; x < SampleSize; x++)
                    {
                        _pixels[x, y] = _snapshot.GetPixel(screenRelX - half + x, screenRelY - half + y);
                    }
                }

                _cursorX = localX;
                _cursorY = localY;
                _hasCursor = true;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                base.OnRender(dc);

                double width = ActualWidth;
                double height = ActualHeight;
                if (width < 40 || height < 40)
                    return;

                // 冻结的屏幕快照铺满全屏
                dc.DrawImage(_snapshot.Image, new Rect(0, 0, width, height));

                if (!_hasCursor)
                    return;

                // 鼠标使用系统十字光标（Cursors.Cross），清晰且随 DPI 缩放；此处只绘制放大镜面板

                // 放大镜面板
                double gridSize = SampleSize * CellSize;
                double panelWidth = gridSize + PanelPadding * 2;
                double panelHeight = PanelPadding * 2 + gridSize + PanelGap + InfoHeight;

                double panelX = _cursorX + 22;
                double panelY = _cursorY + 22;
                if (panelX + panelWidth > width - 4)
                    panelX = _cursorX - 22 - panelWidth;
                if (panelY + panelHeight > height - 4)
                    panelY = _cursorY - 22 - panelHeight;
                panelX = Math.Clamp(panelX, 4, Math.Max(4, width - panelWidth - 4));
                panelY = Math.Clamp(panelY, 4, Math.Max(4, height - panelHeight - 4));

                var panelRect = new Rect(panelX, panelY, panelWidth, panelHeight);
                var panelBrush = new SolidColorBrush(_isDark
                    ? WColor.FromArgb(246, 30, 30, 30)
                    : WColor.FromArgb(247, 255, 255, 255));
                panelBrush.Freeze();
                var panelBorderBrush = new SolidColorBrush(_isDark
                    ? WColor.FromArgb(255, 69, 72, 82)
                    : WColor.FromArgb(255, 208, 213, 221));
                panelBorderBrush.Freeze();
                var panelBorderPen = new Pen(panelBorderBrush, 1.0);
                panelBorderPen.Freeze();
                dc.DrawRoundedRectangle(panelBrush, panelBorderPen, panelRect, 8, 8);

                double gridX = panelX + PanelPadding;
                double gridY = panelY + PanelPadding;

                // 像素网格
                for (int y = 0; y < SampleSize; y++)
                {
                    for (int x = 0; x < SampleSize; x++)
                    {
                        var c = _pixels[x, y];
                        var brush = new SolidColorBrush(WColor.FromRgb(c.R, c.G, c.B));
                        brush.Freeze();
                        dc.DrawRectangle(brush, null,
                            new Rect(gridX + x * CellSize, gridY + y * CellSize, CellSize, CellSize));
                    }
                }

                int mid = SampleSize / 2;

                // 放大镜内十字标识：高亮中心行与中心列
                var bandBrush = new SolidColorBrush(_isDark
                    ? WColor.FromArgb(120, 110, 168, 255)
                    : WColor.FromArgb(130, 90, 150, 255));
                bandBrush.Freeze();
                dc.DrawRectangle(bandBrush, null, new Rect(gridX, gridY + mid * CellSize, gridSize, CellSize));
                dc.DrawRectangle(bandBrush, null, new Rect(gridX + mid * CellSize, gridY, CellSize, gridSize));

                // 中心像素保持原色，不被十字高亮染色
                var centerPixel = _pixels[mid, mid];
                var centerBrush = new SolidColorBrush(WColor.FromRgb(centerPixel.R, centerPixel.G, centerPixel.B));
                centerBrush.Freeze();
                dc.DrawRectangle(centerBrush, null, new Rect(gridX + mid * CellSize, gridY + mid * CellSize, CellSize, CellSize));

                // 网格线
                var gridLineBrush = new SolidColorBrush(_isDark
                    ? WColor.FromArgb(70, 140, 140, 140)
                    : WColor.FromArgb(60, 80, 80, 80));
                gridLineBrush.Freeze();
                var gridPen = new Pen(gridLineBrush, 0.7);
                gridPen.Freeze();
                for (int i = 0; i <= SampleSize; i++)
                {
                    double offset = i * CellSize;
                    dc.DrawLine(gridPen, new Point(gridX + offset, gridY), new Point(gridX + offset, gridY + gridSize));
                    dc.DrawLine(gridPen, new Point(gridX, gridY + offset), new Point(gridX + gridSize, gridY + offset));
                }

                // 中心像素高亮：白色外圈 + 深色描边
                var centerCell = new Rect(gridX + mid * CellSize, gridY + mid * CellSize, CellSize, CellSize);
                var centerHaloPen = new Pen(Brushes.White, 2.2);
                centerHaloPen.Freeze();
                dc.DrawRectangle(null, centerHaloPen,
                    new Rect(centerCell.X - 1.0, centerCell.Y - 1.0, centerCell.Width + 2.0, centerCell.Height + 2.0));

                var centerDarkPen = new Pen(new SolidColorBrush(WColor.FromArgb(210, 0, 0, 0)), 1.2);
                centerDarkPen.Freeze();
                dc.DrawRectangle(null, centerDarkPen, centerCell);

                // 颜色值区域
                double infoY = gridY + gridSize + PanelGap;
                var center = CenterColor;

                var swatchBrush = new SolidColorBrush(WColor.FromRgb(center.R, center.G, center.B));
                swatchBrush.Freeze();
                var swatchPen = new Pen(new SolidColorBrush(_isDark
                    ? WColor.FromArgb(90, 255, 255, 255)
                    : WColor.FromArgb(120, 0, 0, 0)), 1);
                swatchPen.Freeze();
                var swatchRect = new Rect(panelX + PanelPadding, infoY + (InfoHeight - 18) / 2.0, 18, 18);
                dc.DrawRoundedRectangle(swatchBrush, swatchPen, swatchRect, 4, 4);

                var typeface = new Typeface(
                    new FontFamily("Segoe UI, Microsoft YaHei UI"),
                    FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                string hex = $"#{center.R:X2}{center.G:X2}{center.B:X2}";
                Brush textBrush = Brushes.White;
                if (!_isDark)
                {
                    var lightText = new SolidColorBrush(WColor.FromRgb(27, 29, 34));
                    lightText.Freeze();
                    textBrush = lightText;
                }
                var text = new FormattedText(hex, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    typeface, 14, textBrush, pixelsPerDip);
                dc.DrawText(text, new Point(swatchRect.Right + 10, infoY + (InfoHeight - text.Height) / 2.0));
            }
        }
    }
}
