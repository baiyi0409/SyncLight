namespace SyncLight.Enums
{
    /// <summary>
    /// 发送给灯带的 RGB 通道顺序（不同固件/灯珠可能要求不同顺序，WS2812 常见为 GRB）
    /// </summary>
    public enum ColorOrderEnum
    {
        RGB,
        GRB,
        BRG,
        RBG,
        BGR,
        GBR
    }
}
