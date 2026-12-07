using System;
using System.Collections.Generic;
using System.Drawing;

namespace CadTranslatePlugin.Writer
{
    /// <summary>
    /// 排版适配器：根据“原文显示宽度”与“译文显示宽度”的比例，计算字宽缩放建议，
    /// 用于回写时缩放 DBText.WidthFactor / MTEXT 字高，避免译文变长后文字重叠。
    ///
    /// 宽度估算原则（与 AutoCAD 字体渲染近似）：
    ///  - 全角字符（中文、日文等，U+1100 以上的东亚字符）按 1.0 个“中文单位”计；
    ///  - 半角字符（ASCII 字母/数字/符号）按 0.5 个“中文单位”计；
    ///  - 空格按 0.5，回车等忽略。
    /// 这是相对比例，用于“原文宽 : 译文宽”，绝对值不要求精确。
    /// </summary>
    public static class LayoutFitter
    {
        /// <summary>估算文本的显示宽度（中文单位，英文按一半）。</summary>
        public static double EstimateWidth(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            double w = 0;
            foreach (var c in text)
            {
                if (c == '\n' || c == '\r') continue;
                if (c == ' ')
                {
                    w += 0.5;
                }
                else if (IsWideChar(c))
                {
                    w += 1.0;   // 全角/东亚字符
                }
                else
                {
                    w += 0.5;   // 半角 ASCII 字符
                }
            }
            return w;
        }

        /// <summary>是否为宽字符（东亚/全角）。</summary>
        private static bool IsWideChar(char c)
        {
            return c > 0x2E80; // 覆盖 CJK 及多数全角符号
        }

        /// <summary>
        /// 计算把译文缩放到“与原文等显示宽度”所需的字宽缩放系数（0~1 之间为压缩，>1 为放宽）。
        /// </summary>
        /// <param name="originalWidth">原文显示宽度</param>
        /// <param name="translatedWidth">译文显示宽度</param>
        /// <param name="maxShrink">允许的最大压缩比例（0.4 = 至少保留 40% 宽度）</param>
        /// <returns>建议的字宽因子（与当前 WidthFactor 相乘）；译文不长于原文时返回 1。</returns>
        public static double ComputeWidthScale(string original, string translated, double maxShrink)
        {
            var ow = EstimateWidth(original);
            var tw = EstimateWidth(translated);
            if (ow <= 0 || tw <= 0) return 1.0;

            var scale = ow / tw;
            if (scale >= 1.0) return 1.0;  // 译文更短或相等，无需压缩

            // 限制最大压缩幅度，避免文字过窄难以辨认
            if (scale < maxShrink) scale = maxShrink;
            return scale;
        }

        /// <summary>
        /// B1：使用原文真实几何宽度（包围盒）计算缩放系数。
        /// 比字符估算更精确，支持旋转/斜向文字。
        /// </summary>
        /// <param name="originalGeomWidth">原文实体几何显示宽度（AutoCAD 单位）</param>
        /// <param name="translated">译文文本</param>
        /// <param name="currentWidthFactor">当前字宽因子（用于把字符估算换算到实际单位）</param>
        /// <param name="currentTextHeight">当前字高（AutoCAD 单位）</param>
        /// <param name="maxShrink">最大压缩比例</param>
        public static double ComputeScaleByGeomWidth(
            double originalGeomWidth, string translated,
            double currentWidthFactor, double currentTextHeight, double maxShrink)
        {
            if (originalGeomWidth <= 0) return 1.0;

            // 估算译文显示宽度（以字高为单位的相对宽度）
            var twUnits = EstimateWidth(translated);       // “中文单位”
            if (twUnits <= 0) return 1.0;

            // 将“中文单位”换算为 AutoCAD 长度：一个中文单位 ≈ 1 × 字高（约 1.0 字高宽）
            // 译文显示宽度 ≈ twUnits × 字高 × 当前字宽因子
            var translatedWidth = twUnits * Math.Max(currentTextHeight, 0.01) * Math.Max(currentWidthFactor, 0.05);

            var scale = originalGeomWidth / translatedWidth;
            if (scale >= 1.0) return 1.0;
            if (scale < maxShrink) scale = maxShrink;
            return scale;
        }

        // ---------------- 真实字体度量适配（替换字符估算） ----------------

        /// <summary>
        /// 启发式快速判定：译文是否“可能比原文更宽”。用于在调用昂贵的真实字体测量之前
        /// 先过滤掉绝大多数其实不需要压缩的条目（v1.16 提速）。
        /// </summary>
        public static bool LikelyWider(string original, string translated)
        {
            if (string.IsNullOrEmpty(translated)) return false;
            return EstimateWidth(translated) > EstimateWidth(original ?? string.Empty);
        }

        /// <summary>
        /// 用真实字体度量估算文本在给定字高/字宽因子下的显示宽度（AutoCAD 绘图单位）。
        /// TrueType 字体用 GDI+ 以“1 英寸 em”为基准精确测量；SHX / 未知名回退到 EstimateWidth 启发式。
        /// 宽度 = (每 1 em 的英寸宽) × 字高 × 字宽因子。
        /// v1.16：缓存 Graphics 与 Font 实例，避免每条文本都新建位图/字体（原实现每条毫秒级开销）。
        /// </summary>
        public static double MeasureTextRealWidth(string text, string fontFamily, double textHeight, double widthFactor)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            var th = Math.Max(textHeight, 0.01);
            var wf = Math.Max(widthFactor, 0.05);

            // 启发式兜底：中文单位 × 字高 × 字宽因子
            double fallback = EstimateWidth(text) * th * wf;

            if (string.IsNullOrWhiteSpace(fontFamily)) return fallback;
            if (fontFamily.EndsWith(".shx", StringComparison.OrdinalIgnoreCase)) return fallback;

            try
            {
                lock (GdiLock)
                {
                    var f = GetSharedFont(fontFamily);
                    if (f == null) return fallback;
                    var g = GetSharedGraphics();
                    // StringFormat.GenericTypographic 是静态共享实例，不可 Dispose（原实现放在 using 里会破坏后续调用）
                    var size = g.MeasureString(text, f, new PointF(0, 0), StringFormat.GenericTypographic);
                    double widthPerEm = size.Width; // 每 1 em(=1英寸) 的宽度（英寸）
                    return widthPerEm * th * wf;
                }
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        // ---------------- GDI+ 共享资源（避免逐条新建） ----------------

        private static readonly object GdiLock = new object();
        private static Bitmap _sharedBmp;
        private static Graphics _sharedGraphics;
        private static readonly Dictionary<string, FontFamily> _families =
            new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Font> _fonts =
            new Dictionary<string, Font>(StringComparer.OrdinalIgnoreCase);

        private static Graphics GetSharedGraphics()
        {
            if (_sharedGraphics == null)
            {
                _sharedBmp = new Bitmap(1, 1);
                _sharedGraphics = Graphics.FromImage(_sharedBmp);
                _sharedGraphics.PageUnit = GraphicsUnit.Inch;
            }
            return _sharedGraphics;
        }

        private static Font GetSharedFont(string fontFamily)
        {
            if (_fonts.TryGetValue(fontFamily, out var cached)) return cached;

            FontFamily family;
            if (!_families.TryGetValue(fontFamily, out family))
            {
                try { family = new FontFamily(fontFamily); }
                catch (Exception) { _families[fontFamily] = null; return null; }
                _families[fontFamily] = family;
            }
            if (family == null) return null;

            try
            {
                var f = new Font(family, 72f, GraphicsUnit.Point); // 72pt = 1 英寸 em
                _fonts[fontFamily] = f;
                return f;
            }
            catch (Exception)
            {
                _fonts[fontFamily] = null;
                return null;
            }
        }

        /// <summary>
        /// 用原文真实几何宽度 + 译文真实字体度量计算缩放系数（比字符估算更准）。
        /// fontFamily 为 null/SHX 时自动回退到 EstimateWidth 估算。
        /// </summary>
        public static double ComputeScaleByGeomWidthReal(
            double originalGeomWidth, string translated, string fontFamily,
            double currentWidthFactor, double currentTextHeight, double maxShrink)
        {
            if (originalGeomWidth <= 0) return 1.0;

            var translatedWidth = MeasureTextRealWidth(translated, fontFamily, currentTextHeight, currentWidthFactor);
            if (translatedWidth <= 0) return 1.0;

            var scale = originalGeomWidth / translatedWidth;
            if (scale >= 1.0) return 1.0;
            if (scale < maxShrink) scale = maxShrink;
            return scale;
        }
    }
}
