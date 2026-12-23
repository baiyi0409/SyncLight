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
        /// 强调色：#RRGGBB，或 System 表示跟随系统
        /// </summary>
        public string AccentColor { get; set; } = "System";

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

            AccentColor = NormalizeAccentColor(AccentColor);

            if (!double.IsFinite(CardCornerRadius))
                CardCornerRadius = 16;
            CardCornerRadius = Math.Clamp(CardCornerRadius, 0, 32);
        }

        private static string NormalizeAccentColor(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Trim().Equals("System", StringComparison.OrdinalIgnoreCase))
                return "System";

            string hex = value.Trim().TrimStart('#');
            if (hex.Length == 3)
                hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
            else if (hex.Length == 8)
                hex = hex.Substring(2);
            if (hex.Length != 6 || !hex.All(Uri.IsHexDigit))
                return "System";
            return "#" + hex.ToUpperInvariant();
        }
    }
}
