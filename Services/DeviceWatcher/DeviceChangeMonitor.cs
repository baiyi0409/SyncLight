using System.Windows.Threading;

namespace SyncLight.Services.DeviceWatcher
{
    /// <summary>
    /// USB / 显示设备热插拔通知聚合器：窗口收到 WM_DEVICECHANGE 后调用 NotifyChanged，
    /// 经防抖后通过 DevicesChanged 通知订阅方（UI 线程触发）。
    /// </summary>
    public sealed class DeviceChangeMonitor
    {
        private readonly DispatcherTimer _debounceTimer;

        public event EventHandler? DevicesChanged;

        public DeviceChangeMonitor()
        {
            _debounceTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(450)
            };
            _debounceTimer.Tick += (_, _) =>
            {
                _debounceTimer.Stop();
                DevicesChanged?.Invoke(this, EventArgs.Empty);
            };
        }

        /// <summary>
        /// 通知设备发生变化，需在 UI 线程调用（窗口 WndProc 即 UI 线程）
        /// </summary>
        public void NotifyChanged()
        {
            _debounceTimer.Stop();
            _debounceTimer.Start();
        }
    }
}
