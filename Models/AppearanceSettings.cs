namespace SyncLight.Models
{
    /// <summary>
    /// 界面外观与系统集成设置
    /// </summary>
    public sealed class AppearanceSettings
    {
        /// <summary>
        /// 主题：Light / Dark
        /// </summary>
        public string Theme { get; set; } = "Light";

        /// <summary>
        /// 窗口材质：Mica / Acrylic / Tabbed / None
        /// </summary>
        public string Backdrop { get; set; } = "Mica";

        /// <summary>
        /// 开机自启
        /// </summary>
        public bool StartWithWindows { get; set; }

        /// <summary>
        /// 卡片圆角大小（0~32）
        /// </summary>
        public double CardCornerRadius { get; set; } = 16;

        public void Normalize()
        {
            if (Theme != "Light" && Theme != "Dark")
                Theme = "Light";
            if (Backdrop is not ("Mica" or "Acrylic" or "Tabbed" or "None"))
                Backdrop = "Mica";

            if (!double.IsFinite(CardCornerRadius))
                CardCornerRadius = 16;
            CardCornerRadius = Math.Clamp(CardCornerRadius, 0, 32);
        }
    }
}
