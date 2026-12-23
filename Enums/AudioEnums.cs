namespace SyncLight.Enums
{
    /// <summary>
    /// 声光律动的音频来源
    /// </summary>
    public enum AudioSourceMode
    {
        /// <summary>
        /// 系统播放声音（WASAPI 回环）
        /// </summary>
        System,

        /// <summary>
        /// 麦克风
        /// </summary>
        Microphone
    }

    /// <summary>
    /// 声光律动的灯效模式
    /// </summary>
    public enum AudioEffectMode
    {
        /// <summary>
        /// 频谱柱（音量/频段柱状条）
        /// </summary>
        SpectrumBars,

        /// <summary>
        /// 能量脉冲（随音量呼吸的彩虹）
        /// </summary>
        EnergyPulse,

        /// <summary>
        /// 节拍心跳
        /// </summary>
        Heartbeat,

        /// <summary>
        /// 频谱流动（三色渐变频谱）
        /// </summary>
        SpectrumFlow,

        /// <summary>
        /// 流星坠落（节拍触发彗星）
        /// </summary>
        CometRain,

        /// <summary>
        /// 星点闪烁
        /// </summary>
        StarTwinkle
    }
}
