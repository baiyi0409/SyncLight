using System.Drawing;
using SyncLight.Models;

namespace SyncLight.Services.LightEngine
{
    /// <summary>
    /// 灯效帧源：向引擎提供一帧逻辑 RGB 颜色（长度由 settings.LedCount 决定）。
    /// </summary>
    public interface IFrameSource
    {
        /// <summary>
        /// 渲染一帧到 buffer。返回 false 表示本帧无有效数据。
        /// </summary>
        bool Render(Color[] buffer, SamplingSettings settings, CancellationToken token);
    }
}
