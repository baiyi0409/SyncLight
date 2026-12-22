using System.Runtime.InteropServices;

namespace SyncLight.Services.LightEngine
{
    /// <summary>
    /// 基于 winmm waveIn 的简易麦克风电平监测（16kHz / 16bit / 单声道，默认录音设备）。
    /// 仅输出平滑后的 0~1 音量，不保存音频数据。
    /// </summary>
    public sealed class AudioLevelMonitor : IDisposable
    {
        private const int SampleRate = 16000;
        private const int BufferSamples = 800; // 50ms
        private const int BufferCount = 2;
        private const uint WaveMapper = 0xFFFFFFFF;
        private const uint CallbackFunction = 0x00030000;
        private const uint WimData = 0x3C0;
        private const ushort WaveFormatPcm = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveFormatEx
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHdr
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        private delegate void WaveInProc(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr hwi, uint deviceId, ref WaveFormatEx format,
            WaveInProc callback, IntPtr instance, uint flags);

        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr header, uint size);

        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr header, uint size);

        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr hwi, IntPtr header, uint size);

        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInStop(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr hwi);

        private IntPtr _hwi;
        private IntPtr[] _headers = Array.Empty<IntPtr>();
        private IntPtr[] _buffers = Array.Empty<IntPtr>();
        private int _headerSize;
        private WaveInProc? _callback;
        private short[] _samples = Array.Empty<short>();
        private volatile float _level;
        private volatile bool _stopping;
        private bool _disposed;

        public bool IsRunning => _hwi != IntPtr.Zero;

        /// <summary>
        /// 当前音量，0~1（已平滑）
        /// </summary>
        public float Level => _level;

        /// <summary>
        /// 打开默认麦克风并开始采集。失败时返回 false（例如没有录音设备）。
        /// </summary>
        public bool Start()
        {
            if (_disposed || _hwi != IntPtr.Zero)
                return _hwi != IntPtr.Zero;

            var format = new WaveFormatEx
            {
                wFormatTag = WaveFormatPcm,
                nChannels = 1,
                nSamplesPerSec = SampleRate,
                wBitsPerSample = 16,
                nBlockAlign = 2,
                nAvgBytesPerSec = SampleRate * 2,
                cbSize = 0
            };

            _callback = OnWaveIn;
            int result = waveInOpen(out IntPtr handle, WaveMapper, ref format, _callback, IntPtr.Zero, CallbackFunction);
            if (result != 0 || handle == IntPtr.Zero)
            {
                _hwi = IntPtr.Zero;
                return false;
            }

            _hwi = handle;
            _stopping = false;
            _headerSize = Marshal.SizeOf<WaveHdr>();
            _headers = new IntPtr[BufferCount];
            _buffers = new IntPtr[BufferCount];

            int bufferBytes = BufferSamples * 2;
            try
            {
                for (int i = 0; i < BufferCount; i++)
                {
                    _buffers[i] = Marshal.AllocHGlobal(bufferBytes);
                    var header = new WaveHdr
                    {
                        lpData = _buffers[i],
                        dwBufferLength = (uint)bufferBytes
                    };
                    _headers[i] = Marshal.AllocHGlobal(_headerSize);
                    Marshal.StructureToPtr(header, _headers[i], false);
                    waveInPrepareHeader(_hwi, _headers[i], (uint)_headerSize);
                    waveInAddBuffer(_hwi, _headers[i], (uint)_headerSize);
                }

                waveInStart(_hwi);
                return true;
            }
            catch
            {
                Dispose();
                return false;
            }
        }

        private void OnWaveIn(IntPtr hwi, uint msg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
        {
            if (msg != WimData || _stopping || _disposed)
                return;

            try
            {
                var header = Marshal.PtrToStructure<WaveHdr>(dwParam1);
                int bytes = (int)Math.Min(header.dwBytesRecorded, header.dwBufferLength);
                int count = bytes / 2;

                if (count > 0)
                {
                    if (_samples.Length < count)
                        _samples = new short[count];

                    Marshal.Copy(header.lpData, _samples, 0, count);

                    double sum = 0;
                    for (int i = 0; i < count; i++)
                    {
                        double v = _samples[i] / 32768.0;
                        sum += v * v;
                    }

                    double rms = Math.Sqrt(sum / count);
                    float level = (float)Math.Clamp(rms * 4.0, 0.0, 1.0);
                    float old = _level;
                    _level = old * 0.6f + level * 0.4f;
                }

                if (!_stopping)
                    waveInAddBuffer(hwi, dwParam1, (uint)_headerSize);
            }
            catch
            {
                // 回调内异常不能向外抛
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _stopping = true;
            _level = 0;

            if (_hwi != IntPtr.Zero)
            {
                try
                {
                    waveInStop(_hwi);
                    waveInReset(_hwi);

                    for (int i = 0; i < _headers.Length; i++)
                    {
                        if (_headers[i] != IntPtr.Zero)
                        {
                            waveInUnprepareHeader(_hwi, _headers[i], (uint)_headerSize);
                            Marshal.FreeHGlobal(_headers[i]);
                            _headers[i] = IntPtr.Zero;
                        }
                        if (_buffers[i] != IntPtr.Zero)
                        {
                            Marshal.FreeHGlobal(_buffers[i]);
                            _buffers[i] = IntPtr.Zero;
                        }
                    }

                    waveInClose(_hwi);
                }
                catch
                {
                    // 忽略关闭异常
                }
                _hwi = IntPtr.Zero;
            }

            _callback = null;
        }
    }
}
