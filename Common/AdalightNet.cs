using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Ports;
using SyncLight.Enums;

namespace SyncLight.Common
{
    /// <summary>
    /// 设备连接状态
    /// </summary>
    public enum DeviceConnectionState
    {
        Disconnected,
        Connecting,
        Connected,
        /// <summary>
        /// 已连接过，但写入失败（通常是设备被拔出或被系统重置）
        /// </summary>
        Faulted
    }

    public sealed class DeviceStateChangedEventArgs : EventArgs
    {
        public DeviceStateChangedEventArgs(DeviceConnectionState state, string? message)
        {
            State = state;
            Message = message;
        }

        public DeviceConnectionState State { get; }

        /// <summary>
        /// 附加说明，例如错误原因或重连成功提示
        /// </summary>
        public string? Message { get; }
    }

    /// <summary>
    /// Adalight 串口设备（"Ada" 短帧头 + Adb 扩展命令）。
    /// 支持连接前重新配置端口/波特率/灯珠数、线程安全写入、故障检测与自动重连。
    /// </summary>
    public sealed class Adalight : IDisposable
    {
        private enum PendingOutput
        {
            None,
            Frame,
            Embedded
        }

        private readonly object _sync = new();

        /// <summary>
        /// 串口写入锁：同一时刻只允许一个写入者
        /// </summary>
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        private SerialPort? _comPort;
        private Color[] _ledMatrix = Array.Empty<Color>();
        private byte[] _serialData = Array.Empty<byte>();

        private string _port = string.Empty;
        private int _speed = AdalightDefaults.DefaultBaudRate;
        private int _ledCount = AdalightDefaults.DefaultLedCount;
        private int _brightness = byte.MaxValue;
        private bool _autoReconnect = true;
        private ColorOrderEnum _colorOrder = ColorOrderEnum.RGB;

        private DeviceConnectionState _state = DeviceConnectionState.Disconnected;
        private string _lastError = string.Empty;

        // 重连后需要恢复的输出
        private PendingOutput _pendingOutput = PendingOutput.None;
        private int _pendingMode;

        private CancellationTokenSource? _reconnectCts;
        private bool _disconnectRequested;
        private bool _disposedValue;

        /// <summary>
        /// 连接状态变化（可能在后台线程触发，UI 层需自行切回 UI 线程）
        /// </summary>
        public event EventHandler<DeviceStateChangedEventArgs>? StateChanged;

        public Adalight()
        {
            RebuildLedBuffers();
        }

        public Adalight(string port, int ledCount, int speed = AdalightDefaults.DefaultBaudRate, int brightness = byte.MaxValue)
            : this()
        {
            Configure(port, speed, ledCount);
            if (brightness >= 0 && brightness <= byte.MaxValue)
                _brightness = brightness;
        }

        #region 属性

        public string Port
        {
            get { lock (_sync) return _port; }
        }

        public int Speed
        {
            get { lock (_sync) return _speed; }
        }

        public int LedCount
        {
            get { lock (_sync) return _ledCount; }
        }

        public bool AutoReconnect
        {
            get { lock (_sync) return _autoReconnect; }
            set { lock (_sync) _autoReconnect = value; }
        }

        /// <summary>
        /// 发送帧时的 RGB 通道顺序（不同固件/灯珠可能要求不同，WS2812 常见为 GRB）
        /// </summary>
        public ColorOrderEnum ColorOrder
        {
            get { lock (_sync) return _colorOrder; }
            set { lock (_sync) _colorOrder = value; }
        }

        public bool Connected
        {
            get { lock (_sync) return _state == DeviceConnectionState.Connected; }
        }

        public DeviceConnectionState State
        {
            get { lock (_sync) return _state; }
        }

        public string LastError
        {
            get { lock (_sync) return _lastError; }
        }

        #endregion

        #region 配置

        /// <summary>
        /// 在连接前配置端口、波特率与灯珠数。已连接时不能修改端口/波特率。
        /// </summary>
        public void Configure(string port, int baudRate, int ledCount)
        {
            if (_disposedValue)
                throw new ObjectDisposedException(nameof(Adalight));

            if (string.IsNullOrWhiteSpace(port))
                throw new ArgumentException("串口不能为空", nameof(port));
            if (baudRate < 300 || baudRate > 4_000_000)
                throw new ArgumentOutOfRangeException(nameof(baudRate), "波特率超出范围");
            if (ledCount < AdalightDefaults.MinLedCount || ledCount > AdalightDefaults.MaxLedCount)
                throw new ArgumentOutOfRangeException(nameof(ledCount), "灯珠数量超出范围");

            lock (_sync)
            {
                if (_state is DeviceConnectionState.Connected or DeviceConnectionState.Connecting)
                    throw new InvalidOperationException("设备已连接，请先断开后再修改端口或波特率");

                _port = port.Trim();
                _speed = baudRate;

                if (_ledCount != ledCount)
                {
                    _ledCount = ledCount;
                    RebuildLedBuffers();
                }
            }
        }

        /// <summary>
        /// 运行时修改灯珠数量（例如已连接时用户在界面调整）。重建帧缓冲并保留已有颜色。
        /// </summary>
        public bool TrySetLedCount(int ledCount)
        {
            if (ledCount < AdalightDefaults.MinLedCount || ledCount > AdalightDefaults.MaxLedCount)
                return false;

            if (!_writeLock.Wait(300))
                return false;

            try
            {
                lock (_sync)
                {
                    if (_disposedValue || _ledCount == ledCount)
                        return true;

                    _ledCount = ledCount;
                    RebuildLedBuffers();
                    return true;
                }
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// 调用方需持有 _sync 锁或处于构造阶段
        /// </summary>
        private void RebuildLedBuffers()
        {
            var oldMatrix = _ledMatrix;
            var newMatrix = new Color[_ledCount];
            for (int i = 0; i < newMatrix.Length; i++)
                newMatrix[i] = i < oldMatrix.Length ? oldMatrix[i] : Color.Black;

            _ledMatrix = newMatrix;
            _serialData = new byte[6 + _ledCount * 3];
        }

        #endregion

        #region 打开 / 关闭连接

        /// <summary>
        /// 按当前配置同步连接。失败时返回 false，具体原因见 <see cref="LastError"/>。
        /// </summary>
        public bool Connect()
        {
            if (_disposedValue)
                return false;

            string portName;
            int speed;
            lock (_sync)
            {
                if (_state == DeviceConnectionState.Connected)
                    return true;
                if (_state == DeviceConnectionState.Connecting)
                    return false;

                _disconnectRequested = false;
                if (string.IsNullOrWhiteSpace(_port))
                {
                    _lastError = "未选择串口";
                    return RaiseFailureLocked(_lastError);
                }

                portName = _port;
                speed = _speed;
                _state = DeviceConnectionState.Connecting;
            }

            // 取消可能残留的重连任务
            CancelReconnect();
            RaiseStateChanged(DeviceConnectionState.Connecting, null);

            SerialPort? port = null;
            try
            {
                port = CreateSerialPort(portName, speed);
                port.Open();

                string? error = null;
                lock (_sync)
                {
                    if (_disposedValue || _disconnectRequested)
                    {
                        // 连接过程中用户取消了连接
                        error = "连接已取消";
                    }
                    else
                    {
                        _comPort = port;
                        _lastError = string.Empty;
                        _state = DeviceConnectionState.Connected;
                    }
                }

                if (error != null)
                {
                    SafeClose(port);
                    lock (_sync)
                    {
                        _state = DeviceConnectionState.Disconnected;
                        _lastError = error;
                    }
                    RaiseStateChanged(DeviceConnectionState.Disconnected, null);
                    return false;
                }

                RaiseStateChanged(DeviceConnectionState.Connected, null);
                RestoreDeviceState();
                return true;
            }
            catch (Exception ex)
            {
                if (port != null)
                    SafeClose(port);
                else
                    port?.Dispose();

                var message = DescribeException(ex, portName);
                lock (_sync)
                {
                    _comPort = null;
                    _lastError = message;
                    _state = DeviceConnectionState.Disconnected;
                }
                RaiseStateChanged(DeviceConnectionState.Disconnected, null);
                return false;
            }
        }

        /// <summary>
        /// 断开连接。reset 为 true 时先发送一帧全黑再关闭端口。
        /// </summary>
        public bool Disconnect(bool reset = true)
        {
            lock (_sync)
                _disconnectRequested = true;

            CancelReconnect();

            bool wasConnected;
            lock (_sync)
                wasConnected = _state == DeviceConnectionState.Connected;

            bool lockTaken = _writeLock.Wait(300);
            try
            {
                SerialPort? port;
                int ledCount;
                lock (_sync)
                {
                    port = _comPort;
                    ledCount = _ledCount;
                }

                if (reset && wasConnected && port != null)
                {
                    try
                    {
                        var black = BuildFrame(new Color[ledCount]);
                        port.Write(black, 0, black.Length);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("Failed to send reset frame: " + ex.Message);
                    }
                }

                lock (_sync)
                {
                    ClosePortLocked();
                    _pendingOutput = PendingOutput.None;
                    _state = DeviceConnectionState.Disconnected;
                    _lastError = string.Empty;
                }
            }
            finally
            {
                if (lockTaken)
                    _writeLock.Release();
            }

            RaiseStateChanged(DeviceConnectionState.Disconnected, null);
            return wasConnected;
        }

        private static SerialPort CreateSerialPort(string portName, int speed) => new()
        {
            PortName = portName,
            BaudRate = speed,
            Parity = Parity.None,
            DataBits = 8,
            StopBits = StopBits.One,
            Handshake = Handshake.None,
            WriteTimeout = 1000,
            ReadTimeout = 500
        };

        private static void SafeClose(SerialPort port)
        {
            try { port.Close(); } catch { /* ignored */ }
            try { port.Dispose(); } catch { /* ignored */ }
        }

        /// <summary>
        /// 调用方需持有 _sync 锁
        /// </summary>
        private void ClosePortLocked()
        {
            var port = _comPort;
            _comPort = null;
            if (port != null)
                SafeClose(port);
        }

        #endregion

        #region 故障检测与自动重连

        /// <summary>
        /// 写串口失败时调用：把端口标记为 Faulted，并按需启动自动重连。
        /// </summary>
        private void HandleWriteFailure(SerialPort port, Exception ex)
        {
            bool shouldReconnect;
            string message;
            lock (_sync)
            {
                // 已经被其它线程处理过，或者用户主动断开
                if (!ReferenceEquals(_comPort, port) || _state != DeviceConnectionState.Connected)
                    return;

                message = DescribeException(ex, _port);
                _lastError = message;
                ClosePortLocked();
                _state = DeviceConnectionState.Faulted;
                shouldReconnect = _autoReconnect && !_disconnectRequested && !_disposedValue;
            }

            Debug.WriteLine("Serial write failed: " + ex);
            RaiseStateChanged(DeviceConnectionState.Faulted, message);

            if (shouldReconnect)
                StartReconnect();
        }

        /// <summary>
        /// 热插拔监视发现当前串口已从系统消失时调用：
        /// 关闭端口并进入故障状态，若开启自动重连则等待设备重新插入后恢复。
        /// </summary>
        public void NotifyPortLost()
        {
            bool shouldReconnect;
            lock (_sync)
            {
                if (_state != DeviceConnectionState.Connected || _comPort == null)
                    return;

                _lastError = "设备已拔出或串口已移除";
                ClosePortLocked();
                _state = DeviceConnectionState.Faulted;
                shouldReconnect = _autoReconnect && !_disconnectRequested && !_disposedValue;
            }

            RaiseStateChanged(DeviceConnectionState.Faulted, _lastError);

            if (shouldReconnect)
                StartReconnect();
        }

        private void StartReconnect()
        {
            CancelReconnect();

            var cts = new CancellationTokenSource();
            _reconnectCts = cts;

            _ = Task.Run(async () =>
            {
                int attempt = 0;
                while (!cts.IsCancellationRequested && !_disposedValue)
                {
                    attempt++;
                    try
                    {
                        await Task.Delay(Math.Min(1000 * attempt, 5000), cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    if (cts.IsCancellationRequested)
                        break;

                    if (TryReconnect())
                        break;
                }
            });
        }

        private bool TryReconnect()
        {
            string portName;
            int speed;
            lock (_sync)
            {
                if (_disposedValue || _disconnectRequested || _state != DeviceConnectionState.Faulted)
                    return true; // 不再需要重连
                portName = _port;
                speed = _speed;
            }

            SerialPort? port = null;
            try
            {
                port = CreateSerialPort(portName, speed);
                port.Open();

                bool cancelled;
                lock (_sync)
                {
                    cancelled = _disposedValue || _disconnectRequested || _state != DeviceConnectionState.Faulted;
                    if (!cancelled)
                    {
                        _comPort = port;
                        _lastError = string.Empty;
                        _state = DeviceConnectionState.Connected;
                    }
                }

                if (cancelled)
                {
                    SafeClose(port);
                    return true;
                }

                RaiseStateChanged(DeviceConnectionState.Connected, "设备已重新连接");
                RestoreDeviceState();
                return true;
            }
            catch (Exception ex)
            {
                if (port != null)
                    SafeClose(port);

                lock (_sync)
                    _lastError = DescribeException(ex, portName);
                return false;
            }
        }

        private void CancelReconnect()
        {
            var cts = _reconnectCts;
            _reconnectCts = null;
            if (cts == null)
                return;
            try { cts.Cancel(); } catch { /* ignored */ }
            cts.Dispose();
        }

        /// <summary>
        /// 连接/重连成功后恢复上一次的输出状态
        /// </summary>
        private void RestoreDeviceState()
        {
            int brightness;
            PendingOutput pending;
            int mode;
            lock (_sync)
            {
                brightness = _brightness;
                pending = _pendingOutput;
                mode = _pendingMode;
            }

            if (brightness != byte.MaxValue)
                SendCommand(BuildBrightnessCommand(brightness));

            switch (pending)
            {
                case PendingOutput.Frame:
                    Update();
                    break;
                case PendingOutput.Embedded:
                    SendEmbeddedCommand(mode);
                    break;
            }
        }

        private bool RaiseFailureLocked(string message)
        {
            _state = DeviceConnectionState.Disconnected;
            _lastError = message;
            return false;
        }

        private void RaiseStateChanged(DeviceConnectionState state, string? message)
        {
            try
            {
                StateChanged?.Invoke(this, new DeviceStateChangedEventArgs(state, message));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("StateChanged handler error: " + ex);
            }
        }

        private static string DescribeException(Exception ex, string portName)
        {
            return ex switch
            {
                UnauthorizedAccessException =>
                    $"串口 {portName} 被其它程序占用或无权限访问",
                FileNotFoundException =>
                    $"找不到串口 {portName}，请检查设备是否已插入",
                IOException io when io.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
                    || io.Message.Contains("不存在", StringComparison.OrdinalIgnoreCase) =>
                    $"找不到串口 {portName}，请检查设备是否已插入",
                TimeoutException =>
                    $"串口 {portName} 响应超时",
                InvalidOperationException when ex.Message.Contains("open", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("打开", StringComparison.OrdinalIgnoreCase) =>
                    $"串口 {portName} 已打开",
                OperationCanceledException =>
                    "连接已取消",
                _ => $"串口 {portName} 错误：{ex.Message}"
            };
        }

        #endregion

        #region 更新颜色

        /// <summary>
        /// 写入整帧颜色并发送。矩阵更新与是否发送是独立的：连接断开时仍会更新矩阵，重连后自动补发。
        /// </summary>
        public void UpdateColors(IReadOnlyList<Color> colors, bool update = true)
        {
            lock (_sync)
            {
                for (int index = 0; index < _ledCount; index++)
                {
                    _ledMatrix[index] = index < colors.Count ? colors[index] : Color.Black;
                }
            }

            if (update)
                Update();
        }

        public Task UpdateColorsAsync(IReadOnlyList<Color> colors, bool update = true)
        {
            UpdateColors(colors, update);
            return Task.CompletedTask;
        }

        public void UpdatePixel(int index, Color color, bool update = true)
        {
            lock (_sync)
            {
                if (index >= 0 && index < _ledCount)
                    _ledMatrix[index] = color;
            }

            if (update)
                Update();
        }

        /// <summary>
        /// 发送当前矩阵。若上一次写入尚未完成则直接丢弃本帧（追光场景下丢帧比排队更好）。
        /// </summary>
        public void Update()
        {
            SerialPort? port;
            lock (_sync)
            {
                if (_state != DeviceConnectionState.Connected || _comPort == null)
                    return;
                port = _comPort;
            }

            if (!_writeLock.Wait(0))
                return;

            try
            {
                byte[] frame;
                lock (_sync)
                {
                    if (_state != DeviceConnectionState.Connected || !ReferenceEquals(_comPort, port))
                        return;

                    WriteHeader();
                    WriteMatrixToSerialData();
                    frame = _serialData;
                    _pendingOutput = PendingOutput.Frame;
                }

                port.Write(frame, 0, frame.Length);
            }
            catch (Exception ex)
            {
                HandleWriteFailure(port, ex);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// 构造一帧完整的 Adalight 数据（用于发送或复位清屏）
        /// </summary>
        private byte[] BuildFrame(Color[] colors)
        {
            int count = colors.Length;
            ColorOrderEnum order;
            lock (_sync)
                order = _colorOrder;

            var frame = new byte[6 + count * 3];
            frame[0] = (byte)'A';
            frame[1] = (byte)'d';
            frame[2] = (byte)'a';
            int countMinusOne = count - 1;
            frame[3] = (byte)(countMinusOne >> 8);
            frame[4] = (byte)(countMinusOne & 0xFF);
            frame[5] = (byte)(frame[3] ^ frame[4] ^ 0x55);

            int offset = 6;
            for (int i = 0; i < count; i++)
            {
                WriteColorBytes(frame, ref offset, colors[i], order);
            }
            return frame;
        }

        private static void WriteColorBytes(byte[] buffer, ref int offset, Color color, ColorOrderEnum order)
        {
            switch (order)
            {
                case ColorOrderEnum.GRB:
                    buffer[offset++] = color.G;
                    buffer[offset++] = color.R;
                    buffer[offset++] = color.B;
                    break;
                case ColorOrderEnum.BRG:
                    buffer[offset++] = color.B;
                    buffer[offset++] = color.R;
                    buffer[offset++] = color.G;
                    break;
                case ColorOrderEnum.RBG:
                    buffer[offset++] = color.R;
                    buffer[offset++] = color.B;
                    buffer[offset++] = color.G;
                    break;
                case ColorOrderEnum.BGR:
                    buffer[offset++] = color.B;
                    buffer[offset++] = color.G;
                    buffer[offset++] = color.R;
                    break;
                case ColorOrderEnum.GBR:
                    buffer[offset++] = color.G;
                    buffer[offset++] = color.B;
                    buffer[offset++] = color.R;
                    break;
                default: // RGB
                    buffer[offset++] = color.R;
                    buffer[offset++] = color.G;
                    buffer[offset++] = color.B;
                    break;
            }
        }

        #endregion

        #region Adb 扩展命令

        /// <summary>
        /// 更新硬件亮度（0-255）
        /// </summary>
        public bool UpdateBrightness(int brightness)
        {
            if (brightness < 0 || brightness > byte.MaxValue)
                return false;

            lock (_sync)
                _brightness = brightness;

            return SendCommand(BuildBrightnessCommand(brightness));
        }

        private static byte[] BuildBrightnessCommand(int brightness) => new byte[]
        {
            (byte)'A', (byte)'d', (byte)'b', (byte)'B', (byte)'R', (byte)brightness
        };

        /// <summary>
        /// 设置设备内置灯效模式
        /// </summary>
        /// <param name="mode">模式编号（由设备固件定义）</param>
        public bool GetEmbeddedMode(int mode)
        {
            if (mode < 0 || mode > 60)
                return false;

            bool ok = SendEmbeddedCommand(mode);
            if (ok)
            {
                lock (_sync)
                {
                    _pendingOutput = PendingOutput.Embedded;
                    _pendingMode = mode;
                }
            }
            return ok;
        }

        private bool SendEmbeddedCommand(int mode)
        {
            var command = new byte[] { (byte)'A', (byte)'d', (byte)('a' + mode) };
            return SendCommand(command);
        }

        /// <summary>
        /// 发送一条短命令，与帧发送共用写入锁。
        /// </summary>
        private bool SendCommand(byte[] command)
        {
            SerialPort? port;
            lock (_sync)
            {
                if (_state != DeviceConnectionState.Connected || _comPort == null)
                    return false;
                port = _comPort;
            }

            if (!_writeLock.Wait(500))
                return false;

            try
            {
                lock (_sync)
                {
                    if (_state != DeviceConnectionState.Connected || !ReferenceEquals(_comPort, port))
                        return false;
                }

                port.Write(command, 0, command.Length);
                return true;
            }
            catch (Exception ex)
            {
                HandleWriteFailure(port, ex);
                return false;
            }
            finally
            {
                _writeLock.Release();
            }
        }

        #endregion

        #region 帧格式

        /// <summary>
        /// 调用方需持有 _sync 锁
        /// </summary>
        private void WriteHeader()
        {
            _serialData[0] = (byte)'A';
            _serialData[1] = (byte)'d';
            _serialData[2] = (byte)'a';

            int countMinusOne = _ledCount - 1;
            _serialData[3] = (byte)(countMinusOne >> 8);
            _serialData[4] = (byte)(countMinusOne & 0xFF);
            _serialData[5] = (byte)(_serialData[3] ^ _serialData[4] ^ 0x55);
        }

        /// <summary>
        /// 调用方需持有 _sync 锁
        /// </summary>
        private void WriteMatrixToSerialData()
        {
            int offset = 6;
            for (int i = 0; i < _ledMatrix.Length; i++)
            {
                WriteColorBytes(_serialData, ref offset, _ledMatrix[i], _colorOrder);
            }
        }

        #endregion

        #region 释放资源

        public void Dispose()
        {
            if (_disposedValue)
                return;

            _disposedValue = true;
            lock (_sync)
                _disconnectRequested = true;

            CancelReconnect();

            bool lockTaken = _writeLock.Wait(300);
            try
            {
                lock (_sync)
                {
                    ClosePortLocked();
                    _state = DeviceConnectionState.Disconnected;
                }
            }
            finally
            {
                if (lockTaken)
                    _writeLock.Release();
            }
        }

        #endregion
    }
}
