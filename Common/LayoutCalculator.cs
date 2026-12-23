using SyncLight.Enums;
using SyncLight.Models;

namespace SyncLight.Common
{
    /// <summary>
    /// 屏幕四条边。边的“标准方向”为：上/下 从左到右，左/右 从上到下。
    /// </summary>
    public enum ScreenEdge
    {
        Top,
        Right,
        Bottom,
        Left
    }

    /// <summary>
    /// 一段连续的灯珠在屏幕某条边上的映射
    /// </summary>
    public sealed class LayoutSegment
    {
        /// <summary>
        /// 所在边
        /// </summary>
        public ScreenEdge Edge { get; init; }

        /// <summary>
        /// 该段第一颗灯珠在整条灯带中的序号（0 基）
        /// </summary>
        public int LedStart { get; init; }

        /// <summary>
        /// 该段灯珠数量
        /// </summary>
        public int Count { get; init; }

        /// <summary>
        /// 是否与所在边的标准方向相反
        /// </summary>
        public bool Reversed { get; init; }

        /// <summary>
        /// 该段最后一颗灯珠的序号（不含）
        /// </summary>
        public int LedEndExclusive => LedStart + Count;
    }

    /// <summary>
    /// 灯带布局计算：把灯珠数量按屏幕边长比例分配到各条边，并按粘贴方向生成 LED 序号顺序。
    /// 屏幕取色与界面布局示意图共用这一份逻辑，保证“看到的”和“实际下发的”一致。
    /// </summary>
    public static class LayoutCalculator
    {
        /// <summary>
        /// 三边模式标准链路（从左到右）：左(下→上) → 上(左→右) → 右(上→下)
        /// 起点位于左下角、终点位于右下角
        /// </summary>
        private static readonly (ScreenEdge Edge, bool Reversed)[] ThreeEdgeOrder =
        {
            (ScreenEdge.Left, true),
            (ScreenEdge.Top, false),
            (ScreenEdge.Right, false)
        };

        /// <summary>
        /// 四边模式标准链路（从左到右）：左(下→上) → 上(左→右) → 右(上→下) → 下(右→左)
        /// </summary>
        private static readonly (ScreenEdge Edge, bool Reversed)[] FourEdgeOrder =
        {
            (ScreenEdge.Left, true),
            (ScreenEdge.Top, false),
            (ScreenEdge.Right, false),
            (ScreenEdge.Bottom, true)
        };

        /// <summary>
        /// 根据取样设置和屏幕像素尺寸生成布局分段（按 LED 序号从小到大排列）。
        /// 起点始终在屏幕下方：从左到右为左下角出发，从右到左为右下角出发。
        /// </summary>
        public static IReadOnlyList<LayoutSegment> Build(SamplingSettings settings, int screenWidth, int screenHeight)
        {
            screenWidth = Math.Max(1, screenWidth);
            screenHeight = Math.Max(1, screenHeight);

            var edges = settings.Edge == EdgeEnum.FourSides ? FourEdgeOrder : ThreeEdgeOrder;
            var lengths = new int[edges.Length];
            for (int i = 0; i < edges.Length; i++)
                lengths[i] = edges[i].Edge is ScreenEdge.Top or ScreenEdge.Bottom ? screenWidth : screenHeight;

            var counts = AllocateCounts(lengths, Math.Max(0, settings.LedCount));

            var baseSegments = new List<LayoutSegment>(edges.Length);
            int index = 0;
            for (int i = 0; i < edges.Length; i++)
            {
                if (counts[i] <= 0)
                    continue;
                baseSegments.Add(new LayoutSegment
                {
                    Edge = edges[i].Edge,
                    LedStart = index,
                    Count = counts[i],
                    Reversed = edges[i].Reversed
                });
                index += counts[i];
            }

            if (settings.Direction == DirectionEnum.LeftToRight)
                return baseSegments;

            if (settings.Edge == EdgeEnum.FourSides)
            {
                // 四边是闭环：从右到左是“从左下角出发”的镜像，应改为从右下角出发、逆时针绕一圈：
                // 右(下→上) → 上(右→左) → 左(上→下) → 下(左→右)，首尾都在右下角
                var countsByEdge = baseSegments.ToDictionary(s => s.Edge, s => s.Count);
                var mirrored = new List<LayoutSegment>(4);
                index = 0;
                var mirroredOrder = new (ScreenEdge Edge, bool Reversed)[]
                {
                    (ScreenEdge.Right, true),
                    (ScreenEdge.Top, true),
                    (ScreenEdge.Left, false),
                    (ScreenEdge.Bottom, false)
                };
                foreach (var (edge, isReversed) in mirroredOrder)
                {
                    if (!countsByEdge.TryGetValue(edge, out int count) || count <= 0)
                        continue;
                    mirrored.Add(new LayoutSegment
                    {
                        Edge = edge,
                        LedStart = index,
                        Count = count,
                        Reversed = isReversed
                    });
                    index += count;
                }
                return mirrored;
            }

            // 三边：整条链路倒过来，各段顺序反转，段内方向也反转（起点变为右下角）
            var reversed = new List<LayoutSegment>(baseSegments.Count);
            index = 0;
            for (int i = baseSegments.Count - 1; i >= 0; i--)
            {
                var seg = baseSegments[i];
                reversed.Add(new LayoutSegment
                {
                    Edge = seg.Edge,
                    LedStart = index,
                    Count = seg.Count,
                    Reversed = !seg.Reversed
                });
                index += seg.Count;
            }
            return reversed;
        }

        /// <summary>
        /// 计算某段内第 localIndex 颗灯珠在该边上的归一化位置（0~1，沿该边标准方向）。
        /// </summary>
        public static double GetRatio(LayoutSegment segment, int localIndex)
        {
            if (segment.Count <= 1)
                return 0.5;

            double t = (double)localIndex / (segment.Count - 1);
            return segment.Reversed ? 1.0 - t : t;
        }

        /// <summary>
        /// 把总灯珠数按边长比例分配到各条边：每条边至少 1 颗，总和严格等于 total。
        /// </summary>
        public static int[] AllocateCounts(int[] lengths, int total)
        {
            int edgeCount = lengths.Length;
            var counts = new int[edgeCount];
            if (edgeCount == 0 || total <= 0)
                return counts;

            if (total < edgeCount)
            {
                // 灯珠少于边数时优先分给最长的边
                for (int i = 0; i < total; i++)
                {
                    int best = -1;
                    int bestLength = -1;
                    for (int e = 0; e < edgeCount; e++)
                    {
                        if (counts[e] == 0 && lengths[e] > bestLength)
                        {
                            bestLength = lengths[e];
                            best = e;
                        }
                    }
                    if (best >= 0)
                        counts[best] = 1;
                }
                return counts;
            }

            for (int i = 0; i < edgeCount; i++)
                counts[i] = 1;

            int remaining = total - edgeCount;
            if (remaining == 0)
                return counts;

            long sumLength = 0;
            foreach (int length in lengths)
                sumLength += Math.Max(1, length);

            var fractions = new double[edgeCount];
            int used = 0;
            for (int i = 0; i < edgeCount; i++)
            {
                double exact = remaining * Math.Max(1, lengths[i]) / (double)sumLength;
                int whole = (int)Math.Floor(exact);
                counts[i] += whole;
                used += whole;
                fractions[i] = exact - whole;
            }

            int leftover = remaining - used;
            var order = Enumerable.Range(0, edgeCount)
                .OrderByDescending(i => fractions[i])
                .ThenBy(i => i)
                .ToArray();
            for (int i = 0; i < leftover; i++)
                counts[order[i % edgeCount]]++;

            return counts;
        }
    }
}
