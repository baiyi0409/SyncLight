using SyncLight.Common;
using SyncLight.Enums;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace SyncLight.Models
{
    /// <summary>
    /// 屏幕取样、灯带布局与输出处理配置
    /// </summary>
    public sealed class SamplingSettings
    {
        /// <summary>
        /// 取样屏幕的设备名（System.Windows.Forms.Screen.DeviceName），为空时使用主屏
        /// </summary>
        public string? ScreenDeviceName { get; set; }

        /// <summary>
        /// 追光边数：三边 / 四边
        /// </summary>
        [JsonConverter(typeof(StringEnumConverter))]
        public EdgeEnum Edge { get; set; } = EdgeEnum.ThreeSides;

        /// <summary>
        /// 粘贴方向：灯带链路的排列方向
        /// </summary>
        [JsonConverter(typeof(StringEnumConverter))]
        public DirectionEnum Direction { get; set; } = DirectionEnum.LeftToRight;

        /// <summary>
        /// 灯珠数量（可剪短，和实际灯珠数一致）
        /// </summary>
        public int LedCount { get; set; } = AdalightDefaults.DefaultLedCount;

        /// <summary>
        /// 从屏幕边缘向内缩进的像素数，用于避开黑边/边框
        /// </summary>
        public int EdgeOffset { get; set; } = 5;

        /// <summary>
        /// 是否自动检测并跳过屏幕四周的黑边（全屏视频/游戏的上下或左右黑边）
        /// </summary>
        public bool AutoCropBlackBars { get; set; } = true;

        /// <summary>
        /// 黑边判定阈值（0~255）：像素最大通道不超过该值视为黑色
        /// </summary>
        public int BlackBarLevel { get; set; } = 8;

        /// <summary>
        /// 采样条带厚度（像素）。1 表示只取一条线，越大越平滑
        /// </summary>
        public int SampleDepth { get; set; } = 1;

        /// <summary>
        /// 饱和度增强系数（1.0 = 原始颜色）
        /// </summary>
        public float SaturationFactor { get; set; } = 2f;

        /// <summary>
        /// 色相偏移（度，-180 ~ 180）
        /// </summary>
        public double HueShift { get; set; } = 0.0;

        /// <summary>
        /// 最小亮度下限（0~255）：三个通道都低于该值时提升到该灰度值，0 表示关闭
        /// </summary>
        public int MinBrightness { get; set; } = 0;

        /// <summary>
        /// Gamma 校正（1.0 = 关闭，数值越大中间调越亮）
        /// </summary>
        public double Gamma { get; set; } = 1.0;

        /// <summary>
        /// 软件亮度 0~1
        /// </summary>
        public double Brightness { get; set; } = 1.0;

        /// <summary>
        /// 黑场阈值（0~255）：最大通道不超过该值的像素直接熄灭
        /// </summary>
        public int BlackThreshold { get; set; } = 0;

        /// <summary>
        /// 时间平滑系数 0~0.9：保留上一帧的比例，越大变化越柔和
        /// </summary>
        public double Smoothing { get; set; } = 0.0;

        /// <summary>
        /// 目标帧率
        /// </summary>
        public int TargetFps { get; set; } = 60;

        /// <summary>
        /// 发送颜色顺序
        /// </summary>
        [JsonConverter(typeof(StringEnumConverter))]
        public ColorOrderEnum ColorOrder { get; set; } = ColorOrderEnum.RGB;

        /// <summary>
        /// R 通道增益 0~2
        /// </summary>
        public double GainR { get; set; } = 1.0;

        /// <summary>
        /// G 通道增益 0~2
        /// </summary>
        public double GainG { get; set; } = 1.0;

        /// <summary>
        /// B 通道增益 0~2
        /// </summary>
        public double GainB { get; set; } = 1.0;

        /// <summary>
        /// 麦克风/音频灵敏度倍率 0.1~4
        /// </summary>
        public double MicGain { get; set; } = 1.0;

        /// <summary>
        /// 声光律动的音频来源
        /// </summary>
        [JsonConverter(typeof(StringEnumConverter))]
        public AudioSourceMode AudioSource { get; set; } = AudioSourceMode.System;

        /// <summary>
        /// 声光律动的灯效模式
        /// </summary>
        [JsonConverter(typeof(StringEnumConverter))]
        public AudioEffectMode AudioMode { get; set; } = AudioEffectMode.SpectrumBars;

        /// <summary>
        /// 声光律动主色
        /// </summary>
        public string AudioColor1 { get; set; } = "#FF35A7FF";

        /// <summary>
        /// 声光律动辅助色
        /// </summary>
        public string AudioColor2 { get; set; } = "#FF9B6BFF";

        /// <summary>
        /// 声光律动强调色
        /// </summary>
        public string AudioColor3 { get; set; } = "#FFFF6B6B";

        /// <summary>
        /// 把越界或非法值修正回合法范围
        /// </summary>
        public void Normalize()
        {
            if (!Enum.IsDefined(typeof(EdgeEnum), Edge))
                Edge = EdgeEnum.ThreeSides;
            if (!Enum.IsDefined(typeof(DirectionEnum), Direction))
                Direction = DirectionEnum.LeftToRight;
            if (!Enum.IsDefined(typeof(ColorOrderEnum), ColorOrder))
                ColorOrder = ColorOrderEnum.RGB;

            LedCount = Math.Clamp(LedCount, AdalightDefaults.MinLedCount, AdalightDefaults.MaxLedCount);
            EdgeOffset = Math.Clamp(EdgeOffset, 0, 512);
            BlackBarLevel = Math.Clamp(BlackBarLevel, 0, 255);
            SampleDepth = Math.Clamp(SampleDepth, 1, 64);

            if (!double.IsFinite(HueShift))
                HueShift = 0.0;
            HueShift = Math.Clamp(HueShift, -180.0, 180.0);
            MinBrightness = Math.Clamp(MinBrightness, 0, 255);

            if (!Enum.IsDefined(typeof(AudioSourceMode), AudioSource))
                AudioSource = AudioSourceMode.System;
            if (!Enum.IsDefined(typeof(AudioEffectMode), AudioMode))
                AudioMode = AudioEffectMode.SpectrumBars;
            AudioColor1 = NormalizeHex(AudioColor1, "#FF35A7FF");
            AudioColor2 = NormalizeHex(AudioColor2, "#FF9B6BFF");
            AudioColor3 = NormalizeHex(AudioColor3, "#FFFF6B6B");

            if (!float.IsFinite(SaturationFactor))
                SaturationFactor = 1f;
            SaturationFactor = Math.Clamp(SaturationFactor, 0f, 4f);

            if (!double.IsFinite(Gamma))
                Gamma = 1.0;
            Gamma = Math.Clamp(Gamma, 0.2, 3.0);

            if (!double.IsFinite(Brightness))
                Brightness = 1.0;
            Brightness = Math.Clamp(Brightness, 0.0, 1.0);

            BlackThreshold = Math.Clamp(BlackThreshold, 0, 255);

            if (!double.IsFinite(Smoothing))
                Smoothing = 0.0;
            Smoothing = Math.Clamp(Smoothing, 0.0, 0.9);

            TargetFps = Math.Clamp(TargetFps, 5, 120);

            GainR = ClampGain(GainR);
            GainG = ClampGain(GainG);
            GainB = ClampGain(GainB);

            if (!double.IsFinite(MicGain))
                MicGain = 1.0;
            MicGain = Math.Clamp(MicGain, 0.1, 4.0);
        }

        private static double ClampGain(double value)
        {
            if (!double.IsFinite(value))
                return 1.0;
            return Math.Clamp(value, 0.0, 2.0);
        }

        private static string NormalizeHex(string? value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
                return fallback;

            string text = value.Trim();
            if (!text.StartsWith("#"))
                text = "#" + text;

            string hex = text.Substring(1);
            bool validLength = hex.Length == 3 || hex.Length == 6 || hex.Length == 8;
            if (!validLength || !hex.All(Uri.IsHexDigit))
                return fallback;

            if (hex.Length == 3)
            {
                hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
            }
            else if (hex.Length == 6)
            {
                hex = "FF" + hex;
            }

            return "#" + hex.ToUpperInvariant();
        }

        public SamplingSettings Clone() => (SamplingSettings)MemberwiseClone();
    }
}
