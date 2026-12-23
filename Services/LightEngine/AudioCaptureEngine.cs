using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Dsp;
using NAudio.Wave;
using SyncLight.Enums;

namespace SyncLight.Services.LightEngine
{
    /// <summary>
    /// 音频采集与分析引擎：
    /// - 系统声音：NAudio WASAPI LoopbackCapture（回环捕获正在播放的声音）
    /// - 麦克风：NAudio WasapiCapture（默认录音设备）
    /// - 1024 点 FFT + 24 频段能量 + 音量包络 + 节拍检测
    /// - 监听默认音频设备变化并自动切换
    /// </summary>
    public sealed class AudioCaptureEngine : IDisposable
    {
        public const int BandCount = 24;
        private const int FftLength = 1024;
        private const int FftM = 10;
        private const int RingCapacity = 8192;
        private const int AnalysisIntervalMs = 20;
        private const float AbsoluteRmsGate = 0.004f;

        private readonly object _sync = new();
        private readonly float[] _ring = new float[RingCapacity];
        private int _ringWrite;
        private int _ringCount;

        // 分析状态（仅分析线程访问）
        private readonly Complex[] _fftBuffer = new Complex[FftLength];
        private readonly float[] _hannWindow = new float[FftLength];
        private readonly float[] _sampleBuffer = new float[FftLength];
        private readonly float[] _smoothedBands = new float[BandCount];
        private float _rmsReference = 0.02f;
        private float _smoothedVolume;
        private float _energyHistory;
        private int _beatDecay;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _lastTickMs;

        // 最新结果（供灯效线程读取）
        private readonly float[] _latestBands = new float[BandCount];
        private float _latestVolume;
        private bool _latestBeat;
        private float _latestDeltaTime = 0.016f;

        private WasapiCapture? _capture;
        private MMDevice? _device;
        private MMDeviceEnumerator? _enumerator;
        private NotificationClient? _notificationClient;
        private System.Threading.Timer? _analysisTimer;
        private DataFlow _captureFlow;
        private AudioSourceMode _sourceMode;
        private volatile bool _restartRequested;
        private volatile bool _stopping;
        private bool _disposed;

        public bool IsRunning { get; private set; }

        public AudioCaptureEngine()
        {
            for (int i = 0; i < FftLength; i++)
            {
                _hannWindow[i] = (float)(0.5 * (1.0 - Math.Cos(Math.PI * 2.0 * i / (FftLength - 1))));
            }
        }

        /// <summary>
        /// 启动指定来源的采集；没有可用音频设备时返回 false
        /// </summary>
        public bool Start(AudioSourceMode sourceMode)
        {
            if (_disposed)
                return false;

            _stopping = false;
            _sourceMode = sourceMode;
            _restartRequested = false;

            try
            {
                _enumerator ??= new MMDeviceEnumerator();
                if (_notificationClient == null)
                {
                    _notificationClient = new NotificationClient(this);
                    try { _enumerator.RegisterEndpointNotificationCallback(_notificationClient); } catch { /* ignored */ }
                }

                if (!StartCapture())
                    return false;

                _lastTickMs = _clock.ElapsedMilliseconds;
                _analysisTimer?.Dispose();
                _analysisTimer = new System.Threading.Timer(_ => AnalysisTick(), null, AnalysisIntervalMs, AnalysisIntervalMs);
                IsRunning = true;
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("AudioCaptureEngine start failed: " + ex.Message);
                StopCapture();
                return false;
            }
        }

        private bool StartCapture()
        {
            StopCaptureInternal();

            try
            {
                if (_enumerator == null)
                    _enumerator = new MMDeviceEnumerator();

                if (_sourceMode == AudioSourceMode.System)
                {
                    _captureFlow = DataFlow.Render;
                    _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    if (_device == null)
                        return false;
                    _capture = new WasapiLoopbackCapture(_device);
                }
                else
                {
                    _captureFlow = DataFlow.Capture;
                    _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                              ?? _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                    if (_device == null)
                        return false;
                    _capture = new WasapiCapture(_device);
                }

                lock (_sync)
                {
                    _ringWrite = 0;
                    _ringCount = 0;
                }

                _capture.DataAvailable += OnDataAvailable;
                _capture.RecordingStopped += OnRecordingStopped;
                _capture.StartRecording();
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("StartCapture failed: " + ex.Message);
                StopCaptureInternal();
                return false;
            }
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs e)
        {
            if (!_stopping)
                _restartRequested = true;
        }

        private void OnDataAvailable(object? sender, WaveInEventArgs e)
        {
            var capture = _capture;
            if (capture == null || e.BytesRecorded <= 0)
                return;

            try
            {
                var format = capture.WaveFormat;
                int channels = Math.Max(1, format.Channels);
                int bytesPerSample = format.BitsPerSample / 8;
                if (bytesPerSample <= 0)
                    return;
                int frameSize = bytesPerSample * channels;
                if (frameSize <= 0)
                    return;

                bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat || format.BitsPerSample == 32;
                int frames = e.BytesRecorded / frameSize;

                lock (_sync)
                {
                    for (int f = 0; f < frames; f++)
                    {
                        int offset = f * frameSize;
                        float sum = 0f;

                        for (int ch = 0; ch < channels; ch++)
                        {
                            int sampleOffset = offset + ch * bytesPerSample;
                            if (isFloat && bytesPerSample >= 4)
                            {
                                float v = BitConverter.ToSingle(e.Buffer, sampleOffset);
                                sum += float.IsFinite(v) ? v : 0f;
                            }
                            else if (bytesPerSample == 2)
                            {
                                short s = BitConverter.ToInt16(e.Buffer, sampleOffset);
                                sum += s / 32768f;
                            }
                            else if (bytesPerSample == 3)
                            {
                                int s = e.Buffer[sampleOffset] | (e.Buffer[sampleOffset + 1] << 8) | ((sbyte)e.Buffer[sampleOffset + 2] << 16);
                                sum += s / 8388608f;
                            }
                        }

                        float mono = Math.Clamp(sum / channels, -1f, 1f);
                        _ring[_ringWrite] = mono;
                        _ringWrite = (_ringWrite + 1) % RingCapacity;
                        if (_ringCount < RingCapacity)
                            _ringCount++;
                    }
                }
            }
            catch
            {
                // 音频回调异常不能影响采集线程
            }
        }

        private void AnalysisTick()
        {
            if (_stopping || _disposed)
                return;

            if (_restartRequested)
            {
                _restartRequested = false;
                try
                {
                    if (!StartCapture())
                        return;
                }
                catch
                {
                    return;
                }
            }

            try
            {
                var capture = _capture;
                int sampleRate = capture?.WaveFormat?.SampleRate ?? 48000;

                // 取出最新 1024 个采样（不足部分补零）
                lock (_sync)
                {
                    int available = Math.Min(_ringCount, FftLength);
                    int startIndex = _ringWrite - 1;
                    for (int i = FftLength - 1; i >= 0; i--)
                    {
                        if (i >= FftLength - available)
                        {
                            startIndex = (startIndex + RingCapacity) % RingCapacity;
                            _sampleBuffer[i] = _ring[startIndex];
                        }
                        else
                        {
                            _sampleBuffer[i] = 0f;
                        }
                    }
                    // 已取走的数据不重复计入下次读取窗口（否则同一段音频会被多次分析）
                    _ringCount = Math.Max(0, _ringCount - available);
                }

                long nowMs = _clock.ElapsedMilliseconds;
                float deltaSeconds = Math.Clamp((nowMs - _lastTickMs) / 1000f, 0.001f, 0.1f);
                _lastTickMs = nowMs;

                // 音量（RMS + 参考峰值归一化 + 包络平滑）
                double sumSquares = 0;
                for (int i = 0; i < FftLength; i++)
                {
                    float s = _sampleBuffer[i];
                    sumSquares += s * s;
                    _fftBuffer[i].X = s * _hannWindow[i];
                    _fftBuffer[i].Y = 0f;
                }

                float rms = (float)Math.Sqrt(sumSquares / FftLength);
                if (rms > _rmsReference)
                    _rmsReference = rms;
                else
                    _rmsReference = Math.Max(0.02f, _rmsReference * 0.9995f);

                float level = (float)Math.Pow(Math.Min(1f, rms / _rmsReference), 0.75f);
                level = Math.Min(1f, 0.15f + 0.85f * level);
                if (rms < AbsoluteRmsGate)
                    level = 0f;

                if (level > _smoothedVolume)
                    _smoothedVolume = 0.75f * level + 0.25f * _smoothedVolume;
                else
                    _smoothedVolume = 0.775f * level + 0.225f * _smoothedVolume;

                bool beat = false;
                if (_smoothedVolume > _energyHistory * 1.25f && _smoothedVolume > 0.06f && _beatDecay <= 0)
                {
                    beat = true;
                    _beatDecay = 6;
                }
                if (_beatDecay > 0)
                    _beatDecay--;
                _energyHistory = _smoothedVolume * 0.3f + _energyHistory * 0.7f;

                // FFT 与 24 个对数频段
                FastFourierTransform.FFT(true, FftM, _fftBuffer);

                double minFreq = 40.0;
                double maxFreq = Math.Min(12000.0, sampleRate / 2.0 - 100.0);
                double logMin = Math.Log10(minFreq);
                double logMax = Math.Log10(maxFreq);
                double binPerHz = FftLength / (double)sampleRate;

                for (int band = 0; band < BandCount; band++)
                {
                    double f0 = Math.Pow(10, logMin + (logMax - logMin) * band / BandCount);
                    double f1 = Math.Pow(10, logMin + (logMax - logMin) * (band + 1) / BandCount);
                    int b0 = Math.Clamp((int)(f0 * binPerHz), 1, FftLength / 2 - 1);
                    int b1 = Math.Clamp((int)(f1 * binPerHz), b0 + 1, FftLength / 2);

                    float energy = 0f;
                    for (int b = b0; b < b1; b++)
                    {
                        float x = _fftBuffer[b].X;
                        float y = _fftBuffer[b].Y;
                        float mag = (float)Math.Sqrt(x * x + y * y);
                        if (mag > energy)
                            energy = mag;
                    }

                    // 高频补偿 + 归一化
                    energy = (float)Math.Log10(1.0 + energy * 10.0) * (1f + band * 0.03f);
                    energy = Math.Clamp(energy, 0f, 1f);

                    if (energy > _smoothedBands[band])
                        _smoothedBands[band] = 0.55f * energy + 0.45f * _smoothedBands[band];
                    else
                        _smoothedBands[band] = 0.82f * _smoothedBands[band] + 0.18f * energy;
                }

                lock (_sync)
                {
                    Array.Copy(_smoothedBands, _latestBands, BandCount);
                    _latestVolume = Math.Clamp(_smoothedVolume, 0f, 1f);
                    _latestBeat = beat;
                    _latestDeltaTime = deltaSeconds;
                }
            }
            catch
            {
                // 分析异常时忽略本次
            }
        }

        /// <summary>
        /// 读取最新音频特征快照（无分配）
        /// </summary>
        public void Snapshot(float[] bandsOut, out float volume, out bool isBeat, out float deltaTime)
        {
            lock (_sync)
            {
                int count = Math.Min(bandsOut.Length, BandCount);
                for (int i = 0; i < count; i++)
                    bandsOut[i] = _latestBands[i];
                volume = _latestVolume;
                isBeat = _latestBeat;
                deltaTime = _latestDeltaTime;
            }
        }

        private void StopCaptureInternal()
        {
            var capture = _capture;
            _capture = null;
            if (capture != null)
            {
                try
                {
                    capture.DataAvailable -= OnDataAvailable;
                    capture.RecordingStopped -= OnRecordingStopped;
                    capture.StopRecording();
                }
                catch
                {
                    // ignored
                }
                try { capture.Dispose(); } catch { /* ignored */ }
            }

            var device = _device;
            _device = null;
            try { device?.Dispose(); } catch { /* ignored */ }
        }

        private void StopCapture()
        {
            _stopping = true;
            try { _analysisTimer?.Dispose(); } catch { /* ignored */ }
            _analysisTimer = null;
            StopCaptureInternal();
            IsRunning = false;
        }

        internal void OnDefaultEndpointChanged(DataFlow flow)
        {
            if (flow == _captureFlow)
                _restartRequested = true;
        }

        internal void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            try
            {
                if (_device != null && string.Equals(_device.ID, deviceId, StringComparison.OrdinalIgnoreCase) &&
                    newState != DeviceState.Active)
                {
                    _restartRequested = true;
                }
            }
            catch
            {
                // ignored
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            StopCapture();

            if (_enumerator != null && _notificationClient != null)
            {
                try { _enumerator.UnregisterEndpointNotificationCallback(_notificationClient); } catch { /* ignored */ }
            }
            try { _enumerator?.Dispose(); } catch { /* ignored */ }
            _enumerator = null;
            _notificationClient = null;
        }

        private sealed class NotificationClient : IMMNotificationClient
        {
            private readonly AudioCaptureEngine _owner;

            public NotificationClient(AudioCaptureEngine owner)
            {
                _owner = owner;
            }

            public void OnDeviceStateChanged(string deviceId, DeviceState newState)
                => _owner.OnDeviceStateChanged(deviceId, newState);

            public void OnDeviceAdded(string pwstrDeviceId)
            {
            }

            public void OnDeviceRemoved(string deviceId)
            {
            }

            public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
                => _owner.OnDefaultEndpointChanged(flow);

            public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
            {
            }
        }
    }
}
